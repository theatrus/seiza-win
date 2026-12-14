using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Seiza.App.Services;
using Windows.Graphics;

namespace Seiza.App;

public sealed class ColorStackWindow : Window, IDisposable
{
    private readonly ComboBox _mode = new() { Header = "Input", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly StackPanel _channels = new() { Spacing = 8 };
    private readonly TextBox _red = new() { Header = "Red stack" };
    private readonly TextBox _green = new() { Header = "Green stack" };
    private readonly TextBox _blue = new() { Header = "Blue stack" };
    private readonly TextBox _luminance = new() { Header = "Luminance stack (optional)" };
    private readonly TextBox _rgb = new() { Header = "Existing linear RGB / OSC stack" };
    private readonly CheckBox _aligned = new() { Content = "These channels share a pixel grid and orientation" };
    private readonly CheckBox _calibrate = new() { Content = "Calibrate broadband RGB against Gaia before stretching", IsChecked = true };
    private readonly CheckBox _solve = new() { Content = "Solve / verify the RGB image before Gaia calibration", IsChecked = true };
    private readonly InfoBar _status = new() { IsClosable = false };
    private readonly StackPanel _inputs = new() { Spacing = 12 };
    private readonly ContentControl _inputHost = new();
    private readonly Button _run = new() { Content = "Save linear color image…" };
    private readonly Button _install = new() { Content = "Download legacy Gaia DR3 photometry…" };
    private readonly Button _open = new() { Content = "Open result…", IsEnabled = false, Visibility = Visibility.Collapsed };
    private readonly Button _catalogSettings = new() { Content = "Open Catalog Settings" };
    private readonly ProgressRing _progress = new() { IsActive = false, Visibility = Visibility.Collapsed, Width = 24, Height = 24 };
    private readonly CancellationTokenSource _lifetime = new();
    private bool _busy, _closed;
    private string? _output;

    public ColorStackWindow(string? initialRgb = null)
    {
        Title = "Color stacking — Seiza Desktop";
        WindowIcon.Apply(AppWindow);
        _mode.Items.Add("Combine aligned R / G / B (optional L)");
        _mode.Items.Add("Calibrate an existing RGB / OSC stack");
        _inputs.Children.Add(_mode);
        _channels.Children.Add(Picker(_red)); _channels.Children.Add(Picker(_green)); _channels.Children.Add(Picker(_blue));
        _channels.Children.Add(Picker(_luminance)); _channels.Children.Add(_aligned);
        _inputs.Children.Add(_channels);
        var rgbPanel = Picker(_rgb); _inputs.Children.Add(rgbPanel);
        _mode.SelectionChanged += (_, _) =>
        {
            _channels.Visibility = _mode.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
            rgbPanel.Visibility = _mode.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        };
        _mode.SelectedIndex = initialRgb is null ? 0 : 1;
        _rgb.Text = initialRgb ?? string.Empty;
        _inputs.Children.Add(new TextBlock { Text = "Use a common alignment reference for channel stacks. For broadband calibration, use a full Gaia DR4 set from Catalog Settings or install the separate Gaia DR3 photometry catalog.", TextWrapping = TextWrapping.Wrap });
        _inputs.Children.Add(_calibrate);
        _inputs.Children.Add(_solve);
        _inputs.Children.Add(new TextBlock { Text = "With solving off, the input must already have valid sky coordinates (WCS).", TextWrapping = TextWrapping.Wrap });
        _inputs.Children.Add(_install);
        _calibrate.Checked += (_, _) => _solve.IsEnabled = true;
        _calibrate.Unchecked += (_, _) => _solve.IsEnabled = false;
        var root = new StackPanel { Spacing = 16, Padding = new Thickness(24) };
        root.Children.Add(new TextBlock { Text = "Compose and calibrate color", FontSize = 24 });
        var advanced = new Button { Content = "Narrowband, continuum and RGB stars…" };
        advanced.Click += (_, _) => App.ShowColorTools();
        root.Children.Add(advanced);
        _inputHost.Content = _inputs;
        root.Children.Add(_inputHost);

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.Children.Add(new ScrollViewer { Content = root, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        var footer = new StackPanel { Padding = new Thickness(24, 12, 24, 16), Spacing = 8 };
        footer.Children.Add(_status);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        _run.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        actions.Children.Add(_run);
        actions.Children.Add(_open);
        actions.Children.Add(_progress);
        footer.Children.Add(actions);
        Grid.SetRow(footer, 1);
        layout.Children.Add(footer);
        layout.Loaded += SizeWindow;
        Content = layout;

        _catalogSettings.Click += (_, _) => App.ShowCatalogSettings();
        _run.Click += Run_Click; _install.Click += Install_Click;
        _open.Click += async (_, _) => { if (_output is not null) await App.OpenDocumentPathsAsync([_output]); };
        Closed += (_, _) => Dispose();
    }

    private void SizeWindow(object sender, RoutedEventArgs e)
    {
        var root = (FrameworkElement)sender;
        root.Loaded -= SizeWindow;
        RectInt32 area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        double scale = root.XamlRoot.RasterizationScale;
        int margin = (int)Math.Round(24 * scale);
        int width = Math.Min((int)Math.Round(760 * scale), area.Width - 2 * margin);
        int height = Math.Min((int)Math.Round(880 * scale), area.Height - 2 * margin);
        AppWindow.MoveAndResize(new RectInt32(area.X + (area.Width - width) / 2,
            area.Y + (area.Height - height) / 2, width, height));
    }

    private Grid Picker(TextBox field)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(field);
        var button = new Button { Content = "Browse…", VerticalAlignment = VerticalAlignment.Bottom };
        Grid.SetColumn(button, 1); grid.Children.Add(button);
        button.Click += async (_, _) =>
        {
            try
            {
                var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(AppWindow.Id);
                foreach (string extension in ImageFileTypes.AstronomyExtensions) picker.FileTypeFilter.Add(extension);
                var file = await picker.PickSingleFileAsync();
                if (!_closed && file is not null) field.Text = file.Path;
            }
            catch (Exception error) { Show(error.Message, InfoBarSeverity.Error); }
        };
        return grid;
    }

    private async void Run_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        SetBusy(true);
        try
        {
            var picker = new Microsoft.Windows.Storage.Pickers.FileSavePicker(AppWindow.Id)
            { SuggestedFileName = "color-stack", DefaultFileExtension = ".fits", ShowOverwritePrompt = true };
            picker.FileTypeChoices.Add("Linear FITS", [".fits"]); picker.FileTypeChoices.Add("Linear XISF", [".xisf"]);
            var file = await picker.PickSaveFileAsync();
            if (_closed || file is null) return;
            Show("Composing / calibrating. The native operation finishes safely before cancellation is observed.", InfoBarSeverity.Informational);
            var result = await ColorWorkflowService.RunAsync(new(_red.Text, _green.Text, _blue.Text,
                string.IsNullOrWhiteSpace(_luminance.Text) ? null : _luminance.Text, _mode.SelectedIndex == 1 ? _rgb.Text : null,
                file.Path, _aligned.IsChecked == true, _calibrate.IsChecked == true, CatalogSettingsStore.LoadCatalogDirectory(), _solve.IsChecked == true), _lifetime.Token);
            if (!_closed)
            {
                _output = result.Output;
                _open.Visibility = _output is not null ? Visibility.Visible : Visibility.Collapsed;
                Show(result.Message, result.Output is null ? InfoBarSeverity.Warning : InfoBarSeverity.Success,
                    result.OfferCatalogSettings);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { Show(error.Message, InfoBarSeverity.Error); }
        finally { SetBusy(false); }
    }

    private async void Install_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        SetBusy(true);
        try
        {
            string? directory = CatalogSettingsStore.LoadCatalogDirectory();
            await Task.Run(() => ParallaxCatalogService.InstallPhotometry(directory, update => DispatcherQueue.TryEnqueue(() => Show(update.Message, InfoBarSeverity.Informational))));
            Show("Offline Gaia DR3 photometry installed and verified.", InfoBarSeverity.Success);
        }
        catch (Exception error) { Show(error.Message, InfoBarSeverity.Error); }
        finally { SetBusy(false); }
    }

    private void Show(string message, InfoBarSeverity severity, bool offerCatalogSettings = false)
    {
        if (_closed) return;
        _status.Message = message;
        _status.Severity = severity;
        _status.ActionButton = offerCatalogSettings ? _catalogSettings : null;
        _status.IsOpen = true;
    }
    private void SetBusy(bool busy)
    {
        _busy = busy;
        if (_closed) { if (!busy) _lifetime.Dispose(); return; }
        _inputHost.IsEnabled = !busy;
        _run.IsEnabled = !busy;
        _open.IsEnabled = !busy && _output is not null;
        _progress.IsActive = busy;
        _progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        _lifetime.Cancel();
        if (!_busy) _lifetime.Dispose();
        GC.SuppressFinalize(this);
    }
}
