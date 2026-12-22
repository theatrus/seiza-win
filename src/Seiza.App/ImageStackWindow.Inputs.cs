using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Seiza.App.Models;
using Seiza.App.Services;

namespace Seiza.App;

public sealed partial class ImageStackWindow
{
    private DropDownButton _addLightFrames = null!;
    private StackInputKind _inputKind;
    private readonly Dictionary<string, SeestarLight> _seestar = new(StringComparer.OrdinalIgnoreCase);

    private readonly HashSet<string> _manualSelections = new(StringComparer.OrdinalIgnoreCase);

    private async Task ScreenSeestarAsync(StackInputRoutingResult routed, CancellationToken token)
    {
        if (routed.Kind != StackInputKind.Exposures || routed.Lights.Length == 0) return;
        var paths = SeestarScreen.ReviewPaths(routed.Lights, _seestar.Keys);
        var progress = new Progress<int>(index =>
        {
            if (!_closed && !token.IsCancellationRequested && (_routing || _running))
                LightCountText.Text = $"Checking Seestar obstructions · light {index} of {paths.Length}";
        });
        var screened = await SeestarScreen.InspectAsync(paths, progress, token);
        token.ThrowIfCancellationRequested();
        if (_closed || screened.Count == 0) return;
        foreach (var pair in screened) _seestar[pair.Key] = pair.Value;
        int rejected = _seestar.Values.Count(light => light.RejectFolder);
        int shadows = _seestar.Values.Count(light => light.Obstructed);
        int lost = _seestar.Values.Count(light => light.FieldLoss is not null);
        int trails = _seestar.Values.Count(light => light.SevereTrail);
        int clouds = _seestar.Values.Count(light => light.CloudTransmission is not null);
        int matched = _seestar.Values.Count(light => light.MatchesSky);
        int unknown = _seestar.Values.Count(light => light.Shadow is null);
        SeestarSummary.Text = $"{_seestar.Count} Seestar lights · {rejected} in reject folders · {shadows} possible obstructions · {lost} with star field lost · {trails} with severe trails · {clouds} with possible cloud or haze (counts may overlap)." +
            (matched > 0 ? $" {matched} matched the sky in neighboring frames." : "") +
            (unknown > 0 ? $" {unknown} could not be checked for obstructions." : "");
        IncludeReject.Visibility = rejected > 0 ? Visibility.Visible : Visibility.Collapsed;
        ExcludeLost.Visibility = lost > 0 ? Visibility.Visible : Visibility.Collapsed;
        ExcludeTrails.Visibility = trails > 0 ? Visibility.Visible : Visibility.Collapsed;
        ExcludeClouds.Visibility = clouds > 0 ? Visibility.Visible : Visibility.Collapsed;
        SeestarOptions.Visibility = Visibility.Visible;
    }

    private StackFrameChoice LightChoice(string path)
    {
        string label = ImageStackFrameLabel.DisplayName(path, _browserRoot);
        if (_seestar.TryGetValue(path, out var light))
        {
            if (light.Obstructed) label = light.ConnectedShadow
                ? $"[Possible obstruction · extended shadow] {label}"
                : light.GapShadow ? $"[Possible obstruction · branch] {label}"
                : light.MovingShadow ? $"[Possible obstruction · moving shadow] {label}"
                : light.MultiscaleShadow ? $"[Possible obstruction · broad shadow] {label}"
                : light.EdgeShadow ? $"[Possible obstruction · edge shadow] {label}"
                : light.CurveShadow ? $"[Possible obstruction · curved branch] {label}"
                : light.RegisteredShadow != null ? $"[Possible obstruction · registered shadow] {label}"
                : $"[Possible obstruction {light.Shadow:P1}] {label}";
            if (light.PersistentEdge) label = $"[Persistent edge mark] {label}";
            if (light.SevereTrail) label = $"[Severe trail] {label}";
            if (light.CloudTransmission is float ratio) label = $"[Possible cloud or haze · {ratio:P0} of usual star signal] {label}";
            if (light.FieldLoss is { } loss) label = $"[Star field lost · {loss.Candidates} candidates vs {loss.Typical} typical] {label}";
            if (light.RejectFolder) label = "[reject] " + label;
        }
        return new(path, label);
    }

    private bool InitiallySelected(string path) => !_seestar.TryGetValue(path, out var light) ||
        light.Select(IncludeReject.IsChecked == true, ExcludeShadows.IsChecked == true,
            ExcludeLost.IsChecked == true, ExcludeTrails.IsChecked == true, ExcludeClouds.IsChecked == true);

