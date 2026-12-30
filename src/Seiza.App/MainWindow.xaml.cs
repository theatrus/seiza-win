using Microsoft.UI.Xaml;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace Seiza.App;

/// <summary>
/// The application window. This hosts a Frame that displays pages. Add your
/// UI and logic to MainPage.xaml / MainPage.xaml.cs instead of here so you
/// can use Page features such as navigation events and the Loaded lifecycle.
/// </summary>
public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        WindowIcon.Apply(AppWindow);

        // Navigate the root frame to the main page on startup.
        RootFrame.Navigate(typeof(MainPage));
        if (RootFrame.Content is MainPage page)
        {
            page.AttachWindow(this);
        }
    }

    public void SetDocumentTitle(string fileName)
    {
        string title = $"{fileName} — Seiza Desktop";
        AppTitleBar.Title = title;
        AppWindow.Title = title;
    }

    public Task OpenPathAsync(string path) => RootFrame.Content is MainPage page
        ? page.OpenPathAsync(path)
        : Task.CompletedTask;

    internal Task OpenLayerAsync(Services.AiFileModelResult result, Models.AiFileLayer layer, string original, string stem) =>
        RootFrame.Content is MainPage page ? page.OpenLayerAsync(result, layer, original, stem) : Task.CompletedTask;

    public Task OpenFolderAsync(string path) => RootFrame.Content is MainPage page
        ? page.OpenFolderAsync(path)
        : Task.CompletedTask;

    internal Task OpenImageListAsync(string path) => RootFrame.Content is MainPage page
        ? page.OpenImageListAsync(path)
        : Task.CompletedTask;

    internal bool HasDocument => RootFrame.Content is MainPage { HasImage: true };

    internal string? CurrentPath => RootFrame.Content is MainPage page
        ? page.CurrentPath
        : null;
}
