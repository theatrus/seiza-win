namespace Seiza.App.Models;

public enum CatalogSetupPreset : uint
{
    GaiaDr4 = 0,
    GaiaDr4G17 = 6,
    GaiaDr4Solver = 7,
    GaiaDr4SolverG20 = 8,
    GaiaDr3Standard = 5,
    GaiaDr3Deep = 1,
    GaiaDr3All = 2,
}

public sealed class CatalogSetupProgress
{
    public required string Phase { get; init; }

    public required string Message { get; init; }

    public string? FileName { get; init; }

    public int FilesCompleted { get; init; }

    public int FilesTotal { get; init; }

    public ulong? BytesCompleted { get; init; }

    public ulong? BytesTotal { get; init; }

    public ulong? WrittenBytes { get; init; }
}
