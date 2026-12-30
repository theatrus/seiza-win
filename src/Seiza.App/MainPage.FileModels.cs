using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Seiza.App.Models;
using Seiza.App.Services;

namespace Seiza.App;

public sealed partial class MainPage
{
    private readonly Dictionary<string, AiFileDocument> _fileDocuments = new(StringComparer.OrdinalIgnoreCase);
    private AiFileDocument? _fileDocument;
    private CancellationTokenSource? _fileModelCancellation;
    private Action? _refreshFileControls;

    private void FileTools_Click(object sender, RoutedEventArgs e) =>
        FileToolsPane.Visibility = FileToolsPane.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;

    private void InitializeFileModelTools()
    {
        var tool = new ComboBox { Header = "Tool", ItemsSource = new[] { "Star Removal", "Sharpen" }, SelectedIndex = 0 };
        var device = new ComboBox { Header = "Device", ItemsSource = new[] { "Automatic", "CPU" }, SelectedIndex = 0 };
        var model = new TextBlock();
        var summary = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var defaults = new CheckBox { Content = "Use model defaults", IsChecked = true };
        var starlessControls = new StackPanel { Spacing = 6 };
        var sharpenControls = new StackPanel { Spacing = 6 };
        var run = new Button();
        var stop = new Button { Content = "Cancel" };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        var notes = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        static Slider Amount(string label, double value, double minimum, StackPanel host)
        {
            var slider = new Slider { Header = $"{label} ({value:P0})", Minimum = minimum,
                Maximum = 1, StepFrequency = 0.01, Value = value };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(slider, label);
            host.Children.Add(slider);
            return slider;
        }

        var halos = Amount("Keep halos", 0, 0, starlessControls);
        var galaxies = Amount("Keep galaxies", 0, 0, starlessControls);
        sharpenControls.Children.Add(defaults);
        var stars = Amount("Star width", 0.46, 0.01, sharpenControls);
        var detail = Amount("Detail width", 0.35, 0.01, sharpenControls);

        bool Starless() => tool.SelectedIndex == 0;
        AiFileToolSettings Settings() => Starless()
            ? new(AiFileTool.Starless, device.SelectedIndex == 1 ? "cpu" : null, halos.Value, galaxies.Value)
            : new(AiFileTool.Sharpen, device.SelectedIndex == 1 ? "cpu" : null,
                Stars: defaults.IsChecked == true ? null : stars.Value,
                Detail: defaults.IsChecked == true ? null : detail.Value);

        void Refresh()
        {
            bool isStarless = Starless();
            bool busy = _fileModelCancellation is not null;
            model.Text = Settings().ModelName;
            summary.Text = isStarless
                ? "Apply replaces the view with Starless and opens Stars, Diffraction Spikes and Galaxies separately. Keep controls how much signal stays in Starless. Galaxy separation uses the plate solution and object catalog."
                : "Apply sharpens stars and detail using measured star profiles.";
            starlessControls.Visibility = isStarless ? Visibility.Visible : Visibility.Collapsed;
            sharpenControls.Visibility = isStarless ? Visibility.Collapsed : Visibility.Visible;
            tool.IsEnabled = device.IsEnabled = defaults.IsEnabled = halos.IsEnabled = galaxies.IsEnabled = !busy;
            stars.IsEnabled = detail.IsEnabled = !busy && defaults.IsChecked != true;
            run.Content = isStarless ? "Apply Star Removal" : "Apply Sharpen";
            run.IsEnabled = !busy && !ViewModel.IsLoading && _stretchWindow is null && SupportsAstronomyProcessing(_currentMetadata);
            stop.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            notes.Text = _fileDocument is null ? string.Empty : string.Join(Environment.NewLine, _fileDocument.Result.Notes);
            if (!busy) status.Text = _stretchWindow is null ? string.Empty : "Finish editing in Processing before applying a tool.";
        }
        _refreshFileControls = Refresh;
        foreach (Slider slider in new[] { halos, galaxies, stars, detail })
        {
            string label = Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(slider);
            slider.ValueChanged += (_, args) => slider.Header = $"{label} ({args.NewValue:P0})";
        }
        tool.SelectionChanged += (_, _) => Refresh();
        defaults.Checked += (_, _) => Refresh();
        defaults.Unchecked += (_, _) => Refresh();
        stop.Click += (_, _) => _fileModelCancellation?.Cancel();
        run.Click += async (_, _) => await RunFileOperationAsync(async token =>
        {
            if (_currentPath is not { } source || _stretchWindow is not null) return;
            int generation = _loadGeneration;
            AiFileToolSettings settings = Settings();
            status.Text = $"Preparing {settings.ModelName}…";
            var progress = new Progress<RestorationProgress>(step =>
            {
                if (!_disposed && _fileModelCancellation?.Token == token && !token.IsCancellationRequested)
                    status.Text = step.Message;
            });
            using var input = _fileDocument?.Result.Retain();
            using var result = await RestorationService.ProcessFileAsync(source, settings, progress, token);
            token.ThrowIfCancellationRequested();
            if (_disposed || generation != _loadGeneration) return;

            string original = _fileDocument?.Original ?? source;
            string stem = Path.GetFileNameWithoutExtension(_fileDocument?.Name ?? source);
            var primary = new AiFileDocument(result, result.Layers[0], original, stem);
            status.Text = "Opening linear FITS…";
            if (!await LoadImageAsync(primary.Path, processingOverride: CurrentProcessing(), applied: primary)) return;
            foreach (AiFileLayer item in result.Layers.Skip(1))
            {
                if (_disposed || !ReferenceEquals(_fileDocument, primary)) return;
                await App.CreateDocumentWindow().OpenLayerAsync(result, item, original, stem);
            }
            if (!_disposed && ReferenceEquals(_fileDocument, primary)) _ownerWindow?.Activate();
        });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        buttons.Children.Add(run);
        buttons.Children.Add(stop);
        var hint = new TextBlock
        {
            Text = "Runs once on the full linear image before Processing. Adjusting controls does not change the image. The model downloads on first use.",
            TextWrapping = TextWrapping.Wrap,
        };
        foreach (UIElement item in new UIElement[] { tool, model, device, starlessControls, sharpenControls,
                     summary, hint, buttons, status, notes }) FileModelPanel.Children.Add(item);
    }

