using System.Runtime.InteropServices;
using System.Text.Json;
using Seiza.App.Interop;
using Seiza.App.Models;

namespace Seiza.App.Services;

internal static partial class ImageStackService
{
    [LibraryImport("seiza_cabi", EntryPoint = "seiza_stack_mosaic_order_json", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint MosaicOrder(string paths, out nint error);

    // Sorting can undo the central panel selected on import. Choose again on
    // the final filter group, with deterministic tie breaking across imports.
    internal static string[] OrderMosaicPanels(IReadOnlyList<string> inputs, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // A master can carry one exposure's time from an unrelated night.
        // Use a stable path order for solved panels before picking the center.
        var panels = inputs.Select(Path.GetFullPath).Order(StringComparer.Ordinal).ToList();
        return StackInputRouting.SelectAnchor(panels, token)
            ? panels.ToArray()
            : OrderMosaicInputs(inputs, token);
    }

    internal static string[] OrderMosaicInputs(IReadOnlyList<string> inputs, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string[] paths = inputs.Select(Path.GetFullPath).ToArray();
        string json = JsonSerializer.Serialize(paths, SeizaJsonSerializerContext.Default.StringArray);
        nint result = MosaicOrder(json, out nint error);
        if (result == 0) throw NativeString.TakeError(error, "Could not order mosaic lights.");
        if (error != 0) NativeMethods.FreeString(error);
        using var order = JsonDocument.Parse(NativeString.TakeOwned(result, string.Empty));
        token.ThrowIfCancellationRequested();
        return order.RootElement.EnumerateArray().Select(index => paths[index.GetInt32()]).ToArray();
    }

    // Bound full-frame reads on long nights. Put the middle first so ties
    // don't systematically favor either end of the observing window.
    internal static string[] MosaicReferenceSample(IReadOnlyList<string> ordered)
    {
        int count = Math.Min(17, ordered.Count);
        if (count < 2) return ordered.ToArray();
        return Enumerable.Range(0, count)
            .OrderBy(i => Math.Abs(2 * i - (count - 1)))
            .Select(i => ordered[(int)((long)i * (ordered.Count - 1) / (count - 1))])
            .ToArray();
    }

    public static async Task<ImageStackBatchResult> StackBatchAsync(
        IReadOnlyList<ImageStackJob> jobs,
        IProgress<ImageStackProgress>? progress,
        CancellationToken cancellationToken = default)
    {
        ImageStackValidation.ValidateBatch(jobs);
        string[] protectedBatchSourcePaths = ImageStackValidation.GetProtectedSourcePaths(jobs);
        if (jobs.Any(job => job.Request.Options.CanvasMode == StackCanvasMode.Expanded))
            StackingCoreCapabilities.Current.RequireExpandedCanvas();
        foreach (ImageStackJob job in jobs.Where(job => job.Request.AlignmentReferencePath is not null))
        {
            // Fail before any earlier group can write an output when a
            // published core has not yet caught up with the requested APIs.
            StackingCoreCapabilities.Current.RequireReferenceImage(
                needsFallback: job.Request.ChannelReferenceCandidates.Count > 1);
        }

        int totalFrames = jobs.Sum(job => job.Request.Inputs.Count);
        int completedBeforeJob = 0;
        int acceptedBeforeJob = 0;
        int rejectedBeforeJob = 0;
        var results = new List<ImageStackResult>(jobs.Count);

        foreach (ImageStackJob job in jobs)
        {
            ImageStackResult result;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                // An output that does not exist yet can still alias another
                // group's eventual output through a directory junction. Once
                // the first is published, later final-name checks must retain it.
                string[] protectedJobPaths = [.. protectedBatchSourcePaths,
                    .. jobs.Where(other => !ReferenceEquals(other, job))
                        .Select(other => other.Request.OutputPath)];
                result = await StackAsync(
                    job.Request,
                    protectedJobPaths,
                    update => progress?.Report(update with
                    {
                        Message = jobs.Count > 1
                            ? $"{job.Group.Title}: {update.Message}"
                            : update.Message,
                        CompletedFrames = completedBeforeJob + update.CompletedFrames,
                        TotalFrames = totalFrames,
                        AcceptedFrames = acceptedBeforeJob + update.AcceptedFrames,
                        RejectedFrames = rejectedBeforeJob + update.RejectedFrames,
                    }),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw new ImageStackBatchCanceledException(
                    results.Select(item => item.OutputPath).ToArray(),
                    cancellationToken);
            }
            catch (Exception exception) when (results.Count > 0)
            {
                throw new ImageStackBatchFailureException(
                    exception,
                    results.Select(item => item.OutputPath).ToArray());
            }
            results.Add(result);
            completedBeforeJob += job.Request.Inputs.Count;
            acceptedBeforeJob += result.AcceptedFrames;
            rejectedBeforeJob += result.RejectedFrames;
        }

        return new ImageStackBatchResult(results);
    }

    private static async Task<ImageStackResult> StackAsync(
        ImageStackRequest request,
        IReadOnlyList<string> protectedBatchSourcePaths,
        Action<ImageStackProgress>? progress,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string referenceNote = string.Empty;
        if (request.Options.CanvasMode == StackCanvasMode.Expanded)
        {
            progress?.Invoke(new ImageStackProgress(ImageStackProgressPhase.Preparing,
                request.PrestackedPanels ? "Ordering mosaic panels..." : "Ordering mosaic lights by capture time...", 0, request.Inputs.Count, 0, 0));
            // The detector samples by index. Plan and push this same sequence.
            string[] paths = await Task.Run(() =>
                request.PrestackedPanels && request.MosaicReferencePath is null
                    ? OrderMosaicPanels(request.Inputs, cancellationToken)
                    : OrderMosaicInputs(request.Inputs, cancellationToken),
                cancellationToken).ConfigureAwait(false);
            ImageStackOptions options = request.Options.Copy();
            options.LearnDefects = options.LearnDefects && paths.Length >= 3 &&
                request.LibraryPlan is null && request.Calibration.DarkPath is null;
            request = request with { Inputs = paths, Options = options };
            string? anchor = request.MosaicReferencePath;
            if (anchor is null && !request.PrestackedPanels && paths.Length > 1)
            {
                string[] sample = MosaicReferenceSample(paths);
                progress?.Invoke(new ImageStackProgress(ImageStackProgressPhase.Preparing,
                    $"Choosing a mosaic reference from {sample.Length} exposures…", 0, paths.Length, 0, 0));
                try
                {
                    anchor = (await StackReferenceService.ChooseAsync(sample, cancellationToken)
                        .ConfigureAwait(false)).ReferencePath;
                    referenceNote = $"Scored {sample.Length} candidate exposures. ";
                }
                catch (SeizaCoreException)
                {
                    // Scoring can fail on sparse fields that still register.
                    cancellationToken.ThrowIfCancellationRequested();
                    anchor = sample[0];
                    referenceNote = "Reference scoring failed. Tried a middle exposure. ";
                }
            }
            if (anchor is not null)
                request = request with { Inputs = request.InputsStartingWith(Path.GetFullPath(anchor)) };
        }
        progress?.Invoke(new ImageStackProgress(
            ImageStackProgressPhase.Preparing,
            request.Options.LearnDefects ? "Learning sensor defects from dithered lights…" : "Opening reference image…",
            0,
            request.Inputs.Count,
            0,
            0));

        LibraryPreparedPlan? plan = request.LibraryPlan;
        if (plan is not null)
        {
            await Task.Run(() => CalibrationLibraryService.Verify(plan.Review.Sources), cancellationToken).ConfigureAwait(false);
            if (request.Options.LearnDefects)
                throw new InvalidOperationException("Turn off learned sensor defects when using graded per-light calibration.");
        }
        ImageStackOptions preparedOptions = await StackDefectService.PrepareAsync(request.Inputs,
            request.Options, request.Calibration, cancellationToken).ConfigureAwait(false);
        ImageStackSession opened;
        StackAlignmentReferenceSelection? referenceSelection = null;
        if (preparedOptions.CanvasMode == StackCanvasMode.Expanded)
        {
            progress?.Invoke(new ImageStackProgress(ImageStackProgressPhase.Preparing,
                "Planning expanded mosaic canvas…", 0, request.Inputs.Count, 0, 0));
            opened = await ImageStackSession.OpenExpandedAsync(request.Inputs, preparedOptions,
                request.Calibration, plan, cancellationToken).ConfigureAwait(false);
        }
        else if (plan is not null)
        {
            ImageStackSession? selected = null;
            var failures = new List<string>();
            string[] candidates = request.ChannelReferenceCandidates.Count > 0 ? request.ChannelReferenceCandidates.ToArray() : [request.Inputs[0]];
            foreach (string candidate in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                plan.VerifyActive(candidate);
                LibraryFileSession fileSession = plan.Session(candidate);
                try
                {
                    if (request.AlignmentReferencePath is string geometry)
                    {
                        ImageStackReferenceOpenResult result = await ImageStackSession.OpenWithReferenceImageAsync(
                            geometry, [candidate], preparedOptions, fileSession.Calibration, fileSession, cancellationToken).ConfigureAwait(false);
                        selected = result.Session;
                        referenceSelection = new(1, Array.IndexOf(candidates, candidate), candidate,
                            candidates.Take(Array.IndexOf(candidates, candidate)).Select((p, i) => new StackAlignmentReferenceSkip(i, p, failures[i])).ToArray());
                    }
                    else selected = await ImageStackSession.OpenAsync(candidate, preparedOptions, fileSession.Calibration,
                        fileSession, cancellationToken).ConfigureAwait(false);
                    break;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception e) { failures.Add(e.Message); }
            }
            opened = selected ?? throw new SeizaCoreException("Could not open a calibrated reference. " + string.Join(" ", failures));
        }
        else if (request.AlignmentReferencePath is string alignmentPath)
        {
            ImageStackReferenceOpenResult result = await ImageStackSession.OpenWithReferenceImageAsync(
                alignmentPath,
                request.ChannelReferenceCandidates.Count > 0
                    ? request.ChannelReferenceCandidates : [request.Inputs[0]],
                preparedOptions,
                request.Calibration,
                cancellationToken).ConfigureAwait(false);
            opened = result.Session;
            referenceSelection = result.Selection;
        }
        else
        {
            opened = await ImageStackSession.OpenAsync(
                request.Inputs[0], preparedOptions, request.Calibration,
                cancellationToken).ConfigureAwait(false);
        }
        await using ImageStackSession session = opened;
        string? mosaicScratch = preparedOptions.MatchMosaicBackgrounds
            ? Path.GetDirectoryName(Path.GetFullPath(request.OutputPath)) : null;
        if (mosaicScratch is not null)
            await session.RetainMosaicFramesAsync(mosaicScratch, cancellationToken).ConfigureAwait(false);
        string[] orderedInputs = request.InputsStartingWith(
            referenceSelection?.ChannelReferencePath ?? opened.SelectedReferencePath ?? request.Inputs[0]);
        bool referenceIntegrated = request.AlignmentReferencePath is null && preparedOptions.CanvasMode != StackCanvasMode.Expanded;

        var dispositions = new List<ImageStackDisposition>(request.Inputs.Count - 1);
        var snrSamples = new List<ImageStackSnrSample>();
        bool expanded = preparedOptions.CanvasMode == StackCanvasMode.Expanded;
        var snrDepths = expanded ? null : new HashSet<int>(
            ImageStackSession.GetSnrMeasurementDepths(request.Inputs.Count));
        var attemptedSnrDepths = new HashSet<int>();
        string? snrWarning = null;
        int failedFrames = 0;
        ImageStackSessionCounts counts = await session.GetCountsAsync(cancellationToken)
            .ConfigureAwait(false);
        snrWarning = await TryMeasureSnrAsync(
            session,
            counts.AcceptedFrames,
            snrDepths,
            attemptedSnrDepths,
            snrSamples,
            includeCurrentDepth: false,
            cancellationToken).ConfigureAwait(false);
        progress?.Invoke(new ImageStackProgress(
            ImageStackProgressPhase.Stacking,
            referenceSelection is null
                ? Path.GetFileName(orderedInputs[0])
                : $"Channel reference: {Path.GetFileName(orderedInputs[0])}" +
                    (referenceSelection.Skipped.Length > 0
                        ? $" ({referenceSelection.Skipped.Length} earlier alignment candidates skipped)" : string.Empty),
            referenceIntegrated ? 1 : 0,
            request.Inputs.Count,
            counts.AcceptedFrames,
            counts.RejectedFrames));

        for (int index = referenceIntegrated ? 1 : 0; index < orderedInputs.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string path = orderedInputs[index];
            ImageStackPushResult push = await (plan is null ? session.PushFrameAsync(path, cancellationToken)
                : session.PushCalibratedFrameAsync(path, plan, preparedOptions.CanvasMode == StackCanvasMode.Expanded, cancellationToken))
                .ConfigureAwait(false);
            dispositions.Add(push.Disposition);
            if (push.NativeFailure)
            {
                failedFrames++;
            }
            if (!referenceIntegrated && index == 0 && !push.Disposition.Accepted)
            {
                throw new SeizaCoreException(
                    $"The {(preparedOptions.CanvasMode == StackCanvasMode.Expanded ? "mosaic anchor" : "channel reference")} could not be integrated: {push.Disposition.Reason}");
            }

            counts = await session.GetCountsAsync(cancellationToken).ConfigureAwait(false);
            string? measurementWarning = await TryMeasureSnrAsync(
                session,
                counts.AcceptedFrames,
                snrDepths,
                attemptedSnrDepths,
                snrSamples,
                includeCurrentDepth: false,
                cancellationToken).ConfigureAwait(false);
            snrWarning ??= measurementWarning;
            progress?.Invoke(new ImageStackProgress(
                ImageStackProgressPhase.Stacking,
                Path.GetFileName(path),
                index + 1,
                request.Inputs.Count,
                counts.AcceptedFrames,
                counts.RejectedFrames + failedFrames));
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (plan is not null) await Task.Run(() => CalibrationLibraryService.Verify(plan.Review.Sources), cancellationToken).ConfigureAwait(false);
        counts = await session.GetCountsAsync(cancellationToken).ConfigureAwait(false);
        if (counts.AcceptedFrames <= 1)
        {
            string reason = dispositions.FirstOrDefault(item => !item.Accepted)?.Reason
                ?? "All additional frames were rejected.";
            throw new SeizaCoreException(
                $"The stack needs at least two accepted frames. {reason}");
        }

        string? finalMeasurementWarning = await TryMeasureSnrAsync(
            session,
            counts.AcceptedFrames,
            snrDepths,
            attemptedSnrDepths,
            snrSamples,
            includeCurrentDepth: true,
            cancellationToken).ConfigureAwait(false);
        snrWarning ??= finalMeasurementWarning;

        int rejectedFrames = counts.RejectedFrames + failedFrames;
        ImageStackSnapshot? cleaned = null;
        try
        {
            string? transientNote = null;
            if (request.Options.RemoveTransients)
            {
                (cleaned, transientNote) = await ReintegrateAsync(
                    session,
                    mosaicScratch,
                    request,
                    progress,
                    counts.AcceptedFrames,
                    rejectedFrames,
                    cancellationToken).ConfigureAwait(false);
            }

            progress?.Invoke(new ImageStackProgress(
                ImageStackProgressPhase.Writing,
                $"Writing {Path.GetFileName(request.OutputPath)}…",
                request.Inputs.Count,
                request.Inputs.Count,
                counts.AcceptedFrames,
                rejectedFrames));

            // With a cleaned snapshot the live stacker is no longer needed;
            // disposing the session frees it without finalizing.
            ImageStackSnapshot? finished = cleaned is null
                ? await session.FinishAsync(cancellationToken).ConfigureAwait(false)
                : null;
            await using (finished)
            {
                ImageStackSnapshot output = cleaned ?? finished!;
                MosaicCoverage? coverage = expanded
                    ? await output.AnalyzeCoverageAsync(cancellationToken).ConfigureAwait(false) : null;
                await output.WriteFitsAsync(request.OutputPath, protectedBatchSourcePaths, cancellationToken)
                    .ConfigureAwait(false);

                return new ImageStackResult(
                    request.OutputPath,
                    output.AcceptedFrames,
                    output.RejectedFrames + failedFrames,
                    dispositions,
                    StackSnrAnalyzer.Analyze(snrSamples.Select(sample => new StackSnrMeasurement(
                        sample.Frames,
                        sample.Noise,
                        sample.Background,
                        sample.Signal))),
                    snrWarning,
                    transientNote,
                    referenceSelection,
                    session.CanvasNote is string note
                        ? $"{note} " +
                          (mosaicScratch is null ? string.Empty : "Final integration ran with overlap matching enabled. ") +
                          referenceNote + $"Using {Path.GetFileName(orderedInputs[0])} as the mosaic reference. " +
                          (preparedOptions.LearnedDefects is JsonElement map
                              ? $"Learned {map.GetProperty("pixels").GetArrayLength():N0} sensor defects from {map.GetProperty("frames").GetInt32()} lights."
                              : "Defect learning off.")
                        : null,
                    session.SensorRegions,
                    coverage);
            }
        }
        finally
        {
            if (cleaned is not null)
            {
                await cleaned.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Integrates the accepted frames again with leave-one-out rejection.
    /// Returns the cleaned snapshot, or a note saying why the step did not
    /// run. Only optional transient cleanup may fall back to the live stack.
    /// Explicit panel matching and cancellation propagate failures.
    /// </summary>
    private static async Task<(ImageStackSnapshot? Snapshot, string? Note)> ReintegrateAsync(
        ImageStackSession session,
        string? mosaicScratch,
        ImageStackRequest request,
        Action<ImageStackProgress>? progress,
        int acceptedFrames,
        int rejectedFrames,
        CancellationToken cancellationToken)
    {
        try
        {
            LiveStackNativeState state = await session.GetStateAsync(cancellationToken)
                .ConfigureAwait(false);
            if (state.ReintegrationUnavailable is string reason)
            {
                if (mosaicScratch is not null)
                    throw new SeizaCoreException($"Cannot match mosaic backgrounds. {reason}");
                return (null, ImageStackTransientRemoval.NotRemovedNote(reason));
            }

            void Report(ImageStackReintegrationProgress update) =>
                progress?.Invoke(new ImageStackProgress(
                    ImageStackProgressPhase.RemovingTransients,
                    mosaicScratch is null ? ImageStackTransientRemoval.Message(update)
                        : update.Pass == 0 ? "Matching panel backgrounds..."
                        : $"Integrating mosaic with overlap matching ({update.Index + 1}/{update.Count})",
                    request.Inputs.Count,
                    request.Inputs.Count,
                    acceptedFrames,
                    rejectedFrames,
                    ImageStackTransientRemoval.Fraction(update)));

            Report(new ImageStackReintegrationProgress(0, 0, acceptedFrames));
            var reporter = new InlineProgress<ImageStackReintegrationProgress>(Report);
            float low = request.Options.TransientLowSigma, high = request.Options.TransientHighSigma;
            ImageStackSnapshot snapshot = mosaicScratch is null
                ? await session.ReintegrateAsync(low, high, reporter, cancellationToken).ConfigureAwait(false)
                : await session.FinishMosaicAsync(low, high, reporter, mosaicScratch, cancellationToken).ConfigureAwait(false);
            return (snapshot, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (mosaicScratch is null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return (null, ImageStackTransientRemoval.NotRemovedNote(exception.Message));
        }
    }

    private static async Task<string?> TryMeasureSnrAsync(
        ImageStackSession session,
        int acceptedFrames,
        IReadOnlySet<int>? scheduledDepths,
        ISet<int> attemptedDepths,
        List<ImageStackSnrSample> samples,
        bool includeCurrentDepth,
        CancellationToken cancellationToken)
    {
        if (scheduledDepths is null || !StackSnrMeasurementPolicy.TryBegin(
                acceptedFrames,
                scheduledDepths,
                attemptedDepths,
                includeCurrentDepth) ||
            samples.Any(sample => sample.Frames == (uint)acceptedFrames))
        {
            return null;
        }
        try
        {
            ImageStackSnrSample? sample = await session.MeasureDepthAsync(cancellationToken)
                .ConfigureAwait(false);
            if (sample is not null && sample.Frames == (uint)acceptedFrames)
            {
                samples.Add(sample);
            }
            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return $"SNR analysis was unavailable: {exception.Message}";
        }
    }
}