    private void SeestarSelection_Click(object sender, RoutedEventArgs e)
    {
        _initializing = true;
        try
        {
            foreach (var frame in _frames)
            {
                if (!_seestar.TryGetValue(frame.Path, out var light)) continue;
                bool affected = ReferenceEquals(sender, IncludeReject) ? light.RejectFolder :
                    ReferenceEquals(sender, ExcludeClouds) ? light.CloudTransmission is not null :
                    ReferenceEquals(sender, ExcludeTrails) ? light.SevereTrail :
                    ReferenceEquals(sender, ExcludeLost) ? light.FieldLoss is not null : light.Obstructed;
                if (!affected) continue;
                _manualSelections.Remove(frame.Path);
                if (!InitiallySelected(frame.Path)) FrameList.SelectedItems.Remove(frame);
                else if (!FrameList.SelectedItems.Contains(frame)) FrameList.SelectedItems.Add(frame);
            }
        }
        finally { _initializing = false; }
        RefreshGroupsAndValidation();
    }

    private void SetImportNotes(string message, bool expand = false)
    {
        RoutingNotes.Text = message;
        ImportNotesExpander.Visibility = string.IsNullOrWhiteSpace(message) ? Visibility.Collapsed : Visibility.Visible;
        if (expand) ImportNotesExpander.IsExpanded = true;
    }

    private async Task AddFramesAsync(string source)
    {
        if (_running || _routing || _closed) return;
        TextBlock status = RoutingNotes;
        string previousStatus = status.Text;
        _running = true;
        ConfigurationHost.IsEnabled = false;
        StartButton.IsEnabled = false;
        using var cancellation = new CancellationTokenSource();
        _stackCancellation = cancellation;
        try
        {
            StackFrameImportResult? imported = await StackFramePicker.PickAsync(source, WindowHandle, cancellation.Token);
            if (imported is null) return;
            cancellation.Token.ThrowIfCancellationRequested();
            SetImportNotes("Reading image roles…", expand: true);
            string[] paths = imported.Paths;
            string[] notes = imported.Notes;
            string[] existing = _frames.Select(frame => frame.Path).Concat(_providedCalibration).ToArray();
            string[] added = paths.Except(existing, StringComparer.OrdinalIgnoreCase).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            StackInputRoutingResult routed = await StackInputRouting.RouteAsync(added, _inputKind, cancellation.Token);
            await ScreenSeestarAsync(routed, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (_closed) return;
            _inputKind = routed.Kind;
            _sourcePaths = _sourcePaths.Concat(paths).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var messages = new List<string>(notes.Concat(routed.Notes));
            int duplicates = paths.Length - added.Length;
            if (duplicates > 0) messages.Add($"{duplicates} already-added frames ignored; existing selections kept.");
            {
                var selected = SelectedPaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var frame in _frames)
                {
                    if (!_seestar.ContainsKey(frame.Path) || _manualSelections.Contains(frame.Path)) continue;
                    if (InitiallySelected(frame.Path)) selected.Add(frame.Path);
                    else selected.Remove(frame.Path);
                }
                selected.UnionWith(routed.Lights.Where(InitiallySelected));
                _initializing = true;
                try
                {
                    _frames = _frames.Select(f => f.Path).Concat(routed.Lights).Select(LightChoice).ToArray();
                    FrameList.ItemsSource = _frames;
                    foreach (StackFrameChoice frame in _frames)
                        if (selected.Contains(frame.Path)) FrameList.SelectedItems.Add(frame);
                    _filterNames = _filterNames.Concat(routed.Filters).GroupBy(item => item.Key, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(group => group.Key, group => group.Last().Value, StringComparer.OrdinalIgnoreCase);
                    _providedCalibration.AddRange(routed.Calibration.Except(_providedCalibration, StringComparer.OrdinalIgnoreCase));
                    if (routed.Calibration.Length > 0) CalibrationSourcePicker.SelectedIndex = 1;
                    RenderProvidedCalibration();
                }
                finally { _initializing = false; }
                if (routed.Lights.Length > 0 && _skyAnalysis is not null)
                {
                    SkyGrouping_Toggled(this, new RoutedEventArgs());
                    messages.Add("Inputs changed. Re-run sky-panel analysis before stacking with sky grouping enabled.");
                }
                messages.Insert(0, $"Added {routed.Lights.Length} lights and {routed.Calibration.Length} calibration files. {_frames.Length} lights available.");
            }
            SetImportNotes(string.Join(Environment.NewLine, messages));
        }
        catch (OperationCanceledException) { if (!_closed) SetImportNotes(previousStatus + "\nAdding frames cancelled; existing inputs kept.", expand: true); }
        catch (Exception exception) { if (!_closed) SetImportNotes(exception.Message, expand: true); }
        finally
        {
            _running = false;
            if (ReferenceEquals(_stackCancellation, cancellation)) _stackCancellation = null;
            if (!_closed)
            {
                ConfigurationHost.IsEnabled = true;
                CancelButton.IsEnabled = true;
                RefreshGroupsAndValidation();
                if (_closeWhenIdle) { _allowClose = true; Close(); }
            }
        }
    }
}
