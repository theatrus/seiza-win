using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Seiza.App.Models;
using Windows.UI;

namespace Seiza.App;

public sealed partial class MainPage
{
    private StackPanel MosaicSummary(ImageStackResult result, bool showName)
    {
        var panel = new StackPanel { Spacing = 8 };
        var diagnostics = new StackPanel { Spacing = 10 };
        var details = new Expander
        {
            Header = "Details",
            Content = diagnostics,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        panel.Children.Add(new TextBlock
        {
            Text = showName ? $"Coverage · {Path.GetFileName(result.OutputPath)}" : "Mosaic coverage",
            Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
            TextWrapping = TextWrapping.Wrap,
        });

        if (result.Coverage is { } stats)
        {
            // WinUI also caps the dialog height on tall displays.
            double mapHeight = Math.Clamp(XamlRoot.Size.Height - 510, 180, 300);
            AddCoverageMap(panel, stats, mapHeight);
            panel.Children.Add(CoverageMetrics(stats));
        }

        // The first disposition is the anchor, which has no independent fit.
        var fits = result.Dispositions.Skip(1)
            .Where(d => d.Accepted && d.Diagnostics is { MatchedStars: > 0, RmsPixels: >= 0 })
            .Select(d => (Name: Path.GetFileName(d.Source), Rms: d.Diagnostics!.RmsPixels!.Value))
            .OrderBy(d => d.Rms).ToArray();
        if (fits.Length > 0)
        {
            double median = (fits[(fits.Length - 1) / 2].Rms + fits[fits.Length / 2].Rms) / 2;
            panel.Children.Add(new TextBlock
            {
                Text = $"Registration RMS · {median:N2} px median · {fits[^1].Rms:N2} px worst",
                TextWrapping = TextWrapping.Wrap,
            });
            if (fits[^1].Name is { Length: > 0 } name)
                diagnostics.Children.Add(new TextBlock
                {
                    Text = $"Highest registration RMS ({fits[^1].Rms:N2} px) · {name}",
                    TextWrapping = TextWrapping.Wrap,
                });
        }
        diagnostics.Children.Add(new TextBlock
        {
            Text = result.Coverage?.MedianSeamStep is double step
                ? $"Estimated seam step · {step:G3} linear units (median absolute change at coverage edges)"
                : "Seam estimate unavailable.",
            TextWrapping = TextWrapping.Wrap,
        });
        diagnostics.Children.Add(new TextBlock { Text = result.CanvasNote, TextWrapping = TextWrapping.Wrap });
        if (result.SensorRegions is { Count: 9 } cells)
            diagnostics.Children.Add(SensorResidualGrid(cells));
        details.Expanding += (_, _) => details.DispatcherQueue.TryEnqueue(() => details.StartBringIntoView());
        panel.Children.Add(details);
        return panel;
    }

    private static void AddCoverageMap(StackPanel panel, MosaicCoverage stats, double mapHeight)
    {
        Color[] colors =
        [
            Color.FromArgb(255, 23, 28, 41),
            Color.FromArgb(255, 47, 99, 171),
            Color.FromArgb(255, 20, 181, 167),
            Color.FromArgb(255, 249, 198, 74),
            Color.FromArgb(255, 233, 100, 75),
        ];

        var bitmap = new WriteableBitmap(stats.Width, stats.Height);
        var pixels = new byte[stats.Map.Length * 4];
        for (int i = 0; i < stats.Map.Length; i++)
        {
            Color color = colors[stats.Map[i]];
            pixels[i * 4] = color.B;
            pixels[i * 4 + 1] = color.G;
            pixels[i * 4 + 2] = color.R;
            pixels[i * 4 + 3] = 255;
        }
        using (Stream stream = bitmap.PixelBuffer.AsStream()) stream.Write(pixels);
        panel.Children.Add(new Image { Source = bitmap, MaxHeight = mapHeight, Stretch = Stretch.Uniform });

        var legend = new Grid { ColumnSpacing = 4 };
        string[] labels = ["Empty", "1", "2", "3", "4+"];
        for (int i = 0; i < colors.Length; i++)
        {
            legend.ColumnDefinitions.Add(new ColumnDefinition());
            var entry = new StackPanel { Spacing = 2 };
            entry.Children.Add(new Border
            {
                Height = 6, CornerRadius = new CornerRadius(2),
                Background = new SolidColorBrush(colors[i]),
            });
            entry.Children.Add(new TextBlock { Text = labels[i], TextAlignment = TextAlignment.Center });
            entry.Children.Add(new TextBlock
            {
                Text = $"{(double)stats.Bins[i] / stats.Bins.Sum():P1}",
                TextAlignment = TextAlignment.Center,
            });
            Grid.SetColumn(entry, i);
            legend.Children.Add(entry);
        }
        panel.Children.Add(legend);
        panel.Children.Add(new TextBlock
        {
            Text = "Inputs per pixel · share of full canvas" +
                (stats.Channels > 1 ? " · minimum across channels" : ""),
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            TextWrapping = TextWrapping.Wrap,
        });
    }

    private static Grid CoverageMetrics(MosaicCoverage stats)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        void Add(string label, string value, string? hint = null)
        {
            var metric = new StackPanel { Spacing = 2 };
            metric.Children.Add(new TextBlock
            {
                Text = value,
                Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"],
            });
            metric.Children.Add(new TextBlock
            {
                Text = label, TextWrapping = TextWrapping.Wrap,
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            });
            if (hint is not null) ToolTipService.SetToolTip(metric, hint);
            Grid.SetColumn(metric, grid.ColumnDefinitions.Count);
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.Children.Add(metric);
        }
        Add("Canvas covered", $"{stats.Fill:P1}");
        if (stats.Covered > 0)
        {
            Add("Overlap", $"{stats.Overlap:P1}", "Share of the covered area with two or more inputs");
            Add("Mean depth", $"{stats.MeanDepth:N2}");
            Add("Peak depth", $"{stats.Peak:N0}");
        }
        return grid;
    }
}
