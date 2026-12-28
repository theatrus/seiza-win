using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using Seiza.App.Interop;
using Seiza.App.Models;

namespace Seiza.App.Services;

/// <summary>
/// Serialized owner of one native live-stacker handle.
/// </summary>
/// <remarks>
/// Native calls are synchronous and a stacker is mutable. Every operation is
/// therefore queued behind one gate and performed on a worker thread. Native
/// borrowed views are copied before the gate is released.
/// </remarks>
internal sealed class ImageStackSession : IDisposable, IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private SafeLiveStackerHandle? _handle;
    private bool _disposed;
    private bool _finished;

    private ImageStackSession(
        SafeLiveStackerHandle handle,
        string? selectedReferencePath = null,
        StackAlignmentReferenceSelection? referenceSelection = null)
    {
        _handle = handle;
        SelectedReferencePath = selectedReferencePath;
        ReferenceSelection = referenceSelection;
    }

    public string? SelectedReferencePath { get; }
    public StackAlignmentReferenceSelection? ReferenceSelection { get; }
    public string? CanvasNote { get; private init; }
    /// <summary>What mosaic planning left out, in the core's own words.</summary>
    public IReadOnlyList<string> PlanningNotes { get; private init; } = [];
    /// <summary>
    /// On a shared canvas, how many of this stack's own lights could not be
    /// registered or matched in brightness and will be rejected when pushed.
    /// </summary>
    public int UnplacedOnSharedCanvas { get; private init; }
    // The core hands its notes on to a stack opened on this one's canvas.
    private int NativeNoteCount { get; init; }
    public int CanvasWidth { get; private init; }
    public int CanvasHeight { get; private init; }
    public IReadOnlyList<MosaicResidualCell?>? SensorRegions { get; private init; }

    // A shared canvas keeps the finished filter's stack open while the next
    // filter is placed on its grid, so half a canvas more is budgeted. A CPU
    // run on a 188-million-sample canvas peaked at 4.9 GB shared, 4.3 GB not.
    internal static int AutomaticCanvasLimit(ulong availableBytes, bool sharedCanvas = false)
    {
        // Reserve a quarter for the OS, other applications and non-canvas buffers.
        ulong bytesPerMillionSamples = sharedCanvas ? 60_000_000UL : 40_000_000UL;
        ulong limit = (availableBytes - availableBytes / 4) / bytesPerMillionSamples;
        if (limit == 0)
            throw new SeizaCoreException("Too little memory is available to plan a mosaic. Free memory and try again.");
        return (int)Math.Min(limit, 1024UL);
    }

    private static int CurrentCanvasLimit(bool sharedCanvas = false)
    {
        var status = new NativeMethods.MemoryStatusEx { Length = (uint)Marshal.SizeOf<NativeMethods.MemoryStatusEx>() };
        if (!OperatingSystem.IsWindows() || NativeMethods.GlobalMemoryStatusEx(ref status) == 0)
            throw new SeizaCoreException("Could not check available memory. Set a manual canvas limit under Registration and memory limits.");
        return AutomaticCanvasLimit(Math.Min(status.AvailablePhysical, status.AvailablePageFile), sharedCanvas);
    }

    /// <summary>Plans a mosaic from all selected lights; no light is integrated implicitly.</summary>
    public static Task<ImageStackSession> OpenExpandedAsync(IReadOnlyList<string> paths, ImageStackOptions options,
        ImageStackCalibration calibration, CancellationToken cancellationToken = default) =>
        OpenExpandedAsync(paths, options, calibration, null, cancellationToken);

    public static Task<ImageStackSession> OpenExpandedAsync(
        IReadOnlyList<string> paths, ImageStackOptions options,
        ImageStackCalibration calibration, LibraryPreparedPlan? plan, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(calibration);
        if (paths.Count < 2) throw new ArgumentException("Choose at least two mosaic lights.", nameof(paths));
        if (options.CanvasMode != StackCanvasMode.Expanded)
            throw new ArgumentException("Choose an expanded canvas.", nameof(options));
        string[] fullPaths = paths.Select(Path.GetFullPath).ToArray();
        if (fullPaths.Distinct(StringComparer.OrdinalIgnoreCase).Count() != fullPaths.Length)
            throw new ArgumentException("Mosaic lights must be distinct.", nameof(paths));
        string configurationJson = options.ToJson();
        string pathsJson = JsonSerializer.Serialize(fullPaths, SeizaJsonSerializerContext.Default.StringArray);
        int? manualLimit = options.MaximumCanvasMegasamples;
        NativeCalibration masters = NativeCalibration.From(calibration);
        string? sessionsJson = plan is null ? null : JsonSerializer.Serialize(plan.Review.FileSessions, LibraryJsonContext.Default.LibraryFileSessionArray);
        string? assignmentsJson = plan is null ? null : JsonSerializer.Serialize(fullPaths.Select(p => plan.Assignments[plan.Index(p)]).ToArray(), LibraryJsonContext.Default.Int32Array);
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            StackingCoreCapabilities.Current.RequireExpandedCanvas();
            nuint limit = checked((nuint)(manualLimit ?? CurrentCanvasLimit()));
            using var signal = new SafeCancelSignalHandle(NativeMethods.CreateCancelSignal());
            if (signal.IsInvalid) throw new SeizaCoreException("Could not create the mosaic cancellation signal.");
            using var registration = cancellationToken.UnsafeRegister(
                static value => ((SafeCancelSignalHandle)value!).Cancel(), signal);
            nint error;
            nint rawHandle = plan is not null
                ? NativeMethods.OpenLiveStackerExpandingSessions(pathsJson, sessionsJson!, assignmentsJson!, configurationJson, limit, signal, out error)
                : NativeMethods.OpenLiveStackerExpanding(pathsJson,
                masters.BiasPath, masters.DarkPath, masters.FlatPath, masters.DarkExposureSeconds,
                configurationJson, limit, signal, out error);
            // Own native allocations before observing cancellation, including cancelled opens.
            return AdoptPlannedCanvas(new SafeLiveStackerHandle(rawHandle), error, fullPaths[0], cancellationToken);
        }, cancellationToken);
    }

    /// <summary>
    /// Plans one canvas over every filter's lights and starts an empty stack
    /// for <paramref name="channel"/> on it. The first channel's first light
    /// anchors the geometry; each channel's first light anchors its own
    /// brightness. Other filters join with <see cref="OpenOnCanvasAsync"/>.
    /// </summary>
    public static Task<ImageStackSession> OpenJointCanvasAsync(
        IReadOnlyList<MosaicCanvasChannel> channels, int channel, ImageStackOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(channels);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegative(channel);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(channel, channels.Count);
        if (options.CanvasMode != StackCanvasMode.Expanded)
            throw new ArgumentException("Choose an expanded canvas.", nameof(options));
        var prepared = channels.Select(item =>
        {
            ArgumentNullException.ThrowIfNull(item);
            if (item.Paths.Count == 0) throw new ArgumentException("Every filter on a shared canvas needs lights.", nameof(channels));
            return (Paths: item.Paths.Select(Path.GetFullPath).ToArray(), Masters: NativeCalibration.From(item.Calibration));
        }).ToArray();
        string[] allPaths = prepared.SelectMany(item => item.Paths).ToArray();
        if (allPaths.Distinct(StringComparer.OrdinalIgnoreCase).Count() != allPaths.Length)
            throw new ArgumentException("Mosaic lights must be distinct across filters.", nameof(channels));
        string anchorPath = prepared[channel].Paths[0];
        bool matching = MatchesPanelBackgrounds(options);
        string channelsJson = MosaicCanvasChannel.ToJson(prepared.Select(item =>
            (item.Paths, item.Masters.BiasPath, item.Masters.DarkPath, item.Masters.FlatPath, item.Masters.DarkExposureSeconds)));
        string configurationJson = SharedCanvasJson(options);
        int? manualLimit = options.MaximumCanvasMegasamples;
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            StackingCoreCapabilities.Current.RequireExpandedCanvas();
            StackingCoreCapabilities.Current.RequireSharedMosaicCanvas();
            nuint limit = checked((nuint)(manualLimit ?? CurrentCanvasLimit(sharedCanvas: channels.Count > 1)));
            using var signal = new SafeCancelSignalHandle(NativeMethods.CreateCancelSignal());
            if (signal.IsInvalid) throw new SeizaCoreException("Could not create the mosaic cancellation signal.");
            using var registration = cancellationToken.UnsafeRegister(
                static value => ((SafeCancelSignalHandle)value!).Cancel(), signal);
            nint rawHandle = NativeMethods.OpenLiveStackerJointCanvas(
                channelsJson, checked((nuint)channel), configurationJson, limit, signal, out nint error);
            return AdoptPlannedCanvas(new SafeLiveStackerHandle(rawHandle), error, anchorPath, cancellationToken, matching);
        }, cancellationToken);
    }

    /// <summary>
    /// Starts an empty stack for another filter on this stack's canvas. The
    /// grid, panel geometry and lens correction are reused and never grow;
    /// nothing integrated here is copied. The first light anchors the new
    /// filter's brightness and must register, or the open fails. This stack
    /// is only read, but must stay open until the call returns.
    /// </summary>
    public async Task<ImageStackSession> OpenOnCanvasAsync(
        IReadOnlyList<string> paths, ImageStackOptions options, ImageStackCalibration calibration,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(calibration);
        if (paths.Count < 2) throw new ArgumentException("Choose at least two mosaic lights.", nameof(paths));
        if (options.CanvasMode != StackCanvasMode.Expanded)
            throw new ArgumentException("Choose an expanded canvas.", nameof(options));
        string[] fullPaths = paths.Select(Path.GetFullPath).ToArray();
        if (fullPaths.Distinct(StringComparer.OrdinalIgnoreCase).Count() != fullPaths.Length)
            throw new ArgumentException("Mosaic lights must be distinct.", nameof(paths));
        string configurationJson = SharedCanvasJson(options);
        string pathsJson = JsonSerializer.Serialize(fullPaths, SeizaJsonSerializerContext.Default.StringArray);
        NativeCalibration masters = NativeCalibration.From(calibration);
        bool matching = MatchesPanelBackgrounds(options);
        StackingCoreCapabilities.Current.RequireSharedMosaicCanvas();
        using var signal = new SafeCancelSignalHandle(NativeMethods.CreateCancelSignal());
        if (signal.IsInvalid) throw new SeizaCoreException("Could not create the mosaic cancellation signal.");
        using var registration = cancellationToken.UnsafeRegister(
            static value => ((SafeCancelSignalHandle)value!).Cancel(), signal);
        return await RunAsync(source =>
        {
            nint rawHandle = NativeMethods.OpenLiveStackerOnCanvas(source.DangerousGetHandle(), pathsJson,
                masters.BiasPath, masters.DarkPath, masters.FlatPath, masters.DarkExposureSeconds,
                configurationJson, signal, out nint error);
            return AdoptPlannedCanvas(new SafeLiveStackerHandle(rawHandle), error, fullPaths[0], cancellationToken, matching, NativeNoteCount);
        }, cancellationToken).ConfigureAwait(false);
    }

    // Core 0.73.3 panics when it places lights of a megasample or more while
    // any stack accumulates on the GPU: the prepared pixels stay there. Stacks
    // on a shared canvas accumulate in main memory; the GPU still detects,
    // resamples and integrates.
    private static string SharedCanvasJson(ImageStackOptions options) => options.ToJson(gpuAccumulator: false);

    private const string UnplacedLightsNote = " channel lights could not register or normalize on the shared canvas";

    /// <summary>
    /// The notes that apply to a stack: those of its canvas and its own, but
    /// not the count of lights the filter before it could not place.
    /// </summary>
    internal static (string[] Notes, int Unplaced) OwnNotes(IReadOnlyList<string> native, int inherited)
    {
        int unplaced = 0;
        var notes = new List<string>(native.Count);
        for (int index = 0; index < native.Count; index++)
        {
            int end = native[index].IndexOf(UnplacedLightsNote, StringComparison.Ordinal);
            if (end > 0)
            {
                if (index < inherited) continue;
                if (int.TryParse(native[index].AsSpan(0, end), System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out int count)) unplaced = count;
            }
            notes.Add(native[index]);
        }
        return (notes.ToArray(), unplaced);
    }

    private static bool MatchesPanelBackgrounds(ImageStackOptions options) =>
        options.MatchMosaicBackgrounds && options.Normalization != StackNormalizationMode.None;

    /// <summary>Wraps a freshly planned, still empty expanded stack, or releases it.</summary>
    /// <param name="sharedCanvasMatchesBackgrounds">
    /// A shared canvas is planned without normalization, so the planner always
    /// notes that panel background matching is off. The filter stacked on it
    /// applies its own setting; drop the note when that setting is on.
    /// </param>
    /// <param name="inheritedNotes">How many native notes came from the source stack.</param>
    private static ImageStackSession AdoptPlannedCanvas(
        SafeLiveStackerHandle handle, nint error, string anchorPath, CancellationToken cancellationToken,
        bool sharedCanvasMatchesBackgrounds = false, int inheritedNotes = 0)
    {
        try
        {
            Exception? failure = error == 0 ? null : NativeString.TakeError(error, "Could not plan the mosaic canvas.");
            cancellationToken.ThrowIfCancellationRequested();
            if (handle.IsInvalid) throw failure ?? new SeizaCoreException("Could not plan the mosaic canvas.");
            LiveStackNativeState state = ReadState(handle);
            if (state.AcceptedFrames != 0 || state.RejectedFrames != 0)
                throw new SeizaCoreException("Seiza returned a nonempty mosaic plan.");
            nint notesJson = NativeMethods.GetStackExpansionNotesJson(handle.DangerousGetHandle(), out error);
            if (notesJson == 0) throw NativeString.TakeError(error, "Could not read mosaic planning notes.");
            FreeUnexpectedError(error);
            string[] native = JsonSerializer.Deserialize(NativeString.TakeOwned(notesJson, "Invalid mosaic notes."),
                SeizaJsonSerializerContext.Default.StringArray) ?? [];
            (string[] notes, int unplaced) = OwnNotes(native, inheritedNotes);
            if (sharedCanvasMatchesBackgrounds)
                notes = notes.Where(note => !note.StartsWith("Panel background matching is off", StringComparison.Ordinal)).ToArray();
            nint lensJson = NativeMethods.GetStackExpandedLensJson(handle.DangerousGetHandle(), out error);
            if (lensJson == 0) throw NativeString.TakeError(error, "Could not read mosaic lens information.");
            FreeUnexpectedError(error);
            using JsonDocument lens = JsonDocument.Parse(NativeString.TakeOwned(lensJson, "Invalid mosaic lens information."));
            string lensNote = lens.RootElement.ValueKind == JsonValueKind.Null ? string.Empty
                : FormattableString.Invariant($" Lens correction: {lens.RootElement.GetProperty("largestShiftPixels").GetDouble():0.##} sensor pixels maximum shift.");
            string summary = $"Expanded mosaic canvas: {state.Width:N0} × {state.Height:N0}, {state.Channels} channel(s)." + lensNote;
            if (notes.Length > 0) summary += " " + string.Join(" ", notes);
            cancellationToken.ThrowIfCancellationRequested();
            return new ImageStackSession(handle, anchorPath)
            {
                CanvasNote = summary,
                PlanningNotes = notes,
                UnplacedOnSharedCanvas = unplaced,
                NativeNoteCount = native.Length,
                CanvasWidth = state.Width,
                CanvasHeight = state.Height,
                SensorRegions = MosaicResidualCell.ReadGrid(lens.RootElement),
            };
        }
        catch { handle.Dispose(); throw; }
    }

    public static Task<ImageStackSession> OpenAsync(string referencePath, ImageStackOptions options,
        ImageStackCalibration calibration, CancellationToken cancellationToken = default) =>
        OpenAsync(referencePath, options, calibration, null, cancellationToken);

    public static Task<ImageStackSession> OpenAsync(
        string referencePath,
        ImageStackOptions options,
        ImageStackCalibration calibration,
        LibraryFileSession? fileSession, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(referencePath);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(calibration);

        if (options.CanvasMode == StackCanvasMode.Expanded)
            throw new ArgumentException("Use mosaic planning with the complete light list for an expanded canvas.", nameof(options));

        string configurationJson = fileSession?.OptionsJson(options) ?? options.ToJson();
        NativeCalibration nativeCalibration = NativeCalibration.From(calibration);
        string fullReferencePath = Path.GetFullPath(referencePath);

        return Task.Run(() =>
        {
            nint error = 0;
            nint rawHandle = NativeMethods.OpenLiveStacker(
                fullReferencePath,
                nativeCalibration.BiasPath,
                nativeCalibration.DarkPath,
                nativeCalibration.FlatPath,
                nativeCalibration.DarkExposureSeconds,
                configurationJson,
                out error);
            if (rawHandle == 0)
            {
                throw NativeString.TakeError(
                    error,
                    "The Seiza core could not open the reference image.");
            }
            FreeUnexpectedError(error);
            return new ImageStackSession(new SafeLiveStackerHandle(rawHandle), fullReferencePath);
        }, cancellationToken);
    }

    /// <summary>
    /// Opens an empty stack on a shared geometry-only image. The selected
    /// channel light must be pushed first, followed by every other light.
    /// </summary>
    public static Task<ImageStackReferenceOpenResult> OpenWithReferenceImageAsync(string referenceImagePath,
        IReadOnlyList<string> channelReferencePaths, ImageStackOptions options,
        ImageStackCalibration calibration, CancellationToken cancellationToken = default) =>
        OpenWithReferenceImageAsync(referenceImagePath, channelReferencePaths, options, calibration, null, cancellationToken);

    public static Task<ImageStackReferenceOpenResult> OpenWithReferenceImageAsync(
        string referenceImagePath,
        IReadOnlyList<string> channelReferencePaths,
        ImageStackOptions options,
        ImageStackCalibration calibration,
        LibraryFileSession? fileSession, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(referenceImagePath);
        ArgumentNullException.ThrowIfNull(channelReferencePaths);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(calibration);
        if (channelReferencePaths.Count == 0)
        {
            throw new ArgumentException("Choose at least one channel reference light.", nameof(channelReferencePaths));
        }
        if (options.CanvasMode == StackCanvasMode.Expanded)
            throw new ArgumentException("Expanded mosaics cannot use a shared fixed alignment image.", nameof(options));
        string fullReferenceImagePath = Path.GetFullPath(referenceImagePath);
        string[] fullChannelPaths = channelReferencePaths.Select(path =>
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            return Path.GetFullPath(path);
        }).ToArray();
        if (fullChannelPaths.Distinct(StringComparer.OrdinalIgnoreCase).Count() != fullChannelPaths.Length)
        {
            throw new ArgumentException("Channel reference candidates must be distinct.", nameof(channelReferencePaths));
        }
        string configurationJson = fileSession?.OptionsJson(options) ?? options.ToJson();
        NativeCalibration nativeCalibration = NativeCalibration.From(calibration);
        string channelPathsJson = JsonSerializer.Serialize(fullChannelPaths, SeizaJsonSerializerContext.Default.StringArray);

        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            StackingCoreCapabilities capabilities = StackingCoreCapabilities.Current;
            capabilities.RequireReferenceImage(needsFallback: fullChannelPaths.Length > 1);
            nint selectionJson = 0;
            nint error = 0;
            nint rawHandle = capabilities.SupportsReferenceImageCandidates
                ? NativeMethods.OpenLiveStackerWithReferenceImageCandidates(
                    fullReferenceImagePath, channelPathsJson,
                    nativeCalibration.BiasPath, nativeCalibration.DarkPath, nativeCalibration.FlatPath,
                    nativeCalibration.DarkExposureSeconds, configurationJson, out selectionJson, out error)
                : NativeMethods.OpenLiveStackerWithReferenceImage(
                    fullReferenceImagePath, fullChannelPaths[0],
                    nativeCalibration.BiasPath, nativeCalibration.DarkPath, nativeCalibration.FlatPath,
                    nativeCalibration.DarkExposureSeconds, configurationJson, out error);
            // Establish ownership before inspecting any returned strings or
            // cancellation. No synchronous native work is detached on cancel.
            var handle = new SafeLiveStackerHandle(rawHandle);
            try
            {
                string? selectionText = selectionJson == 0
                    ? null
                    : NativeString.TakeOwned(selectionJson, string.Empty);
                Exception? failure = error == 0
                    ? null
                    : NativeString.TakeError(error, "The Seiza core could not align a channel reference.");
                cancellationToken.ThrowIfCancellationRequested();
                if (handle.IsInvalid)
                {
                    throw failure ?? new SeizaCoreException("The Seiza core could not align a channel reference.");
                }
                StackAlignmentReferenceSelection selection = capabilities.SupportsReferenceImageCandidates
                    ? JsonSerializer.Deserialize(
                        selectionText ?? throw new SeizaCoreException("Seiza returned no alignment reference selection."),
                        SeizaJsonSerializerContext.Default.StackAlignmentReferenceSelection)
                        ?? throw new SeizaCoreException("Seiza returned no alignment reference selection.")
                    : new(1, 0, fullChannelPaths[0], []);
                selection.Validate(fullChannelPaths);
                LiveStackNativeState state = ReadState(handle);
                if (state.ReferenceIntegrated != false || state.AcceptedFrames != 0 || state.RejectedFrames != 0 ||
                    !StackSourceIdentity.RefersToSameFile(state.ReferenceImagePath, fullReferenceImagePath))
                {
                    throw new SeizaCoreException("Seiza returned an inconsistent shared-reference stack.");
                }
                cancellationToken.ThrowIfCancellationRequested();
                var session = new ImageStackSession(handle, selection.ChannelReferencePath, selection);
                return new ImageStackReferenceOpenResult(session, selection);
            }
            catch
            {
                handle.Dispose();
                throw;
            }
        }, cancellationToken);
    }

    public static Task<ImageStackSession> ResumeAsync(
        string contextPath,
        CancellationToken cancellationToken = default) => ResumeAsync(contextPath, null, cancellationToken);

    public static Task<ImageStackSession> ResumeAsync(
        string contextPath,
        ImageStackOptions? gpuOptions,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contextPath);
        string fullContextPath = Path.GetFullPath(contextPath);
        string? gpuJson = gpuOptions?.ToGpuJson();

        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (gpuJson is not null) StackingCoreCapabilities.Current.RequireGpuResume();
            nint error;
            nint rawHandle = gpuJson is null
                ? NativeMethods.OpenLiveStackerContext(fullContextPath, out error)
                : NativeMethods.OpenLiveStackerContextWithGpu(fullContextPath, gpuJson, out error);
            var handle = new SafeLiveStackerHandle(rawHandle);
            try
            {
                Exception? failure = error == 0 ? null : NativeString.TakeError(error, "The Seiza core could not resume the saved stack.");
                cancellationToken.ThrowIfCancellationRequested();
                if (handle.IsInvalid) throw failure ?? new SeizaCoreException("The Seiza core could not resume the saved stack.");
                return new ImageStackSession(handle);
            }
            catch { handle.Dispose(); throw; }
        }, cancellationToken);
    }

    public static unsafe IReadOnlyList<int> GetSnrMeasurementDepths(int totalFrames)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(totalFrames);
        nuint count = NativeMethods.GetStackSnrCheckpointDepths((nuint)totalFrames, null, 0);
        if (count == 0)
        {
            return [];
        }

        int length = checked((int)count);
        var nativeDepths = new nuint[length];
        fixed (nuint* output = nativeDepths)
        {
            nuint actual = NativeMethods.GetStackSnrCheckpointDepths(
                (nuint)totalFrames,
                output,
                (nuint)nativeDepths.Length);
            if (actual != count)
            {
                throw new SeizaCoreException(
                    "The Seiza core returned an inconsistent SNR measurement schedule.");
            }
        }

        return nativeDepths.Select(depth => checked((int)depth)).ToArray();
    }

    public Task<ImageStackPushResult> PushFrameAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string fullPath = Path.GetFullPath(path);
        return RunAsync(handle => PushFrame(handle, fullPath), cancellationToken);
    }

    public Task<ImageStackPushResult> PushCalibratedFrameAsync(string path, LibraryPreparedPlan plan,
        bool expanded, CancellationToken token = default) => RunAsync(handle =>
    {
        plan.VerifyActive(path);
        if (!expanded) ApplyFileSession(handle, plan.Session(path));
        // Gate replacement and push share this handle's exclusive executor.
        return PushFrame(handle, path);
    }, token);

    private static unsafe void ApplyFileSession(SafeLiveStackerHandle handle, LibraryFileSession session)
    {
        if (session.Pedestal is not null || session.NormalizedFullScale is not null)
            throw new InvalidOperationException("This session requires the session-aware opener.");
        NativeMethods.GetDefaultMatchTolerances(out NativeMatchTolerances gate);
        gate.Known = 0x7f;
        double Value(string key, double fallback) => session.Tolerances[key]?.GetValue<double>() ?? fallback;
        gate.ExposureSeconds = Value("exposureSeconds", gate.ExposureSeconds);
        gate.ExposureFraction = Value("exposureFraction", gate.ExposureFraction);
        gate.DarkTemperatureC = Value("darkTemperatureC", gate.DarkTemperatureC);
        gate.MasterTemperatureC = Value("masterTemperatureC", gate.MasterTemperatureC);
        gate.RotationDeg = Value("rotationDeg", gate.RotationDeg);
        gate.FocalLengthMm = Value("focalLengthMm", gate.FocalLengthMm);
        gate.FlatSessionSeconds = checked((ulong)Value("flatSessionSeconds", gate.FlatSessionSeconds));
        if (session.Tolerances["allowFlatGainOffsetMismatch"]?.GetValue<bool>() == true) gate.Known |= 0x80;
        nint native = handle.DangerousGetHandle();
        if (!NativeMethods.SetLiveStackerMatchTolerances(native, &gate, out nint error))
            throw NativeString.TakeError(error, "Could not apply the calibration matching gate.");
        FreeUnexpectedError(error);
        var rotation = session.Tolerances["lightRotation"];
        uint basis = rotation?["basis"]?.GetValue<string>() switch { "measured" => 1u, "unknown" => 2u, _ => 0u };
        if (!NativeMethods.SetLiveStackerLightRotation(native, basis, rotation?["degrees"]?.GetValue<double>() ?? 0, out error))
            throw NativeString.TakeError(error, "Could not apply the calibration rotation gate.");
        FreeUnexpectedError(error);
        if (!NativeMethods.SetLiveStackerCalibration(native, session.Bias, session.Dark, session.Flat,
            session.DarkExposureSeconds ?? 0, out error))
            throw NativeString.TakeError(error, "Could not apply the calibration masters.");
        FreeUnexpectedError(error);
    }

    public Task<ImageStackPipelineResult> PushFramesAsync(
        IReadOnlyList<string> paths,
        nuint workers = 0,
        nuint maxInFlightBytes = 0,
        float normalizedFullScale = 0,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (!float.IsFinite(normalizedFullScale) || normalizedFullScale < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(normalizedFullScale),
                "The normalized full scale must be finite and non-negative.");
        }

        string[] fullPaths = paths.Select(path =>
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            return Path.GetFullPath(path);
        }).ToArray();
        if (fullPaths.Length == 0)
        {
            return Task.FromResult(new ImageStackPipelineResult([], 0, 0, 0));
        }

        string pathsJson = JsonSerializer.Serialize(
            fullPaths,
            SeizaJsonSerializerContext.Default.StringArray);
        return RunAsync(
            handle => PushFrames(
                handle,
                pathsJson,
                workers,
                maxInFlightBytes,
                normalizedFullScale),
            cancellationToken);
    }

    public Task<LiveStackNativeState> GetStateAsync(
        CancellationToken cancellationToken = default) =>
        RunAsync(ReadState, cancellationToken);

    public Task<ImageStackSessionCounts> GetCountsAsync(
        CancellationToken cancellationToken = default) =>
        RunAsync(handle => new ImageStackSessionCounts(
            checked((int)NativeMethods.GetLiveStackerAcceptedFrames(handle.DangerousGetHandle())),
            checked((int)NativeMethods.GetLiveStackerRejectedFrames(handle.DangerousGetHandle()))),
            cancellationToken);

    public Task SaveContextAsync(
        string contextPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contextPath);
        string fullContextPath = Path.GetFullPath(contextPath);
        return RunAsync(
            handle => SaveContext(handle, fullContextPath),
            cancellationToken);
    }

    /// <summary>
    /// Checkpoints and reads the matching native identity under one session
    /// gate, so a calibration swap or frame push cannot make the returned
    /// state describe a later accumulator than the file on disk.
    /// </summary>
    public Task<LiveStackNativeState> SaveContextAndGetStateAsync(
        string contextPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contextPath);
        string fullContextPath = Path.GetFullPath(contextPath);
        return RunAsync(handle =>
        {
            SaveContext(handle, fullContextPath);
            return ReadState(handle);
        }, cancellationToken);
    }

    /// <summary>Replaces masters after validating geometry/layout. Each subsequent light
    /// must match its active masters' sensor/optical metadata. This does not recalibrate
    /// expanded planning references or make separate gate setters one transaction.</summary>
    public Task SetCalibrationAsync(
        ImageStackCalibration calibration,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(calibration);
        NativeCalibration nativeCalibration = NativeCalibration.From(calibration);
        return RunAsync(handle =>
        {
            nint error = 0;
            if (!NativeMethods.SetLiveStackerCalibration(
                    handle.DangerousGetHandle(),
                    nativeCalibration.BiasPath,
                    nativeCalibration.DarkPath,
                    nativeCalibration.FlatPath,
                    nativeCalibration.DarkExposureSeconds,
                    out error))
            {
                throw NativeString.TakeError(
                    error,
                    "The Seiza core could not change the calibration masters.");
            }
            FreeUnexpectedError(error);
        }, cancellationToken);
    }

    public Task<ImageStackSnrSample?> MeasureDepthAsync(
        CancellationToken cancellationToken = default) =>
        RunAsync(MeasureDepth, cancellationToken);

    public Task<ImageStackLiveView> CopyLiveViewAsync(
        CancellationToken cancellationToken = default) =>
        RunAsync(CopyLiveView, cancellationToken);

    public Task<RenderedImageData> RenderPreviewAsync(
        string processingConfigurationJson,
        uint maxDimension,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(processingConfigurationJson);
        ArgumentOutOfRangeException.ThrowIfZero(maxDimension);
        return RunAsync(
            handle => RenderPreview(handle, processingConfigurationJson, maxDimension),
            cancellationToken);
    }

    public Task<ImageStackSnapshot> SnapshotAsync(
        CancellationToken cancellationToken = default) =>
        RunAsync(CreateSnapshot, cancellationToken);

    public Task<ImageStackExportSnapshot> ExportSnapshotAsync(
        CancellationToken cancellationToken = default) =>
        RunAsync(CreateExportSnapshot, cancellationToken);

    internal Task RetainMosaicFramesAsync(string directory, CancellationToken token) =>
        RunAsync(handle =>
        {
            if (!NativeMethods.RetainStackFrames(handle.DangerousGetHandle(), directory, out nint error))
                throw NativeString.TakeError(error, "Could not reserve mosaic scratch storage.");
            FreeUnexpectedError(error);
        }, token);

    /// <summary>
    /// Integrates every accepted frame again from its source file with
    /// leave-one-out rejection and returns the result as a new snapshot.
    /// The live stacker is unchanged, so this must run before
    /// <see cref="FinishAsync"/>. A sigma of zero selects the native default.
    /// </summary>
    /// <remarks>
    /// <paramref name="progress"/> is reported synchronously on the worker
    /// thread before each frame is read.
    /// </remarks>
    public Task<ImageStackSnapshot> ReintegrateAsync(
        float lowSigma,
        float highSigma,
        IProgress<ImageStackReintegrationProgress>? progress,
        CancellationToken cancellationToken = default) =>
        ReplayAsync(lowSigma, highSigma, progress, null, cancellationToken);

    // Unlike the preview replay, final mosaic replay frees the live canvas before
    // allocating the output. A consumed handle cannot be used for a fallback.
    internal Task<ImageStackSnapshot> FinishMosaicAsync(float lowSigma, float highSigma,
        IProgress<ImageStackReintegrationProgress>? progress, string directory, CancellationToken cancellationToken) =>
        ReplayAsync(lowSigma, highSigma, progress, directory, cancellationToken);

    private async Task<ImageStackSnapshot> ReplayAsync(float lowSigma, float highSigma,
        IProgress<ImageStackReintegrationProgress>? progress, string? finishDirectory, CancellationToken cancellationToken)
    {
        if (!float.IsFinite(lowSigma) || lowSigma < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(lowSigma),
                "The low sigma must be finite and non-negative.");
        }
        if (!float.IsFinite(highSigma) || highSigma < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(highSigma),
                "The high sigma must be finite and non-negative.");
        }

        nint rawSignal = NativeMethods.CreateCancelSignal();
        if (rawSignal == 0)
        {
            throw new SeizaCoreException(
                "The Seiza core could not create a cancellation signal.");
        }
        using var signal = new SafeCancelSignalHandle(rawSignal);
        using CancellationTokenRegistration registration = cancellationToken.Register(
            static state => ((SafeCancelSignalHandle)state!).Cancel(),
            signal);

        return await RunAsync(
            handle =>
            {
                try
                {
                    return Reintegrate(handle, lowSigma, highSigma, signal, progress, finishDirectory, cancellationToken);
                }
                finally
                {
                    if (handle.IsClosed)
                    {
                        _handle = null;
                        _finished = true;
                    }
                }
            },
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<ImageStackSnapshot> FinishAsync(
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            SafeLiveStackerHandle liveHandle = RequireHandle();
            cancellationToken.ThrowIfCancellationRequested();
            return await Task.Run(() =>
            {
                string[] protectedPaths = GetProtectedPaths(liveHandle);
                nint error = 0;
                nint rawSnapshot;
                try
                {
                    rawSnapshot = liveHandle.Finish(out error);
                }
                finally
                {
                    _handle = null;
                    _finished = true;
                    liveHandle.Dispose();
                }

                if (rawSnapshot == 0)
                {
                    throw NativeString.TakeError(
                        error,
                        "The Seiza core could not finish the image stack.");
                }
                FreeUnexpectedError(error);
                return CreateOwnedSnapshot(rawSnapshot, protectedPaths);
            }, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        _gate.Wait();
        try
        {
            DisposeHandle();
        }
        finally
        {
            _gate.Release();
        }
        GC.SuppressFinalize(this);
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            DisposeHandle();
        }
        finally
        {
            _gate.Release();
        }
        GC.SuppressFinalize(this);
    }

    private async Task<T> RunAsync<T>(
        Func<SafeLiveStackerHandle, T> operation,
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            SafeLiveStackerHandle handle = RequireHandle();
            cancellationToken.ThrowIfCancellationRequested();
            return await Task.Run(
                () => operation(handle),
                CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task RunAsync(
        Action<SafeLiveStackerHandle> operation,
        CancellationToken cancellationToken)
    {
        await RunAsync(handle =>
        {
            operation(handle);
            return true;
        }, cancellationToken).ConfigureAwait(false);
    }

    private SafeLiveStackerHandle RequireHandle()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_finished)
        {
            throw new InvalidOperationException("The live stack has already been finalized.");
        }
        return _handle
            ?? throw new ObjectDisposedException(nameof(ImageStackSession));
    }

    private void DisposeHandle()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _handle?.Dispose();
        _handle = null;
    }

    private static ImageStackPushResult PushFrame(
        SafeLiveStackerHandle handle,
        string path)
    {
        nint error = 0;
        nint response = NativeMethods.PushLiveStackerFrameJson(
            handle.DangerousGetHandle(),
            path,
            out error);
        if (response == 0)
        {
            return new ImageStackPushResult(
                new ImageStackDisposition(
                    path,
                    false,
                    NativeString.TakeOwned(error, "The frame could not be read.")),
                NativeFailure: true);
        }

        FreeUnexpectedError(error);
        string json = NativeString.TakeOwned(
            response,
            "The Seiza core returned an invalid stacking result.");
        ImageStackDisposition disposition = JsonSerializer.Deserialize(
            json,
            SeizaJsonSerializerContext.Default.ImageStackDisposition)
            ?? throw new SeizaCoreException(
                "The Seiza core returned an invalid stacking result.");
        return new ImageStackPushResult(disposition, NativeFailure: false);
    }

    private static ImageStackPipelineResult PushFrames(
        SafeLiveStackerHandle handle,
        string pathsJson,
        nuint workers,
        nuint maxInFlightBytes,
        float normalizedFullScale)
    {
        nint error = 0;
        nint response = NativeMethods.PushLiveStackerFramesJson(
            handle.DangerousGetHandle(),
            pathsJson,
            workers,
            maxInFlightBytes,
            normalizedFullScale,
            out error);
        if (response == 0)
        {
            throw NativeString.TakeError(
                error,
                "The Seiza core could not process the stack frames.");
        }

        FreeUnexpectedError(error);
        string json = NativeString.TakeOwned(
            response,
            "The Seiza core returned an invalid pipelined stacking result.");
        return JsonSerializer.Deserialize(
            json,
            SeizaJsonSerializerContext.Default.ImageStackPipelineResult)
            ?? throw new SeizaCoreException(
                "The Seiza core returned an invalid pipelined stacking result.");
    }

    private static void SaveContext(SafeLiveStackerHandle handle, string contextPath)
    {
        nint error = 0;
        if (!NativeMethods.SaveLiveStackerContext(
                handle.DangerousGetHandle(),
                contextPath,
                out error))
        {
            throw NativeString.TakeError(
                error,
                "The Seiza core could not checkpoint the live stack.");
        }
        FreeUnexpectedError(error);
    }

    private static LiveStackNativeState ReadState(SafeLiveStackerHandle handle)
    {
        nint error = 0;
        nint response = NativeMethods.GetLiveStackerStateJson(
            handle.DangerousGetHandle(),
            out error);
        if (response == 0)
        {
            throw NativeString.TakeError(
                error,
                "The Seiza core could not describe the live stack.");
        }

        FreeUnexpectedError(error);
        string json = NativeString.TakeOwned(
            response,
            "The Seiza core returned invalid live-stack state.");
        LiveStackNativeState state = JsonSerializer.Deserialize(
            json,
            SeizaJsonSerializerContext.Default.LiveStackNativeState)
            ?? throw new SeizaCoreException(
                "The Seiza core returned invalid live-stack state.");
        ValidateNativeState(state);
        return state;
    }

    internal static void ValidateNativeState(LiveStackNativeState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        bool unintegratedReference = state.ReferenceIntegrated == false;
        if (state.SchemaVersion != LiveStackNativeState.CurrentSchemaVersion ||
            string.IsNullOrWhiteSpace(state.CoreVersion) ||
            state.Width <= 0 ||
            state.Height <= 0 ||
            state.Channels is not (1 or 3) ||
            state.AcceptedFrames < 0 || state.RejectedFrames < 0 ||
            (state.AcceptedFrames == 0 && !unintegratedReference) ||
            // An expanded canvas starts empty without an external fixed image.
            (state.ReferenceImagePath is not null && string.IsNullOrWhiteSpace(state.ReferenceImagePath)) ||
            (!unintegratedReference && state.ReferenceImagePath is not null) ||
            string.IsNullOrWhiteSpace(state.ConfigurationFingerprint) ||
            state.ConfigurationFingerprint.Length != 64 ||
            state.ConfigurationFingerprint.Any(character =>
                character is not (>= '0' and <= '9') and not (>= 'a' and <= 'f')) ||
            state.InputMode is not ("calibrate-and-prepare" or "prepared-only") ||
            state.InputPaths is null ||
            state.InputPaths.Any(string.IsNullOrWhiteSpace))
        {
            throw new SeizaCoreException(
                "The Seiza core returned invalid live-stack state.");
        }
    }

    private static unsafe ImageStackSnrSample? MeasureDepth(SafeLiveStackerHandle handle)
    {
        NativeSnrSample native = default;
        nint error = 0;
        int result = NativeMethods.MeasureLiveStackerDepth(
            handle.DangerousGetHandle(),
            &native,
            out error);
        if (result == 0)
        {
            if (error != 0)
            {
                throw NativeString.TakeError(
                    error,
                    "The Seiza core could not measure stack depth.");
            }
            return null;
        }
        if (result != 1)
        {
            throw NativeString.TakeError(
                error,
                "The Seiza core could not measure stack depth.");
        }
        FreeUnexpectedError(error);

        int channelCount = checked((int)native.ChannelCount);
        if (channelCount is < 0 or > NativeSnrSample.MaximumChannels)
        {
            throw new SeizaCoreException(
                "The Seiza core returned an invalid SNR channel count.");
        }

        var channelNoise = new double[channelCount];
        for (int index = 0; index < channelCount; index++)
        {
            channelNoise[index] = native.ChannelNoise[index];
        }
        return new ImageStackSnrSample(
            native.Frames,
            native.Noise,
            native.Background,
            native.Signal,
            native.Snr,
            channelNoise);
    }

    private static unsafe ImageStackLiveView CopyLiveView(SafeLiveStackerHandle handle)
    {
        nint stacker = handle.DangerousGetHandle();
        int width = checked((int)NativeMethods.GetLiveStackerWidth(stacker));
        int height = checked((int)NativeMethods.GetLiveStackerHeight(stacker));
        int channels = checked((int)NativeMethods.GetLiveStackerChannels(stacker));
        int length = checked((int)NativeMethods.GetLiveStackerDataLength(stacker));
        int expectedLength = checked(width * height * channels);
        nint meanPointer = NativeMethods.GetLiveStackerMean(stacker);
        nint coveragePointer = NativeMethods.GetLiveStackerCoverage(stacker);
        nint rejectedPointer = NativeMethods.GetLiveStackerRejectedSamples(stacker);
        if (width <= 0 || height <= 0 || channels <= 0 ||
            length != expectedLength || meanPointer == 0 ||
            coveragePointer == 0 || rejectedPointer == 0)
        {
            throw new SeizaCoreException(
                "The Seiza core returned an invalid live-stack view.");
        }

        var mean = GC.AllocateUninitializedArray<float>(length);
        var coverage = GC.AllocateUninitializedArray<uint>(length);
        var rejectedSamples = GC.AllocateUninitializedArray<uint>(length);
        Marshal.Copy(meanPointer, mean, 0, length);
        new ReadOnlySpan<uint>((void*)coveragePointer, length).CopyTo(coverage);
        new ReadOnlySpan<uint>((void*)rejectedPointer, length).CopyTo(rejectedSamples);

        return new ImageStackLiveView(
            width,
            height,
            channels,
            checked((int)NativeMethods.GetLiveStackerAcceptedFrames(stacker)),
            checked((int)NativeMethods.GetLiveStackerRejectedFrames(stacker)),
            mean,
            coverage,
            rejectedSamples);
    }

    private static RenderedImageData RenderPreview(
        SafeLiveStackerHandle handle,
        string processingConfigurationJson,
        uint maxDimension)
    {
        nint error = 0;
        nint rawImage = NativeMethods.RenderLiveStackerPreview(
            handle.DangerousGetHandle(),
            processingConfigurationJson,
            maxDimension,
            out error);
        if (rawImage == 0)
        {
            throw NativeString.TakeError(
                error,
                "The Seiza core could not render the live stack preview.");
        }

        FreeUnexpectedError(error);
        using var image = new SafeRenderedImageHandle(rawImage);
        return SeizaCore.CopyRenderedImage(image);
    }

    private static ImageStackSnapshot CreateSnapshot(SafeLiveStackerHandle handle)
    {
        string[] protectedPaths = GetProtectedPaths(handle);
        nint error = 0;
        nint rawSnapshot = NativeMethods.SnapshotLiveStacker(
            handle.DangerousGetHandle(),
            out error);
        if (rawSnapshot == 0)
        {
            throw NativeString.TakeError(
                error,
                "The Seiza core could not snapshot the live stack.");
        }

        FreeUnexpectedError(error);
        return CreateOwnedSnapshot(rawSnapshot, protectedPaths);
    }

    private static unsafe ImageStackSnapshot Reintegrate(
        SafeLiveStackerHandle handle,
        float lowSigma,
        float highSigma,
        SafeCancelSignalHandle signal,
        IProgress<ImageStackReintegrationProgress>? progress,
        string? finishDirectory,
        CancellationToken cancellationToken)
    {
        string[] protectedPaths = GetProtectedPaths(handle);
        GCHandle callbackState = progress is null ? default : GCHandle.Alloc(progress);
        nint error = 0;
        nint rawSnapshot;
        try
        {
            nint context = callbackState.IsAllocated ? GCHandle.ToIntPtr(callbackState) : 0;
            rawSnapshot = finishDirectory is null
                ? NativeMethods.ReintegrateLiveStacker(handle.DangerousGetHandle(), lowSigma, highSigma,
                    signal.DangerousGetHandle(), &ReintegrateProgressCallback, context, out error)
                : handle.FinishReintegration(lowSigma, highSigma, finishDirectory,
                    signal.DangerousGetHandle(), &ReintegrateProgressCallback, context, out error);
        }
        finally
        {
            if (callbackState.IsAllocated)
            {
                callbackState.Free();
            }
        }

        if (rawSnapshot == 0)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                FreeUnexpectedError(error);
                throw new OperationCanceledException(cancellationToken);
            }
            throw NativeString.TakeError(
                error,
                "The Seiza core could not remove transients from the stack.");
        }
        FreeUnexpectedError(error);
        return CreateOwnedSnapshot(rawSnapshot, protectedPaths);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void ReintegrateProgressCallback(
        uint pass,
        nuint index,
        nuint count,
        nint context)
    {
        try
        {
            if (context == 0)
            {
                return;
            }
            GCHandle callbackState = GCHandle.FromIntPtr(context);
            if (callbackState.Target is IProgress<ImageStackReintegrationProgress> progress)
            {
                progress.Report(new ImageStackReintegrationProgress(
                    checked((int)pass),
                    checked((int)index),
                    checked((int)count)));
            }
        }
        catch
        {
            // Managed exceptions must never cross the native callback boundary.
        }
    }

    private static ImageStackExportSnapshot CreateExportSnapshot(
        SafeLiveStackerHandle handle)
    {
        string[] protectedPaths = GetProtectedPaths(handle);
        nint stacker = handle.DangerousGetHandle();
        int acceptedFrames = checked((int)NativeMethods.GetLiveStackerAcceptedFrames(stacker));
        int rejectedFrames = checked((int)NativeMethods.GetLiveStackerRejectedFrames(stacker));
        nint error = 0;
        nint rawSnapshot = NativeMethods.ExportLiveStackerSnapshot(stacker, out error);
        if (rawSnapshot == 0)
        {
            throw NativeString.TakeError(
                error,
                "The Seiza core could not create a lightweight stack export snapshot.");
        }

        FreeUnexpectedError(error);
        var exportHandle = new SafeStackExportSnapshotHandle(rawSnapshot);
        try
        {
            return new ImageStackExportSnapshot(
                exportHandle,
                acceptedFrames,
                rejectedFrames,
                protectedPaths);
        }
        catch
        {
            exportHandle.Dispose();
            throw;
        }
    }

    private static string[] GetProtectedPaths(SafeLiveStackerHandle handle)
    {
        LiveStackNativeState state = ReadState(handle);
        return state.ReferenceImagePath is string shared
            ? [.. state.InputPaths, shared]
            : [.. state.InputPaths];
    }

    private static ImageStackSnapshot CreateOwnedSnapshot(nint rawSnapshot, string[] protectedPaths)
    {
        var handle = new SafeStackSnapshotHandle(rawSnapshot);
        try
        {
            return new ImageStackSnapshot(handle, protectedPaths);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private static void FreeUnexpectedError(nint error)
    {
        if (error != 0)
        {
            _ = NativeString.TakeOwned(error, string.Empty);
        }
    }

    private readonly record struct NativeCalibration(
        string? BiasPath,
        string? DarkPath,
        string? FlatPath,
        double DarkExposureSeconds)
    {
        public static NativeCalibration From(ImageStackCalibration calibration)
        {
            if (calibration.OverridesDarkExposure && calibration.DarkPath is null)
            {
                throw new ArgumentException(
                    "Choose a master dark before overriding its exposure.",
                    nameof(calibration));
            }
            if (calibration.OverridesDarkExposure &&
                (!double.IsFinite(calibration.DarkExposureSeconds) ||
                 calibration.DarkExposureSeconds <= 0))
            {
                throw new ArgumentException(
                    "The master-dark exposure must be positive.",
                    nameof(calibration));
            }

            return new NativeCalibration(
                FullPathOrNull(calibration.BiasPath),
                FullPathOrNull(calibration.DarkPath),
                FullPathOrNull(calibration.FlatPath),
                calibration.OverridesDarkExposure
                    ? calibration.DarkExposureSeconds
                    : 0);
        }

        private static string? FullPathOrNull(string? path) =>
            string.IsNullOrWhiteSpace(path) ? null : Path.GetFullPath(path);
    }
}

/// <summary>One filter's lights and masters on a shared mosaic canvas.</summary>
internal sealed record MosaicCanvasChannel(IReadOnlyList<string> Paths, ImageStackCalibration Calibration)
{
    // Matches the core's CanvasChannel: camelCase, unknown fields refused.
    internal static string ToJson(IEnumerable<(string[] Paths, string? Bias, string? Dark, string? Flat, double DarkExposureSeconds)> channels)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartArray();
            foreach (var channel in channels)
            {
                writer.WriteStartObject();
                writer.WriteStartArray("paths");
                foreach (string path in channel.Paths) writer.WriteStringValue(path);
                writer.WriteEndArray();
                if (channel.Bias is not null) writer.WriteString("bias", channel.Bias);
                if (channel.Dark is not null) writer.WriteString("dark", channel.Dark);
                if (channel.Flat is not null) writer.WriteString("flat", channel.Flat);
                // Zero means no override, as in the single-filter opener.
                if (channel.DarkExposureSeconds != 0) writer.WriteNumber("darkExposureSeconds", channel.DarkExposureSeconds);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }
        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }
}

internal sealed record ImageStackReferenceOpenResult(
    ImageStackSession Session,
    StackAlignmentReferenceSelection Selection);

internal static class StackOutputProtection
{
    public static void ValidateDestination(string outputPath, IReadOnlyList<string> protectedPaths)
    {
        // New destinations need only lexical checks. Avoid opening every source
        // in a large stack when no existing file can alias the destination.
        bool destinationExists = File.Exists(outputPath);
        foreach (string input in protectedPaths)
        {
            if (LiveStackPath.Equals(input, outputPath) ||
                (destinationExists && StackSourceIdentity.RefersToSameFile(outputPath, input)))
            {
                throw new SeizaCoreException(
                    "The stack output must not replace a light, calibration master, or shared alignment reference image.");
            }
        }
    }
}

internal static class StackSourceIdentity
{
    public static bool RefersToSameFile(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
        {
            return false;
        }
        if (LiveStackPath.Equals(left, right))
        {
            return true;
        }
        return WindowsFileIdentity.TryGet(left) is string leftIdentity &&
            string.Equals(leftIdentity, WindowsFileIdentity.TryGet(right), StringComparison.Ordinal);
    }
}