    internal async Task OpenLayerAsync(AiFileModelResult result, AiFileLayer layer, string original, string stem)
    {
        if (_disposed) return;
        // A blank layer can fail automatic stretch and is still a valid, saveable FITS file.
        var document = new AiFileDocument(result.Retain(), layer, original, stem);
        _fileDocuments.Add(original, document);
        _fileDocument = document;
        UpdateFileTitle();
        RefreshFileTools();
        await LoadImageAsync(document.Path);
    }

    private void UpdateFileTitle()
    {
        string title = _fileDocument?.Title ?? Path.GetFileName(_currentPath) ?? string.Empty;
        ViewModel.FileName = title;
        _ownerWindow?.SetDocumentTitle(title);
    }

    private void RefreshFileTools()
    {
        bool busy = _fileModelCancellation is not null;
        FileToolsButton.IsEnabled = busy || SupportsAstronomyProcessing(_currentMetadata);
        if (!FileToolsButton.IsEnabled && !ViewModel.IsLoading) FileToolsPane.Visibility = Visibility.Collapsed;
        SaveLayerButton.Visibility = _fileDocument is null ? Visibility.Collapsed : Visibility.Visible;
        SaveSetButton.Visibility = _fileDocument?.Layer == AiFileLayer.Starless ? Visibility.Visible : Visibility.Collapsed;
        RevertLayerButton.Visibility = _fileDocument?.Layer is AiFileLayer.Starless or AiFileLayer.Sharpened
            ? Visibility.Visible : Visibility.Collapsed;
        SaveLayerButton.IsEnabled = SaveSetButton.IsEnabled = RevertLayerButton.IsEnabled =
            !busy && !ViewModel.IsLoading && _stretchWindow is null;
        _refreshFileControls?.Invoke();
    }

    private async Task RunFileOperationAsync(Func<CancellationToken, Task> operation)
    {
        if (_disposed || _fileModelCancellation is not null) return;
        using var cancellation = new CancellationTokenSource();
        _fileModelCancellation = cancellation;
        ViewModel.ErrorMessage = null;
        UpdateVisualState();
        try { await operation(cancellation.Token); }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (!_disposed) ViewModel.ErrorMessage = DescribeException(error); }
        finally
        {
            _fileModelCancellation = null;
            UpdateVisualState();
        }
    }

    private async void SaveLayer_Click(object sender, RoutedEventArgs e) => await RunFileOperationAsync(async token =>
    {
        if (_fileDocument is not { } document || _ownerWindow is null) return;
        using var result = document.Result.Retain();
        var picker = new Microsoft.Windows.Storage.Pickers.FileSavePicker(_ownerWindow.AppWindow.Id)
        { SuggestedFileName = Path.GetFileNameWithoutExtension(document.Name) };
        picker.FileTypeChoices.Add("Linear FITS", [".fits"]);
        var file = await picker.PickSaveFileAsync();
        if (file is null || token.IsCancellationRequested) return;
        await Task.Run(() => result.SaveLayer(document.Layer, document.Original, file.Path, token), token);
        document.SavedPath = file.Path;
        if (!_disposed && ReferenceEquals(document, _fileDocument)) UpdateFileTitle();
    });

    private async void SaveSet_Click(object sender, RoutedEventArgs e) => await RunFileOperationAsync(async token =>
    {
        if (_fileDocument is not { Layer: AiFileLayer.Starless } document || _ownerWindow is null) return;
        using var result = document.Result.Retain();
        var picker = new Microsoft.Windows.Storage.Pickers.FolderPicker(_ownerWindow.AppWindow.Id);
        var folder = await picker.PickSingleFolderAsync();
        if (folder is null || token.IsCancellationRequested) return;
        string target = await Task.Run(() => result.SaveLayers(folder.Path, document.Stem + "-star-removal", token), token);
        document.SavedPath = Path.Combine(target, AiFileToolSettings.FileName(document.Layer));
        if (!_disposed && ReferenceEquals(document, _fileDocument))
        {
            UpdateFileTitle();
            ViewModel.StatusText = $"Saved all four layers in {target}.";
        }
    });

    private async void RevertLayer_Click(object sender, RoutedEventArgs e)
    {
        if (_fileDocument is { } document && !ViewModel.IsLoading && _fileModelCancellation is null)
            await LoadImageAsync(document.Original, revert: true);
    }
}
