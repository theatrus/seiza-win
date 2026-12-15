using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Seiza.App.Models;
using Seiza.App.Services;

namespace Seiza.App;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "The Window.Closed handler cancels and disposes file model operations and results.")]
public sealed partial class FitsStretchWindow
{
    private CancellationTokenSource? _fileModelCancellation;
    private AiFileModelResult? _fileModelResult;
    private readonly Dictionary<AiFileLayer, RenderedImageData> _fileModelPreviews = new();
    private bool _fileModelClosed;

    internal void InitializeFileModelTools(string source)
    {
        var panel = new StackPanel { Spacing = 8 };
        var tool = new ComboBox { Header = "Tool", ItemsSource = new[] { "Star Removal", "Sharpen" }, SelectedIndex = 0 };
        var device = new ComboBox { Header = "Device", ItemsSource = new[] { "Automatic", "CPU" }, SelectedIndex = 0 };
        var model = new TextBlock();
        var summary = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var defaults = new CheckBox { Content = "Use model defaults", IsChecked = true };
        var starlessControls = new StackPanel { Spacing = 6 };
        var sharpenControls = new StackPanel { Spacing = 6 };
        var run = new Button();
        var save = new Button();
        var stop = new Button { Content = "Cancel" };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        var notes = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        var layer = new ComboBox { Header = "Preview layer" };
        var preview = new Image { MaxHeight = 220, Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(preview, "AI output preview");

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
                ? "Split the full linear image into four layers. Galaxy separation uses the plate solution in the file and your object catalog. Keep controls how much signal stays in the starless layer."
                : "Sharpen the full linear image using its measured star profiles.";
            starlessControls.Visibility = isStarless ? Visibility.Visible : Visibility.Collapsed;
            sharpenControls.Visibility = isStarless ? Visibility.Collapsed : Visibility.Visible;
            tool.IsEnabled = device.IsEnabled = defaults.IsEnabled = halos.IsEnabled = galaxies.IsEnabled = !busy;
            stars.IsEnabled = detail.IsEnabled = !busy && defaults.IsChecked != true;
            run.Content = isStarless ? "Split Layers" : "Preview Sharpening";
            save.Content = isStarless ? "Save FITS Layer Set…" : "Save Sharpened FITS…";
            run.IsEnabled = !busy;
            save.IsEnabled = !busy && _fileModelResult is not null;
            stop.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            layer.Visibility = isStarless && _fileModelResult is not null ? Visibility.Visible : Visibility.Collapsed;
        }

        void ClearPreview()
        {
            _fileModelResult?.Dispose();
            _fileModelResult = null;
            _fileModelPreviews.Clear();
            preview.Source = null;
            layer.ItemsSource = null;
            status.Text = string.Empty;
            notes.Text = string.Empty;
            Refresh();
        }

        async Task PerformAsync(Func<CancellationToken, Task> action)
        {
            if (_fileModelCancellation is not null || _fileModelClosed) return;
            using var cancellation = new CancellationTokenSource();
            _fileModelCancellation = cancellation;
            Refresh();
            try { await action(cancellation.Token); }
            catch (OperationCanceledException) { if (!_fileModelClosed) status.Text = "Operation canceled."; }
            catch (Exception error) { if (!_fileModelClosed) status.Text = error.Message; }
            finally
            {
                _fileModelCancellation = null;
                if (_fileModelClosed) ClearFileModelResult();
                else Refresh();
            }
        }

        void ShowPreview(AiFileLayer selected)
        {
            preview.Source = null;
            if (!_fileModelPreviews.TryGetValue(selected, out RenderedImageData? rendered)) return;
            var bitmap = new WriteableBitmap(rendered.Width, rendered.Height);
            using (Stream pixels = bitmap.PixelBuffer.AsStream()) pixels.Write(rendered.Bgra);
            bitmap.Invalidate();
            preview.Source = bitmap;
        }

        foreach (Slider slider in new[] { halos, galaxies, stars, detail })
        {
            string label = Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(slider);
            slider.ValueChanged += (_, args) =>
            {
                slider.Header = $"{label} ({args.NewValue:P0})";
                ClearPreview();
            };
        }
        tool.SelectionChanged += (_, _) => ClearPreview();
        device.SelectionChanged += (_, _) => ClearPreview();
        defaults.Checked += (_, _) => ClearPreview();
        defaults.Unchecked += (_, _) => ClearPreview();
        layer.SelectionChanged += (_, _) =>
        {
            if (layer.SelectedItem is FileLayerChoice selected) ShowPreview(selected.Layer);
        };
        stop.Click += (_, _) => _fileModelCancellation?.Cancel();
        run.Click += async (_, _) => await PerformAsync(async token =>
        {
            ClearPreview();
            AiFileToolSettings settings = Settings();
            status.Text = $"Preparing {settings.ModelName}…";
            var progress = new Progress<RestorationProgress>(step =>
            {
                if (!_fileModelClosed && _fileModelCancellation?.Token == token && !token.IsCancellationRequested)
                    status.Text = step.Message;
            });
            AiFileModelResult pending = await RestorationService.ProcessFileAsync(source, settings, progress, token);
            try
            {
                foreach (AiFileLayer item in pending.Layers)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        _fileModelPreviews[item] = await ImageRenderService.RenderAsync(pending.PathFor(item),
                            maxDimension: 640, cancellationToken: token);
                    }
                    catch (Exception error) when (error is SeizaCoreException or IOException)
                    {
                        // A blank layer remains a valid linear FITS output even without a display stretch.
                    }
                }
                token.ThrowIfCancellationRequested();
                _fileModelResult = pending;
                layer.ItemsSource = pending.Layers.Select(item => new FileLayerChoice(item)).ToArray();
                layer.SelectedIndex = 0;
                ShowPreview(pending.Layers[0]);
                notes.Text = string.Join(Environment.NewLine, pending.Notes);
                status.Text = Starless() ? $"{pending.Layers.Count} aligned FITS layers ready to save." : "Sharpened FITS ready to save.";
            }
            finally
            {
                if (!ReferenceEquals(_fileModelResult, pending)) pending.Dispose();
            }
        });
        save.Click += async (_, _) => await PerformAsync(async token =>
        {
            if (_fileModelResult is not { } result) return;
            string name = Path.GetFileNameWithoutExtension(source);
            if (Starless())
            {
                var picker = new Microsoft.Windows.Storage.Pickers.FolderPicker(AppWindow.Id);
                var folder = await picker.PickSingleFolderAsync();
                if (folder is null || token.IsCancellationRequested) return;
                status.Text = "Saving FITS layers…";
                string destination = await Task.Run(() => result.SaveLayers(folder.Path, name + "-star-removal", token), token);
                if (!_fileModelClosed) status.Text = $"Saved {result.Layers.Count} layers in {destination}.";
            }
            else
            {
                var picker = new Microsoft.Windows.Storage.Pickers.FileSavePicker(AppWindow.Id)
                { SuggestedFileName = name + "-sharpened" };
                picker.FileTypeChoices.Add("Linear FITS", [".fits"]);
                var file = await picker.PickSaveFileAsync();
                if (file is null || token.IsCancellationRequested) return;
                status.Text = "Saving linear FITS…";
                await Task.Run(() => result.SaveSharpened(source, file.Path, token), token);
                if (!_fileModelClosed) status.Text = $"Saved {Path.GetFileName(file.Path)}.";
            }
        });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (Button button in new[] { run, save, stop }) buttons.Children.Add(button);
        var download = new TextBlock { Text = "The model downloads on first use.", TextWrapping = TextWrapping.Wrap };
        foreach (UIElement item in new UIElement[] { tool, model, device, starlessControls, sharpenControls,
                     summary, download, buttons, layer, preview, status, notes })
            panel.Children.Add(item);
        FileModelPanel.Children.Add(new Expander { Header = "AI Sharpen and Star Removal", Content = panel,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch });
        Refresh();
    }

    private void ClearFileModelResult()
    {
        _fileModelResult?.Dispose();
        _fileModelResult = null;
        _fileModelPreviews.Clear();
    }

    private void CloseFileModelTools()
    {
        _fileModelClosed = true;
        if (_fileModelCancellation is { } cancellation) cancellation.Cancel();
        else ClearFileModelResult();
    }

    private sealed record FileLayerChoice(AiFileLayer Layer)
    {
        public override string ToString() => Layer == AiFileLayer.Spikes ? "Diffraction Spikes" : Layer.ToString();
    }
}
