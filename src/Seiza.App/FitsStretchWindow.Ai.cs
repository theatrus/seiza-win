using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Seiza.App.Models;
using Seiza.App.Services;

namespace Seiza.App;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "Window.Closed cancels model operations; each operation disposes its cancellation source in finally.")]
public sealed partial class FitsStretchWindow
{
    private AiProcessing? _noise;
    private AiProcessing _retainedNoise = new();
    private AiFileToolSettings? _sharpen;
    private AiFileToolSettings _retainedSharpen = new(AiFileTool.Sharpen);
    private AiFileToolSettings? _starRemoval;
    // Recipes that omit Galaxies use the model's own default, which keeps them.
    private AiFileToolSettings _retainedStarRemoval = new(AiFileTool.Starless, Galaxies: 0);
    private AiFileLayer _aiLayer;
    private TextBlock? _galaxiesHint;
    private ProcessingRegion? _aiRegion;
    private bool _useAiPreviewRegion = true;
    private bool _isValid = true;
    private bool _modelBusy;
    private CancellationTokenSource? _modelCancellation;
    private CancellationTokenSource? _exportCancellation;
    private IReadOnlyList<string> _savedOutputs = [];
    private ComboBox _aiModel = new() { Header = "Model", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _aiModelStatus = new() { TextWrapping = TextWrapping.Wrap };

    internal AiProcessingStack? ResultAi =>
        new AiProcessingStack(_noise, _sharpen, _starRemoval, _aiLayer) is { IsEmpty: false } stack ? stack : null;
    internal Action? PickPreviewRegionRequested { get; set; }
    internal bool ShowPreviewOutline => AiOutlineToggle.IsChecked == true;
    internal Action? PreviewOutlineChanged { get; set; }
    /// <summary>Asks for a destination and saves the outputs. Returns null when the user picks none.</summary>
    internal Func<AiProcessingStack, IReadOnlyCollection<AiFileLayer>, IProgress<RestorationProgress>, CancellationToken,
        Task<IReadOnlyList<string>?>>? SaveLinearAiRequested { get; set; }

    private void InitializeAi(AiProcessingStack? ai, ProcessingRegion region)
    {
        _noise = ai?.Noise;
        _retainedNoise = _noise ?? _retainedNoise;
        _sharpen = ai?.Sharpen;
        _retainedSharpen = _sharpen ?? _retainedSharpen;
        _starRemoval = ai?.StarRemoval;
        _retainedStarRemoval = _starRemoval ?? _retainedStarRemoval;
        _aiLayer = ai?.Layer ?? AiFileLayer.Starless;
        _aiRegion = region;
        _isUpdating = true;
        SharpenToggle.IsOn = _sharpen is not null;
        StarRemovalToggle.IsOn = _starRemoval is not null;
        AiToggle.IsOn = _noise is not null;
        AiOutputPicker.ItemsSource = _retainedStarRemoval.Layers.Select(AiFileToolSettings.Title).ToArray();
        AiPreviewPicker.ItemsSource = new[] { "Selected rectangle", "Full image" };
        AiPreviewPicker.SelectedIndex = 0;
        _isUpdating = false;
        BuildSharpenControls();
        BuildStarRemovalControls();
        BuildNoiseControls();
        RefreshAiState();
    }

    private void AiToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isUpdating) return;
        _noise = AiToggle.IsOn ? _retainedNoise : null;
        AiStageToggled(AiSettings, _noise is not null);
    }

    private void FileStageToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isUpdating) return;
        if (ReferenceEquals(sender, SharpenToggle))
        {
            _sharpen = SharpenToggle.IsOn ? _retainedSharpen : null;
            AiStageToggled(SharpenSettings, _sharpen is not null);
        }
        else
        {
            _starRemoval = StarRemovalToggle.IsOn ? _retainedStarRemoval : null;
            if (_starRemoval is null) _aiLayer = AiFileLayer.Starless;
            AiStageToggled(StarRemovalSettings, _starRemoval is not null);
        }
    }

    private void AiStageToggled(Expander settings, bool on)
    {
        settings.IsExpanded = on;
        AiChanged();
    }

    private void AiChanged()
    {
        RefreshAiState();
        DraftChanged();
    }

    private void RefreshAiState()
    {
        static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
        SharpenSettings.Visibility = Show(_sharpen is not null);
        StarRemovalSettings.Visibility = Show(_starRemoval is not null);
        AiSettings.Visibility = Show(_noise is not null);
        AiSharedPanel.Visibility = Show(ResultAi is not null);
        AiOutputPicker.Visibility = Show(_starRemoval is not null);
        bool wasUpdating = _isUpdating;
        _isUpdating = true;
        AiOutputPicker.SelectedIndex = Array.IndexOf(_retainedStarRemoval.Layers, _aiLayer);
        _isUpdating = wasUpdating;

        AiRegionControls.Visibility = Show(_useAiPreviewRegion);
        AiRegionText.Text = _useAiPreviewRegion && _aiRegion is { } region
            ? $"Preview: {region.Width:N0} × {region.Height:N0} pixels at ({region.X:N0}, {region.Y:N0}). Saving applies AI to the full image."
            : "Preview covers the full image. Processing a large image may take longer.";
        var hints = new List<string>();
        if (_useAiPreviewRegion && _starRemoval is { } split)
        {
            if (_sharpen is not null) hints.Add("Sharpen runs on the full image before star removal.");
            if (!AiProcessingStack.IndependentOfGalaxies(_aiLayer) && (split.Galaxies ?? 1) < 1)
                hints.Add("Separating galaxies requires measuring the sky across the full image.");
        }
        AiStageHint.Text = string.Join(Environment.NewLine, hints);
        AiStageHint.Visibility = Show(hints.Count > 0);
        if (_galaxiesHint is not null)
            _galaxiesHint.Visibility = Show(_aiLayer == AiFileLayer.Galaxies && (_starRemoval?.Galaxies ?? 1) == 1);
        RefreshExport();
    }

    private void ChangeNoise(Func<AiProcessing, AiProcessing> change)
    {
        _retainedNoise = change(_retainedNoise);
        if (_noise is not null) _noise = _retainedNoise;
        AiChanged();
    }

    private void ChangeSharpen(Func<AiFileToolSettings, AiFileToolSettings> change)
    {
        _retainedSharpen = change(_retainedSharpen);
        if (_sharpen is not null) _sharpen = _retainedSharpen;
        AiChanged();
    }

    private void ChangeStarRemoval(Func<AiFileToolSettings, AiFileToolSettings> change)
    {
        _retainedStarRemoval = change(_retainedStarRemoval);
        if (_starRemoval is not null) _starRemoval = _retainedStarRemoval;
        AiChanged();
    }

    private static Slider AddShare(StackPanel panel, string label, double value, double minimum, Action<double> changed)
    {
        var slider = new Slider { Header = $"{label} ({value:P0})", Minimum = minimum, Maximum = 1, StepFrequency = 0.01, Value = value };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(slider, label);
        slider.ValueChanged += (_, args) => { slider.Header = $"{label} ({args.NewValue:P0})"; changed(Math.Round(args.NewValue, 2)); };
        panel.Children.Add(slider);
        return slider;
    }

    private static void AddModelAndDevice(StackPanel panel, AiFileToolSettings settings, Action<string?> changed)
    {
        var device = new ComboBox { Header = "Device", ItemsSource = new[] { "Automatic", "CPU" },
            SelectedIndex = settings.Backend == "cpu" ? 1 : 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        device.SelectionChanged += (_, _) => changed(device.SelectedIndex == 1 ? "cpu" : null);
        var content = new StackPanel { Spacing = 10 };
        content.Children.Add(new TextBlock { Text = $"Model: {settings.ModelName}", IsTextSelectionEnabled = true });
        content.Children.Add(device);
        panel.Children.Add(new Expander { Header = "Model and device", Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch });
    }

    private void BuildSharpenControls()
    {
        bool automatic = _retainedSharpen is { Stars: null, Detail: null };
        var defaults = new CheckBox { Content = "Use model defaults", IsChecked = automatic };
        var widths = new StackPanel { Spacing = 10, Visibility = automatic ? Visibility.Collapsed : Visibility.Visible };
        var stars = AddShare(widths, "Star width", _retainedSharpen.Stars ?? 0.46, 0.01, value => ChangeSharpen(item => item with { Stars = value }));
        var detail = AddShare(widths, "Detail width", _retainedSharpen.Detail ?? 0.35, 0.01, value => ChangeSharpen(item => item with { Detail = value }));
        void DefaultsChanged(object sender, RoutedEventArgs args)
        {
            bool on = defaults.IsChecked == true;
            widths.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            ChangeSharpen(item => item with { Stars = on ? null : Math.Round(stars.Value, 2), Detail = on ? null : Math.Round(detail.Value, 2) });
        }
        defaults.Checked += DefaultsChanged;
        defaults.Unchecked += DefaultsChanged;
        SharpenPanel.Children.Add(defaults);
        SharpenPanel.Children.Add(widths);
        AddModelAndDevice(SharpenPanel, _retainedSharpen, backend => ChangeSharpen(item => item with { Backend = backend }));
    }

    private void BuildStarRemovalControls()
    {
        AddShare(StarRemovalPanel, "Keep halos", _retainedStarRemoval.Halos ?? 0, 0, value => ChangeStarRemoval(item => item with { Halos = value }));
        AddShare(StarRemovalPanel, "Keep galaxies", _retainedStarRemoval.Galaxies ?? 1, 0, value => ChangeStarRemoval(item => item with { Galaxies = value }));
        _galaxiesHint = new TextBlock { Text = "Lower Keep galaxies to see the Galaxies layer.", TextWrapping = TextWrapping.Wrap };
        StarRemovalPanel.Children.Add(_galaxiesHint);
        AddModelAndDevice(StarRemovalPanel, _retainedStarRemoval, backend => ChangeStarRemoval(item => item with { Backend = backend }));
    }

    private void AiOutputPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdating || AiOutputPicker.SelectedIndex < 0) return;
        _aiLayer = _retainedStarRemoval.Layers[AiOutputPicker.SelectedIndex];
        AiChanged();
    }

    private void AiPreviewPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdating) return;
        _useAiPreviewRegion = AiPreviewPicker.SelectedIndex == 0;
        AiChanged();
    }

    private void SelectAiRegion_Click(object sender, RoutedEventArgs e)
    {
        CancelPreview();
        AppWindow.Hide();
        PickPreviewRegionRequested?.Invoke();
    }

    // This changes only the overlay, including while an inference is in flight.
    private void AiOutlineToggle_Changed(object sender, RoutedEventArgs e) => PreviewOutlineChanged?.Invoke();

    internal void ShowAiNotes(IReadOnlyList<string> notes)
    {
        AiNotesText.Text = string.Join(Environment.NewLine, notes);
        AiNotesText.Visibility = notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshExport()
    {
        bool busy = _exportCancellation is not null;
        // Closing the window would cancel the export.
        SaveButton.IsEnabled = _isValid && !busy;
        SaveLinearAiButton.IsEnabled = SaveOutputsButton.IsEnabled = _isValid && !busy;
        SaveOutputsButton.Visibility = ResultAi?.AvailableOutputs.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        CancelExportButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        AiExportStatus.Visibility = AiExportStatus.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        OpenOutputsButton.Visibility = _savedOutputs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        OpenOutputsButton.Content = _savedOutputs.Count > 1 ? "Open outputs" : "Open";
    }

    private async void SaveLinearAi_Click(object sender, RoutedEventArgs e)
    {
        if (ResultAi is { } stack) await ExportAsync(stack, [stack.Output]);
    }

    private void SaveOutputsFlyout_Opening(object sender, object e)
    {
        OutputChoices.Children.Clear();
        if (ResultAi is not { } stack) return;
        var selected = (stack.StarRemoval?.Layers ?? stack.AvailableOutputs).ToHashSet();
        var save = new Button { HorizontalAlignment = HorizontalAlignment.Right, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        void Refresh()
        {
            save.Content = selected.Count > 1 ? "Choose folder…" : "Save…";
            save.IsEnabled = selected.Count > 0;
        }
        OutputChoices.Children.Add(new TextBlock { Text = "Linear FITS outputs", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        foreach (var output in stack.AvailableOutputs)
        {
            string title = AiFileToolSettings.Title(output);
            var choice = new CheckBox
            {
                Content = output == AiFileLayer.Denoised && stack.StarRemoval is not null ? $"{title} ({AiFileToolSettings.Title(stack.Layer)})" : title,
                IsChecked = selected.Contains(output),
            };
            choice.Checked += (_, _) => { selected.Add(output); Refresh(); };
            choice.Unchecked += (_, _) => { selected.Remove(output); Refresh(); };
            OutputChoices.Children.Add(choice);
        }
        save.Click += async (_, _) =>
        {
            SaveOutputsFlyout.Hide();
            await ExportAsync(stack, [.. stack.AvailableOutputs.Where(selected.Contains)]);
        };
        Refresh();
        OutputChoices.Children.Add(save);
    }

    private async Task ExportAsync(AiProcessingStack stack, IReadOnlyCollection<AiFileLayer> outputs)
    {
        if (_exportCancellation is not null || SaveLinearAiRequested is null) return;
        using var cancellation = new CancellationTokenSource();
        _exportCancellation = cancellation;
        _savedOutputs = [];
        AiExportStatus.Text = string.Empty;
        RefreshExport();
        try
        {
            var progress = new Progress<RestorationProgress>(step =>
            {
                if (_exportCancellation != cancellation || cancellation.IsCancellationRequested) return;
                AiExportStatus.Text = step.Message;
                AiExportStatus.Visibility = Visibility.Visible;
            });
            var saved = await SaveLinearAiRequested(stack, outputs, progress, cancellation.Token);
            _savedOutputs = saved ?? [];
            AiExportStatus.Text = _savedOutputs.Count == 0 ? string.Empty : "Saved " +
                Path.GetFileName(_savedOutputs.Count == 1 ? _savedOutputs[0] : Path.GetDirectoryName(_savedOutputs[0]));
        }
        catch (OperationCanceledException) { AiExportStatus.Text = "Export canceled."; }
        catch (Exception error) { AiExportStatus.Text = error.Message; }
        finally
        {
            _exportCancellation = null;
            RefreshExport();
        }
    }

    private void CancelExport_Click(object sender, RoutedEventArgs e) => _exportCancellation?.Cancel();

    private async void OpenOutputs_Click(object sender, RoutedEventArgs e)
    {
        try { await App.OpenDocumentPathsAsync(_savedOutputs); }
        catch (Exception error) { AiExportStatus.Text = error.Message; }
    }

    private void BuildNoiseControls()
    {
        // Construct once. Reparenting controls from an unrealized Expander when
        // toggling off/on can raise a WinUI fatal XAML exception.
        AddShare(AiParameterPanel, "Grain reduction", _retainedNoise.High, 0, value => ChangeNoise(ai => ai with { High = value }));
        AddShare(AiParameterPanel, "Mottle reduction", _retainedNoise.Low, 0, value => ChangeNoise(ai => ai with { Low = value }));
        var advanced = new StackPanel { Spacing = 10 };
        _aiModel.ItemsSource = new[] { new AiModelChoice(null) }.Concat(_retainedNoise.Model is { } name ? [new AiModelChoice(name)] : []);
        _aiModel.SelectedIndex = _retainedNoise.Model is null ? 0 : 1;
        _aiModel.SelectionChanged += (_, _) => { if (!_isUpdating && _aiModel.SelectedItem is AiModelChoice choice) ChangeNoise(ai => ai with { Model = choice.Name }); };
        advanced.Children.Add(_aiModel);
        var backends = new List<RestorationBackend> { new("", "Automatic"), new("directml", "DirectML"), new("cpu", "CPU") };
        // Keep an imported recipe's explicit provider visible, including a custom runtime's providers.
        if (_retainedNoise.Backend is { } provider && backends.All(choice => choice.Name != provider))
            backends.Add(new(provider, provider));
        var backend = new ComboBox { Header = "Device", HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = backends };
        backend.SelectedItem = backends.First(choice => choice.Name == (_retainedNoise.Backend ?? ""));
        backend.SelectionChanged += (_, _) =>
        {
            if (backend.SelectedItem is RestorationBackend choice)
                ChangeNoise(ai => ai with { Backend = choice.Name.Length == 0 ? null : choice.Name });
        };
        advanced.Children.Add(backend);
        var precision = new ComboBox { Header = "Precision", ItemsSource = new[] { "Automatic", "32-bit float", "16-bit float" } };
        precision.SelectedIndex = _retainedNoise.Precision switch { "f32" => 1, "f16" => 2, _ => 0 };
        precision.SelectionChanged += (_, _) => ChangeNoise(ai => ai with { Precision = precision.SelectedIndex switch { 1 => "f32", 2 => "f16", _ => null } });
        advanced.Children.Add(precision);
        void Number(string label, double value, double min, double max, Action<double> changed)
        {
            var box = new NumberBox { Header = label, Value = value, Minimum = min, Maximum = max, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
            box.ValueChanged += (_, args) => { if (double.IsFinite(args.NewValue)) changed(args.NewValue); };
            advanced.Children.Add(box);
        }
        Number("Noise scale (pixels)", _retainedNoise.Scale, 0.1, 100, value => ChangeNoise(ai => ai with { Scale = value }));
        Number("Tile size (0 = automatic)", _retainedNoise.Tile ?? 0, 0, 4096, value => ChangeNoise(ai => ai with { Tile = value == 0 ? null : (int)value }));
        Number("DirectML device index (0 = first GPU)", _retainedNoise.DeviceId ?? 0, 0, 32, value => ChangeNoise(ai => ai with { DeviceId = (int)value }));
        var refresh = new Button { Content = "Check models for updates" };
        refresh.Click += async (_, _) => await ModelActionAsync(async token =>
        {
            var catalog = await RestorationService.FetchCatalogAsync(token);
            var installed = await RestorationService.ListAsync();
            _isUpdating = true;
            try
            {
                var choices = new[] { new AiModelChoice(null) }.Concat(catalog.Models.Select(model => model.Name)
                    .Concat(installed.Select(model => model.Name)).Append(_retainedNoise.Model).Where(name => name is not null)
                    .Distinct().Order().Select(name => new AiModelChoice(name))).ToArray();
                _aiModel.ItemsSource = choices;
                _aiModel.SelectedItem = choices.First(choice => choice.Name == _retainedNoise.Model);
            }
            finally { _isUpdating = false; }
            AiProcessingService.RefreshAutomaticModel();
            _aiModelStatus.Text = "Catalog updated. The selected model installs automatically when needed.";
        });
        advanced.Children.Add(refresh);
        var update = new Button { Content = "Download / update selected model" };
        update.Click += async (_, _) => await ModelActionAsync(async token =>
        {
            var model = await RestorationService.DownloadAsync(_retainedNoise.Model, ModelProgress(), token);
            AiProcessingService.RefreshAutomaticModel();
            _aiModelStatus.Text = $"{model.Name} is installed.";
            DraftChanged();
        });
        advanced.Children.Add(update);
        var import = new Button { Content = "Import model folder…" };
        import.Click += async (_, _) => await ModelActionAsync(async token =>
        {
            var picker = new Microsoft.Windows.Storage.Pickers.FolderPicker(AppWindow.Id);
            var folder = await picker.PickSingleFolderAsync();
            if (folder is null) return;
            var model = await RestorationService.ImportAsync(folder.Path, token);
            ChangeNoise(ai => ai with { Model = model.Name });
            _isUpdating = true;
            try
            {
                _aiModel.ItemsSource = new[] { new AiModelChoice(null), new AiModelChoice(model.Name) };
                _aiModel.SelectedIndex = 1;
            }
            finally { _isUpdating = false; }
            _aiModelStatus.Text = $"Using {model.Name}.";
        });
        advanced.Children.Add(import);
        var verify = new Button { Content = "Verify installed model" };
        verify.Click += async (_, _) => await ModelActionAsync(async token =>
        {
            var installed = await RestorationService.ListAsync();
            var selected = installed.FirstOrDefault(model => model.Name == _retainedNoise.Model)
                ?? throw new InvalidOperationException("Select an installed model to verify.");
            token.ThrowIfCancellationRequested();
            await RestorationService.VerifyAsync(selected);
            _aiModelStatus.Text = $"Verified {selected.Name}.";
        });
        advanced.Children.Add(verify);
        var remove = new Button { Content = "Remove installed model…" };
        remove.Click += async (_, _) => await ModelActionAsync(async token =>
        {
            var installed = await RestorationService.ListAsync();
            var selected = installed.FirstOrDefault(model => model.Name == _retainedNoise.Model)
                ?? throw new InvalidOperationException("Select an installed model to remove.");
            var confirm = new ContentDialog { XamlRoot = ContentRoot.XamlRoot, Title = $"Remove {selected.Name}?",
                Content = "The downloaded model will be removed. It can be downloaded again later.",
                PrimaryButtonText = "Remove", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close };
            if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
            token.ThrowIfCancellationRequested();
            await RestorationService.RemoveAsync(selected);
            AiToggle.IsOn = false;
        });
        advanced.Children.Add(remove);


        advanced.Children.Add(_aiModelStatus);
        AiParameterPanel.Children.Add(new Expander { Header = "Model and device", Content = advanced,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch });
    }

    internal void ApplyPreviewRegion(ProcessingRegion region)
    {
        _aiRegion = region;
        AppWindow.Show();
        Activate();
        AiChanged();
    }

    private Progress<RestorationProgress> ModelProgress() => new Progress<RestorationProgress>(step => _aiModelStatus.Text = step.Message);
    private async Task ModelActionAsync(Func<CancellationToken, Task> action)
    {
        if (_modelBusy) return;
        _modelBusy = true;
        _modelCancellation = new();
        try { await action(_modelCancellation.Token); }
        catch (OperationCanceledException) { }
        catch (Exception error) { _aiModelStatus.Text = error.Message; SetPreviewStatus(false, error.Message); }
        finally { _modelBusy = false; _modelCancellation?.Dispose(); _modelCancellation = null; }
    }

    private sealed record AiModelChoice(string? Name)
    {
        public override string ToString() => Name ?? "Automatic (recommended model)";
    }
}
