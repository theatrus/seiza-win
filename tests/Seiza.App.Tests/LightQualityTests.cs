using Seiza.App.Services;
using Xunit;

namespace Seiza.App.Tests;

public sealed class LightQualityFactAttribute : FactAttribute
{
    public LightQualityFactAttribute()
    {
        if (!LightQualityService.IsAvailable)
            Skip = "Requires the light-quality exports in Seiza Core.";
    }
}

public sealed class LightQualityTests
{
    [LightQualityFact]
    public async Task ReviewPreservesOrderAndIsolatesUnreadableLights()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(dir.FullName, "light.fit");
            string missing = Path.Combine(dir.FullName, "missing.fit");
            CalibrationParityFixtures.WriteFrame(path, 160, 160, (x, y) =>
                (ushort)((x - 80) * (x - 80) + (y - 80) * (y - 80) < 1600 ? 580 : 600));
            var filters = new Dictionary<string, string?> { [path] = "Ha" };
            var rows = await LightQualityService.ReviewAsync([path, missing, path], filters, null, CancellationToken.None);
            Assert.Equal(3, rows.Length);
            Assert.Equal("Review", rows[0].Assessment.Status);
            Assert.Contains("dark_center", rows[0].Assessment.Flags);
            Assert.Equal(2, rows[0].Assessment.Peers);
            Assert.Equal(missing, rows[1].Path);
            Assert.Equal("Unscored", rows[1].Assessment.Status);
            Assert.Null(rows[1].Stars);
            Assert.Equal(path, rows[2].Path);
            Assert.Equal(20, rows[2].CenterDrop);
            Assert.True(File.Exists(path));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task CancelledReviewDoesNotOpenFiles()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            LightQualityService.ReviewAsync(["missing.fit"], new Dictionary<string, string?>(), null, cancellation.Token));
    }
}
