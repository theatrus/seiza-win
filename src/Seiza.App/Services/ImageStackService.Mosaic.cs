using System.Globalization;
using Seiza.App.Models;

namespace Seiza.App.Services;

/// <summary>How many planned lights the mosaic planner could not place.</summary>
internal readonly record struct MosaicShortfall(int Unplaced, int Total)
{
    /// <summary>
    /// More than a tenth left out means the anchor, not a few stray lights,
    /// is the likely cause. A stray pointing or cloud costs a light or two,
    /// which is only a large share when it is over a third of a tiny set.
    /// </summary>
    public bool Excessive => Total > 0 &&
        ((Unplaced >= 3 && (long)Unplaced * 10 > Total) || (long)Unplaced * 3 > Total);

    /// <summary>Compares the unplaced shares; the smaller is better.</summary>
    public int CompareTo(MosaicShortfall other) =>
        ((long)Unplaced * other.Total).CompareTo((long)other.Unplaced * Total);

    /// <summary>
    /// Places at least a tenth more of the lights. Two equivalent anchors can
    /// differ by a marginal light, which is no reason to replace the default.
    /// </summary>
    public bool ClearlyBetterThan(MosaicShortfall other) =>
        ((long)other.Unplaced * Total - (long)Unplaced * other.Total) * 10 >= (long)Total * other.Total;

    /// <summary>
    /// Reads the planner's count of lights that joined no panel. The core
    /// reports it only as a sentence; a planner that places every light
    /// writes none.
    /// </summary>
    public static MosaicShortfall Read(IReadOnlyList<string> notes, int plannedLights)
    {
        const string marker = " lights did not join the canvas";
        foreach (string note in notes)
        {
            int end = note.IndexOf(marker, StringComparison.Ordinal);
            if (end <= 0) continue;
            string[] words = note[..end].Split(' ');
            if (words.Length == 3 && words[1] == "of" &&
                int.TryParse(words[0], NumberStyles.None, CultureInfo.InvariantCulture, out int unplaced) &&
                int.TryParse(words[2], NumberStyles.None, CultureInfo.InvariantCulture, out int total) &&
                total > 0 && unplaced <= total)
            {
                return new(unplaced, total);
            }
        }
        return new(0, plannedLights);
    }
}

/// <summary>
/// A planned, still empty expanded stack with the request and options that
/// planned it. <c>Request.Inputs</c> starts with the light that anchors it.
/// </summary>
internal sealed record MosaicOpening(
    ImageStackSession Session,
    ImageStackRequest Request,
    ImageStackOptions Options)
{
    /// <summary>The default or scored anchor was replaced by another light.</summary>
    public bool AnchorReplaced { get; init; }
    /// <summary>What the person should know about the anchor, or null.</summary>
    public string? AnchorNote { get; init; }
}

internal static partial class ImageStackService
{
    // Planning reads every light. On a large mosaic a poor anchor is cheaper
    // to find on a sample. Below three times the sample, planning in full is
    // cheap enough that a good default should not be planned twice.
    internal const int MosaicProbeLights = 32;
    internal const int MosaicProbeThreshold = 3 * MosaicProbeLights;
    private const int MinimumProbeLightsPerFilter = 4;
    private const int MaximumAnchorCandidates = 4;

    /// <summary>Evenly spaced lights, always including the first and the last.</summary>
    internal static string[] SampleLights(IReadOnlyList<string> ordered, int count)
    {
        if (count < 2 || ordered.Count <= count) return ordered.ToArray();
        return Enumerable.Range(0, count)
            .Select(index => ordered[(int)((long)index * (ordered.Count - 1) / (count - 1))])
            .ToArray();
    }

