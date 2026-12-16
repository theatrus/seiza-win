using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Seiza.App.Models;
using Seiza.App.Services;

namespace Seiza.App;

public sealed partial class ImageStackWindow
{
    private async void ReviewQuality_Click(object sender, RoutedEventArgs e)
    {
        if (_closed || _routing || _running || _activeDialog is not null) return;
        var paths = SelectedPaths;
        if (paths.Count == 0) return;

        string? fallback = string.IsNullOrWhiteSpace(QualityFilter.Text)
            ? null : ImageFilenameFilter.FromName(QualityFilter.Text).FilenameSuffix;
        var filters = paths.ToDictionary(path => path,
            path => ImageFilenameFilter.Resolve(path, _filterNames)?.FilenameSuffix ?? fallback,
            StringComparer.OrdinalIgnoreCase);
        using var cancellation = new CancellationTokenSource();
        var status = new TextBlock { Text = $"Reading {paths.Count} lights…" };
        var bar = new ProgressBar { Maximum = paths.Count };
        var content = new StackPanel { Spacing = 10, MinWidth = 300 };
        content.Children.Add(status);
        content.Children.Add(bar);
        var dialog = new ContentDialog
        {
            XamlRoot = ContentRoot.XamlRoot,
            Title = "Frame quality",
            Content = content,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };
        dialog.Closing += (_, _) => cancellation.Cancel();
        var progress = new Progress<int>(count =>
        {
            if (_closed || cancellation.IsCancellationRequested) return;
            status.Text = $"Measured {count} of {paths.Count} lights";
            bar.Value = count;
        });
        var response = ShowDialogAsync(dialog);
        LightQualityRow[] rows;
        try
        {
            var panelForPath = SkyGroupingToggle.IsOn ? _skyAnalysis?.CreateReviewPanelLookup() : null;
            rows = await LightQualityService.ReviewAsync(paths, filters, progress, cancellation.Token, panelForPath);
        }
        catch (OperationCanceledException)
        {
            await response;
            return;
        }
        catch (Exception error)
        {
            if (!_closed && !cancellation.IsCancellationRequested)
            {
                dialog.Content = new TextBlock { Text = error.Message, TextWrapping = TextWrapping.Wrap };
                dialog.CloseButtonText = "Close";
            }
            await response;
            return;
        }
        if (_closed || cancellation.IsCancellationRequested)
        {
            await response;
            return;
        }

        var ordered = rows.OrderBy(r => r.Assessment.Status switch { "Review" => 0, "Unscored" => 1, _ => 2 }).ToArray();
        int flagged = rows.Count(r => r.Assessment.Status == "Review");
        int unscored = rows.Count(r => r.Assessment.Status == "Unscored");
        content.Children.Clear();
        content.Children.Add(new TextBlock
        {
            Text = $"{flagged} flagged  ·  {unscored} unscored  ·  {rows.Length} lights",
            Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"]
        });
        content.Children.Add(new TextBlock
        {
            Text = "Check lights to leave out of this stack. Your files stay on disk. Use Select all in Light frames to restore the selection.",
            TextWrapping = TextWrapping.Wrap
        });
        var list = new ListView
        {
            ItemsSource = ordered,
            ItemTemplate = (DataTemplate)ContentRoot.Resources["QualityTemplate"],
            SelectionMode = ListViewSelectionMode.Multiple,
            Height = Math.Clamp(ContentRoot.ActualHeight - 380, 140, 400)
        };
        var toggle = new Button { Content = "Select flagged", IsEnabled = flagged > 0 };
        toggle.Click += (_, _) =>
        {
            list.SelectedItems.Clear();
            foreach (var row in ordered.Take(flagged)) list.SelectedItems.Add(row);
        };
        var clear = new Button { Content = "Clear selection" };
        clear.Click += (_, _) => list.SelectedItems.Clear();
        var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        controls.Children.Add(toggle);
        controls.Children.Add(clear);
        content.Children.Add(controls);
        content.Children.Add(list);
        dialog.CloseButtonText = "Close";
        dialog.PrimaryButtonText = "Exclude selected";
        dialog.IsPrimaryButtonEnabled = false;
        list.SelectionChanged += (_, _) =>
        {
            int count = list.SelectedItems.Count;
            dialog.IsPrimaryButtonEnabled = count > 0;
            dialog.PrimaryButtonText = count == 0 ? "Exclude selected" : $"Exclude {count} from stack";
        };
        if (await response == ContentDialogResult.Primary && !_closed)
            SelectSkyPaths(list.SelectedItems.Cast<LightQualityRow>().Select(row => row.Path).ToArray(), false);
    }
}
