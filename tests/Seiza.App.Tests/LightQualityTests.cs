using Seiza.App.Services;
using Xunit;

namespace Seiza.App.Tests;

public sealed class LightQualityTests
{
    [Theory]
    [InlineData(true, 2)]
    [InlineData(false, 1)]
    public async Task ReviewPreservesOrderAndIsolatesUnreadableLights(bool hasPointing, int expectedPeers)
    {
        Assert.True(LightQualityService.IsAvailable, "The pinned Core must expose both frame quality functions.");
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(dir.FullName, "light.fit");
            string missing = Path.Combine(dir.FullName, "missing.fit");
            CalibrationParityFixtures.WriteFrame(path, 160, 160, (x, y) =>
                (ushort)((x - 80) * (x - 80) + (y - 80) * (y - 80) < 1600 ? 580 : 600),
                extraCards: hasPointing ? ["RA      =                 89.0", "DEC     =                 30.0"] : null);
            var filters = new Dictionary<string, string?> { [path] = "Ha" };
            var rows = await LightQualityService.ReviewAsync([path, missing, path], filters, null, CancellationToken.None);
            Assert.Equal(3, rows.Length);
            Assert.Equal("Review", rows[0].Assessment.Status);
            Assert.Contains("dark_center", rows[0].Assessment.Flags);
            // Repeated filenames alone cannot establish that two frames cover the same sky.
            Assert.Equal(expectedPeers, rows[0].Assessment.Peers);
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