    /// <summary>
    /// The default anchor, then lights from the middle and quarters of the
    /// capture-time order. A rig is usually rebuilt between seasons, not
    /// within one, so the bulk of a long project shares one camera angle
    /// even when its newest night does not.
    /// </summary>
    internal static string[] AnchorCandidates(IReadOnlyList<string> ordered)
    {
        int count = ordered.Count;
        return new[] { 0, count / 2, count / 4, count * 3 / 4 }
            .Where(index => index < count)
            .Select(index => ordered[index])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaximumAnchorCandidates)
            .ToArray();
    }

    private static async Task<ImageStackRequest> OrderExpandedAsync(
        ImageStackRequest request,
        Action<ImageStackProgress>? progress,
        CancellationToken cancellationToken)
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
        if (request.MosaicReferencePath is string anchor)
            request = request with { Inputs = request.InputsStartingWith(Path.GetFullPath(anchor)) };
        return request;
    }

    /// <summary>The plan that was kept, and what the default did when it was passed over.</summary>
    internal sealed record AnchorChoice<T>(T Session, int Winner)
    {
        public MosaicShortfall Original { get; init; }
        public SeizaCoreException? OriginalFailure { get; init; }
        /// <summary>The default was passed over on a sample, not on all lights.</summary>
        public bool OnSample { get; init; }
        /// <summary>Another anchor needed more canvas than the limit allows.</summary>
        public SeizaCoreException? LimitFailure { get; init; }
    }

    /// <summary>One plan's outcome. A plan that failed has no session.</summary>
    private readonly record struct AnchorTrial<T>(T? Session, MosaicShortfall Shortfall, SeizaCoreException? Failure)
        where T : class
    {
        /// <summary>Good enough to replace the default, which had its own outcome.</summary>
        public bool Replaces(AnchorTrial<T> original) => Session is not null &&
            (original.Session is null || Shortfall.ClearlyBetterThan(original.Shortfall));
    }

    /// <summary>
    /// Only these failures say that the anchor is at fault: nothing joins it,
    /// or it has too few stars or no measurable noise. The same light in any
    /// other place is merely left out.
    /// </summary>
    internal static bool IsAnchorFailure(SeizaCoreException exception) => AnchorFailures.Any(text =>
        exception.Message.Contains(text, StringComparison.Ordinal));

    private static readonly string[] AnchorFailures =
    [
        "could not join the overlapping mosaic",
        "anchor could not join the shared canvas",
        "reference frame has only",
        "reference stars do not form a usable nondegenerate triangle",
        "frame weighting needs a reference frame whose noise can be measured",
    ];

    /// <summary>
    /// The canvas grows with the panels an anchor connects, so one anchor can
    /// exceed the limit where another, which connects less, does not.
    /// </summary>
    internal static bool IsCanvasLimitFailure(SeizaCoreException exception) =>
        exception.Message.Contains("exceeds the limit of", StringComparison.Ordinal) ||
        exception.Message.Contains("exceed the expanded-canvas limit of", StringComparison.Ordinal);

    /// <summary>Failures that only combining the filters can cause.</summary>
    internal static bool PreventsSharing(SeizaCoreException exception) =>
        IsAnchorFailure(exception) || IsCanvasLimitFailure(exception) ||
        exception.Message.Contains("has a different channel count", StringComparison.Ordinal);

    /// <summary>
    /// Plans with each candidate anchor until one places the lights, and
    /// returns that candidate's full plan. The native planner is the only
    /// judge: an anchor whose camera angle or pointing cannot be matched
    /// across the narrow overlap with the next panel leaves that panel, and
    /// every panel reachable only through it, off the canvas.
    /// </summary>
    /// <remarks>
    /// A sample can clear an anchor but not condemn them all: it may simply
    /// miss the lights that bridge two panels. When no candidate places the
    /// sample, the default is planned in full, and if it falls short there,
    /// so is the best of the others.
    /// </remarks>
    /// <param name="count">How many candidates there are, default first.</param>
    /// <param name="sampled">Try candidates on a sample before planning in full.</param>
    /// <param name="open">Plans with a candidate, on the sample or in full.</param>
    /// <param name="judge">How many of that plan's lights it left out.</param>
    /// <param name="plannedLights">How many lights that plan covers.</param>
    /// <param name="limitIsFatal">
    /// Throw when another anchor exceeds the canvas limit, instead of keeping
    /// a default that connects less.
    /// </param>
    internal static async Task<AnchorChoice<T>> ChooseAnchorAsync<T>(
        int count,
        bool sampled,
        Func<int, bool, Task<T>> open,
        Func<T, int, MosaicShortfall> judge,
        Func<int, bool, int> plannedLights,
        bool limitIsFatal,
        Action<string>? report,
        CancellationToken cancellationToken) where T : class, IAsyncDisposable
    {
        SeizaCoreException? limit = null;
        void ReportFull(int candidate) => report?.Invoke(candidate == 0
            ? "Planning expanded mosaic canvas…"
            : $"Planning with mosaic anchor {candidate + 1} of {count}…");
        async Task<T> OpenInFull(int candidate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReportFull(candidate);
            return await open(candidate, false).ConfigureAwait(false);
        }
        async Task<AnchorTrial<T>> Try(int candidate, bool sample)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (sample) report?.Invoke($"Checking mosaic anchor {candidate + 1} of {count} on a sample of lights…");
            else ReportFull(candidate);
            int lights = plannedLights(candidate, sample);
            try
            {
                T session = await open(candidate, sample).ConfigureAwait(false);
                return new(session, judge(session, lights), null);
            }
            catch (SeizaCoreException exception) when (IsAnchorFailure(exception) ||
                (candidate != 0 && !limitIsFatal && IsCanvasLimitFailure(exception)))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (IsCanvasLimitFailure(exception)) limit ??= exception;
                return new(null, new(Math.Max(1, lights - 1), lights), exception);
            }
        }
        static ValueTask Release(AnchorTrial<T> trial) => trial.Session?.DisposeAsync() ?? ValueTask.CompletedTask;
        AnchorChoice<T> Replacement(T session, int winner, AnchorTrial<T> original, bool onSample) => new(session, winner)
        {
            Original = original.Shortfall,
            OriginalFailure = original.Failure,
            OnSample = onSample,
        };
        // The limit is what the person can act on.
        AnchorChoice<T> Default(T session) => new(session, 0) { LimitFailure = limit };

        if (count == 1) return Default(await OpenInFull(0).ConfigureAwait(false));

        var trials = new AnchorTrial<T>[count];
        for (int candidate = 0; candidate < count; candidate++)
        {
            AnchorTrial<T> trial = trials[candidate] = await Try(candidate, sampled).ConfigureAwait(false);
            bool good = trial.Session is not null && !trial.Shortfall.Excessive &&
                (candidate == 0 || trial.Replaces(trials[0]));
            if (good && !sampled)
                return candidate == 0 ? Default(trial.Session!) : Replacement(trial.Session!, candidate, trials[0], false);
            // One canvas at a time: only the count outlives a rejected plan.
            await Release(trial).ConfigureAwait(false);
            if (!good) continue;
            if (candidate == 0) return Default(await OpenInFull(0).ConfigureAwait(false));
            AnchorTrial<T> full = await Try(candidate, false).ConfigureAwait(false);
            if (full.Session is not null) return Replacement(full.Session, candidate, trials[0], true);
            trials[candidate] = full;
            break;
        }

        // No candidate placed nearly everything. Another anchor has to be
        // clearly better than the default to replace it.
        int best = Enumerable.Range(1, count - 1)
            .OrderBy(candidate => trials[candidate] switch
            {
                { Session: not null } => 0,
                { Failure: null } => 1, // Not tried yet.
                { Failure: SeizaCoreException failed } => IsCanvasLimitFailure(failed) ? 3 : 2,
            })
            .ThenBy(candidate => trials[candidate].Shortfall, Comparer<MosaicShortfall>.Create((a, b) => a.CompareTo(b)))
            .First();
        if (!sampled)
        {
            if (trials[best].Replaces(trials[0]))
                return Replacement(await OpenInFull(best).ConfigureAwait(false), best, trials[0], false);
            if (trials[0].Failure is SeizaCoreException failed) throw limit ?? failed;
            return Default(await OpenInFull(0).ConfigureAwait(false));
        }

        AnchorTrial<T> original = await Try(0, false).ConfigureAwait(false);
        if (original.Session is not null && !original.Shortfall.Excessive) return Default(original.Session);
        await Release(original).ConfigureAwait(false);
        if (trials[best].Failure is not SeizaCoreException lost || !IsCanvasLimitFailure(lost))
        {
            AnchorTrial<T> other = await Try(best, false).ConfigureAwait(false);
            if (other.Replaces(original)) return Replacement(other.Session!, best, original, false);
            await Release(other).ConfigureAwait(false);
        }
        if (original.Failure is SeizaCoreException failure) throw limit ?? failure;
        return Default(await OpenInFull(0).ConfigureAwait(false));
    }

    /// <summary>What to say about a replaced geometry anchor, or one that a larger canvas might replace.</summary>
    internal static string? AnchorNote<T>(AnchorChoice<T> choice, IReadOnlyList<string> names)
    {
        if (choice.Winner == 0)
        {
            return choice.LimitFailure is SeizaCoreException limit
                ? $"Another anchor than {names[0]} needs a larger canvas ({limit.Message.TrimEnd('.')}). " +
                  "Raise the canvas limit under Registration and memory limits to try it."
                : null;
        }
        return (choice.OnSample ? $"On a sample of {choice.Original.Total:N0} lights, anchoring" : "Anchoring") +
            $" the mosaic on {names[0]} " +
            (choice.OriginalFailure is SeizaCoreException failure
                ? $"connected no other light ({failure.Message.TrimEnd('.')})"
                : $"left {choice.Original.Unplaced:N0} of {choice.Original.Total:N0} lights off the canvas") +
            $", so the canvas is anchored on {names[choice.Winner]} instead.";
    }

    private static string? JoinNotes(params string?[] notes) =>
        string.Join(" ", notes.OfType<string>()) is { Length: > 0 } joined ? joined : null;

    private static string[] StartingWith(string first, IEnumerable<string> paths) =>
        [first, .. paths.Where(path => !LiveStackPath.Equals(path, first))];

    /// <summary>Plans one stack's own canvas, replacing an anchor that cannot connect it.</summary>
    private static async Task<MosaicOpening> OpenExpandedAsync(
        ImageStackRequest request,
        ImageStackOptions options,
        LibraryPreparedPlan? plan,
        Action<ImageStackProgress>? progress,
        CancellationToken cancellationToken)
    {
        // A picked reference stays. Preintegrated panels are already ordered
        // around a central one and are too few to sample.
        string[] candidates = request.MosaicReferencePinned || request.PrestackedPanels
            ? [request.Inputs[0]]
            : AnchorCandidates(request.Inputs);
        bool sampled = request.Inputs.Count > MosaicProbeThreshold;
        // Every candidate is judged on the same lights.
        string[] probe = SampleLights(request.Inputs, MosaicProbeLights);
        string[] Lights(int candidate, bool sample) => sample
            ? StartingWith(candidates[candidate], probe)
            : request.InputsStartingWith(candidates[candidate]);
        AnchorChoice<ImageStackSession> choice = await ChooseAnchorAsync(
            candidates.Length,
            sampled,
            (candidate, sample) => ImageStackSession.OpenExpandedAsync(
                Lights(candidate, sample), options, request.Calibration, plan, cancellationToken),
            static (session, lights) => MosaicShortfall.Read(session.PlanningNotes, lights),
            (candidate, sample) => Lights(candidate, sample).Length,
            limitIsFatal: false,
            message => progress?.Invoke(new ImageStackProgress(
                ImageStackProgressPhase.Preparing, message, 0, request.Inputs.Count, 0, 0)),
            cancellationToken).ConfigureAwait(false);
        return new MosaicOpening(
            choice.Session,
            request with { Inputs = request.InputsStartingWith(candidates[choice.Winner]) },
            options)
        {
            AnchorReplaced = choice.Winner != 0,
            AnchorNote = AnchorNote(choice, candidates.Select(path => Path.GetFileName(path)).ToArray()),
        };
    }

    /// <summary>
    /// Says so when a large share of a mosaic's lights was left out, with the
    /// most common reason. Small losses stay in the counts.
    /// </summary>
    internal static string? MosaicRejectionWarning(
        IReadOnlyList<ImageStackDisposition> dispositions, int rejectedFrames, int totalFrames, bool pinnedReference)
    {
        if (!new MosaicShortfall(rejectedFrames, totalFrames).Excessive) return null;
        var reason = dispositions
            .Where(item => !item.Accepted && !string.IsNullOrWhiteSpace(item.Reason))
            .GroupBy(item => item.Reason!.Trim(), StringComparer.Ordinal)
            .OrderByDescending(group => group.Count())
            .FirstOrDefault();
        return $"{rejectedFrames:N0} of {totalFrames:N0} lights were not stacked." +
            (reason is null ? string.Empty
                : $" Most common reason ({reason.Count():N0} {(reason.Count() == 1 ? "light" : "lights")}): {reason.Key.TrimEnd('.')}.") +
            (pinnedReference
                ? " The chosen mosaic reference may not connect to the other panels. Try the default reference, or a light from the middle of the mosaic."
                : string.Empty);
    }

    /// <summary>
    /// The expanded stacks of one batch that share a canvas. The union of all
    /// their lights is planned once; each filter is then started on that grid
    /// from the stack before it, which is still open when it hands over.
    /// </summary>
    private sealed class SharedMosaicCanvas : IAsyncDisposable
    {
        private readonly int[] _batchIndices;
        private readonly ImageStackJob[] _jobs;
        private readonly ImageStackRequest[] _requests;
        private readonly ImageStackOptions?[] _options;
        private readonly Queue<int> _remaining = new();
        private readonly Dictionary<int, string> _separate = [];
        private readonly HashSet<int> _placed = [];
        private string _geometryAnchor = string.Empty;
        private int _ready = -1;
        private MosaicOpening? _opening;
        private Exception? _failure;

        private SharedMosaicCanvas(int[] batchIndices, IReadOnlyList<ImageStackJob> jobs)
        {
            _batchIndices = batchIndices;
            _jobs = batchIndices.Select(index => jobs[index]).ToArray();
            _requests = _jobs.Select(job => job.Request).ToArray();
            _options = new ImageStackOptions?[_jobs.Length];
        }

        public bool Planned { get; private set; }
        /// <summary>A stack is planned, or failed to plan, and waits to run.</summary>
        public bool HasNext => _ready >= 0;
        /// <summary>The batch index of the stack that runs next.</summary>
        public int NextJob => _batchIndices[_ready];
        /// <summary>Why a stack of this group is planned on its own canvas after all.</summary>
        public string? SeparateReason(int batchIndex) =>
            _separate.GetValueOrDefault(Array.IndexOf(_batchIndices, batchIndex));
        /// <summary>
        /// Which outputs really share the canvas. Known only after the batch:
        /// a filter can turn out not to fit after others are written.
        /// </summary>
        public string? SharedNote(int batchIndex)
        {
            if (!_placed.Contains(Array.IndexOf(_batchIndices, batchIndex))) return null;
            return _placed.Count > 1
                ? $"One canvas shared by {string.Join(", ", _placed.Order().Select(job => _jobs[job].Group.Title))}, " +
                  $"with its geometry anchored on {_geometryAnchor}."
                : $"The canvas geometry is anchored on {_geometryAnchor}.";
        }
        public int LightCount => _requests.Sum(request => request.Inputs.Count);

        /// <summary>Maps each batch index to its shared canvas, when it has one.</summary>
        public static Dictionary<int, SharedMosaicCanvas> Group(IReadOnlyList<ImageStackJob> jobs)
        {
            var canvases = new Dictionary<int, SharedMosaicCanvas>();
            foreach (var group in Enumerable.Range(0, jobs.Count)
                .Where(index => jobs[index].Request.SharedCanvasKey is not null &&
                    jobs[index].Request.Options.CanvasMode == StackCanvasMode.Expanded)
                .GroupBy(index => jobs[index].Request.SharedCanvasKey!, StringComparer.Ordinal))
            {
                int[] indices = group.ToArray();
                // One output has nothing to share a canvas with.
                if (indices.Length < 2) continue;
                var canvas = new SharedMosaicCanvas(indices, jobs);
                foreach (int index in indices) canvases.Add(index, canvas);
            }
            return canvases;
        }

        /// <summary>Plans the union and readies the stack whose light anchors it.</summary>
        public async Task PlanAsync(Action<ImageStackProgress>? progress, CancellationToken cancellationToken)
        {
            Planned = true;
            for (int job = 0; job < _jobs.Length; job++)
            {
                _requests[job] = await OrderExpandedAsync(_requests[job],
                    update => progress?.Invoke(update with { Message = $"{_jobs[job].Group.Title}: {update.Message}" }),
                    cancellationToken).ConfigureAwait(false);
            }
            void Report(string message) => progress?.Invoke(new ImageStackProgress(
                ImageStackProgressPhase.Preparing, message, 0, LightCount, 0, 0));

            // Each filter's own first light can anchor the geometry without
            // changing any filter's brightness reference. Only then is one
            // filter's reference replaced. References the person picked are
            // the only candidates when there are any.
            bool pinned = _requests.Any(request => request.MosaicReferencePinned);
            var candidates = Enumerable.Range(0, _jobs.Length)
                .Where(job => !pinned || _requests[job].MosaicReferencePinned)
                .Take(MaximumAnchorCandidates - 1)
                .Select(job => (Job: job, Path: _requests[job].Inputs[0]))
                .ToList();
            int replaceable = pinned ? -1 : Array.FindIndex(_requests, request =>
                !request.PrestackedPanels && request.Inputs.Count >= 3);
            if (replaceable >= 0)
            {
                string middle = _requests[replaceable].Inputs[_requests[replaceable].Inputs.Count / 2];
                if (!candidates.Any(candidate => LiveStackPath.Equals(candidate.Path, middle)))
                    candidates.Add((replaceable, middle));
            }

            // Each preintegrated panel may be the only image of its position,
            // so a sample of them would fall apart.
            bool sampled = LightCount > MosaicProbeThreshold && !_requests.Any(request => request.PrestackedPanels);
            AnchorChoice<ImageStackSession> choice;
            try
            {
                choice = await ChooseAnchorAsync(
                    candidates.Count,
                    sampled,
                    async (candidate, sample) =>
                    {
                        (int job, string path) = candidates[candidate];
                        if (_options[job] is null)
                        {
                            if (_requests[job].Options.LearnDefects)
                                Report($"{_jobs[job].Group.Title}: Learning sensor defects from dithered lights…");
                            _options[job] = await StackDefectService.PrepareAsync(_requests[job].Inputs,
                                _requests[job].Options, _requests[job].Calibration, cancellationToken).ConfigureAwait(false);
                            Report(sample ? "Checking the mosaic anchor on a sample of lights…" : "Planning one mosaic canvas for every filter…");
                        }
                        return await ImageStackSession.OpenJointCanvasAsync(
                            Channels(job, path, sample), 0, _options[job]!, cancellationToken).ConfigureAwait(false);
                    },
                    static (session, lights) => MosaicShortfall.Read(session.PlanningNotes, lights),
                    (candidate, sample) => Channels(candidates[candidate].Job, candidates[candidate].Path, sample)
                        .Sum(channel => channel.Paths.Count),
                    // Separate canvases may each fit where the union does not.
                    limitIsFatal: true,
                    Report,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (SeizaCoreException exception) when (PreventsSharing(exception))
            {
                // Separate canvases need less memory and no overlap between
                // filters, and are what every filter got before they shared.
                cancellationToken.ThrowIfCancellationRequested();
                for (int job = 0; job < _jobs.Length; job++)
                {
                    _separate[job] = "The filters could not share one canvas " +
                        $"({exception.Message.TrimEnd('.')}), so this output has its own pixel grid.";
                }
                return;
            }

            (int anchorJob, string anchorPath) = candidates[choice.Winner];
            bool replaced = !LiveStackPath.Equals(anchorPath, _requests[anchorJob].Inputs[0]);
            _requests[anchorJob] = _requests[anchorJob] with { Inputs = _requests[anchorJob].InputsStartingWith(anchorPath) };
            _geometryAnchor = Path.GetFileName(anchorPath);
            string? geometryNote = AnchorNote(choice,
                candidates.Select(candidate => Path.GetFileName(candidate.Path)).ToArray());
            foreach (int job in Enumerable.Range(0, _jobs.Length).Where(job => job != anchorJob))
                _remaining.Enqueue(job);

            // The union places lights by their stars alone. This filter's own
            // lights must also overlap one another to be matched in brightness.
            if (!new MosaicShortfall(choice.Session.UnplacedOnSharedCanvas, _requests[anchorJob].Inputs.Count).Excessive)
            {
                _opening = new MosaicOpening(choice.Session, _requests[anchorJob], _options[anchorJob]!)
                {
                    AnchorReplaced = replaced,
                    AnchorNote = geometryNote,
                };
                _ready = anchorJob;
                return;
            }
            await using (choice.Session)
            {
                if (!await TryPlaceAsync(anchorJob, choice.Session, Report, cancellationToken).ConfigureAwait(false))
                    await HandOffAsync(choice.Session, Report, cancellationToken).ConfigureAwait(false);
            }
            if (_opening is not null)
            {
                _opening = _opening with
                {
                    AnchorReplaced = _opening.AnchorReplaced || (replaced && _ready == anchorJob),
                    AnchorNote = JoinNotes(geometryNote, _opening.AnchorNote),
                };
            }
        }

        /// <summary>Hands the ready stack to its caller, who must dispose it.</summary>
        public MosaicOpening Take()
        {
            if (_ready < 0) throw new InvalidOperationException("No stack is ready on the shared mosaic canvas.");
            int job = _ready;
            _ready = -1;
            if (_failure is Exception failure)
            {
                _failure = null;
                throw failure;
            }
            MosaicOpening opening = _opening!;
            _opening = null;
            _placed.Add(job);
            return opening;
        }

        /// <summary>
        /// Starts the next filter on <paramref name="source"/>'s grid before
        /// that stack is finished and released. A filter that does not reach
        /// this canvas is left to its own and the one after it is tried. Any
        /// other failure surfaces when the filter's turn comes, after the
        /// current output is written.
        /// </summary>
        public async Task HandOffAsync(ImageStackSession source, Action<string>? report, CancellationToken cancellationToken)
        {
            while (_remaining.TryDequeue(out int job))
            {
                if (await TryPlaceAsync(job, source, report, cancellationToken).ConfigureAwait(false)) return;
            }
        }

        /// <summary>
        /// False when the canvas cannot take at least half of the filter's
        /// lights, which its own canvas may.
        /// </summary>
        private async Task<bool> TryPlaceAsync(
            int job, ImageStackSession source, Action<string>? report, CancellationToken cancellationToken)
        {
            string title = _jobs[job].Group.Title;
            try
            {
                ImageStackRequest request = _requests[job];
                if (_options[job] is null)
                {
                    if (request.Options.LearnDefects) report?.Invoke($"Learning sensor defects for {title}…");
                    _options[job] = await StackDefectService.PrepareAsync(request.Inputs,
                        request.Options, request.Calibration, cancellationToken).ConfigureAwait(false);
                }
                report?.Invoke($"Placing {title} on the shared canvas…");
                // The first light anchors this filter's brightness. The open
                // fails when it does not register, and leaves out every light
                // that no overlap connects to it.
                string[] candidates = request.MosaicReferencePinned || request.PrestackedPanels
                    ? [request.Inputs[0]]
                    : AnchorCandidates(request.Inputs);
                int lights = request.Inputs.Count;
                string? misfit = null;
                try
                {
                    AnchorChoice<ImageStackSession> choice = await ChooseAnchorAsync(
                        candidates.Length,
                        sampled: false,
                        (candidate, _) => source.OpenOnCanvasAsync(request.InputsStartingWith(candidates[candidate]),
                            _options[job]!, request.Calibration, cancellationToken),
                        static (session, total) => new MosaicShortfall(session.UnplacedOnSharedCanvas, total),
                        (_, _) => lights,
                        limitIsFatal: true,
                        report: null,
                        cancellationToken).ConfigureAwait(false);
                    int placed = lights - choice.Session.UnplacedOnSharedCanvas;
                    if (placed >= 2 && placed * 2 >= lights)
                    {
                        string anchor = candidates[choice.Winner];
                        _requests[job] = request with { Inputs = request.InputsStartingWith(anchor) };
                        _opening = new MosaicOpening(choice.Session, _requests[job], _options[job]!)
                        {
                            AnchorReplaced = choice.Winner != 0,
                            AnchorNote = choice.Winner == 0 ? null
                                : $"{Path.GetFileName(candidates[0])} " +
                                  (choice.OriginalFailure is SeizaCoreException failure
                                      ? $"could not be placed on the shared canvas ({failure.Message.TrimEnd('.')})"
                                      : $"left {choice.Original.Unplaced:N0} of this filter's {lights:N0} lights off the shared canvas") +
                                  $", so {Path.GetFileName(anchor)} anchors this filter's brightness instead.",
                        };
                        _ready = job;
                        return true;
                    }
                    await choice.Session.DisposeAsync().ConfigureAwait(false);
                    misfit = $"only {placed:N0} of its {lights:N0} lights fit there";
                }
                catch (SeizaCoreException exception) when (IsAnchorFailure(exception))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    misfit = exception.Message.TrimEnd('.');
                }
                _separate[job] = $"{title} could not be placed on the canvas of the other filters " +
                    $"({misfit}), so this output has its own pixel grid.";
                return false;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                cancellationToken.ThrowIfCancellationRequested();
                _failure = exception;
                _ready = job;
                return true;
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (_opening is MosaicOpening opening)
            {
                _opening = null;
                await opening.Session.DisposeAsync().ConfigureAwait(false);
            }
        }

        // The anchoring filter leads, so its first light anchors the union.
        private MosaicCanvasChannel[] Channels(int anchorJob, string anchorPath, bool sample)
        {
            int total = LightCount;
            return new[] { anchorJob }
                .Concat(Enumerable.Range(0, _jobs.Length).Where(job => job != anchorJob))
                .Select(job =>
                {
                    IReadOnlyList<string> paths = _requests[job].Inputs;
                    // Sample before the anchor moves to the front, so every
                    // candidate is judged on the same lights.
                    if (sample)
                    {
                        paths = SampleLights(paths, Math.Max(MinimumProbeLightsPerFilter,
                            (int)((long)MosaicProbeLights * paths.Count / total)));
                    }
                    if (job == anchorJob) paths = StartingWith(anchorPath, paths);
                    return new MosaicCanvasChannel(paths, _requests[job].Calibration);
                })
                .ToArray();
        }
    }
}
