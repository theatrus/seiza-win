using Seiza.App.Models;

namespace Seiza.App.Services;

internal static class ImageRenderService
{
    private static readonly ImageRenderGate RenderGate = new();

    public static async Task<RenderedImageData> RenderAsync(
        string path,
        FitsImageProcessingConfiguration? processing = null,
        uint maxDimension = 0,
        ProcessingRegion? region = null,
        IProgress<RestorationProgress>? progress = null,
        bool thumbnail = false,
        CancellationToken cancellationToken = default)
    {
        await RenderGate.WaitAsync(cancellationToken, thumbnail);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            string sourcePath = path;
            IReadOnlyList<string> notes = [];
            // SeizaCore resolves color policy on the worker. Only AI changes
            // the render path, so only it also needs the original file's policy.
            if (processing?.Ai is { } ai)
            {
                processing = await Task.Run(() => ColorWorkflowService.ProcessingFor(sourcePath, processing),
                    cancellationToken).ConfigureAwait(false);
                (path, _, notes) = await AiProcessingService.PrepareAsync(path, ai, region, progress, cancellationToken).ConfigureAwait(false);
            }
            RenderedImageData rendered = await Task.Run(() =>
                SeizaCore.Render(path, maxDimension, processing), cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return processing?.Ai is null ? rendered : rendered with
            { AiNotes = notes, Metadata = rendered.Metadata with { Format = Path.GetExtension(sourcePath).Equals(".xisf", StringComparison.OrdinalIgnoreCase) ? "XISF" : "FITS" } };
        }
        finally
        {
            RenderGate.Release();
        }
    }

    public static async Task<RenderedImage16Data> Render16Async(
        string path,
        FitsImageProcessingConfiguration? processing = null,
        CancellationToken cancellationToken = default)
    {
        await RenderGate.WaitAsync(cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            string sourcePath = path;
            processing = ColorWorkflowService.ProcessingFor(path, processing ?? ColorWorkflowService.InitialProcessingFor(path));
            if (processing.Ai is { } ai)
                path = (await AiProcessingService.PrepareAsync(path, ai, null, null, cancellationToken).ConfigureAwait(false)).Path;
            RenderedImage16Data rendered = await Task.Run(() =>
                SeizaCore.Render16(path, processing));
            cancellationToken.ThrowIfCancellationRequested();
            return processing.Ai is null ? rendered : rendered with
            { Metadata = rendered.Metadata with { Format = Path.GetExtension(sourcePath).Equals(".xisf", StringComparison.OrdinalIgnoreCase) ? "XISF" : "FITS" } };
        }
        finally
        {
            RenderGate.Release();
        }
    }

    /// <summary>Saves full-size linear files before background correction and stretch.
    /// One output goes to the destination file, several to a new folder inside the destination.</summary>
    internal static async Task<IReadOnlyList<string>> SaveLinearAiAsync(string path, string destination, AiProcessingStack ai,
        IReadOnlyCollection<AiFileLayer> outputs, IProgress<RestorationProgress> progress, CancellationToken token)
    {
        var request = ai.Exporting(outputs);
        if (outputs.Count == 1 && StackSourceIdentity.RefersToSameFile(path, destination))
            throw new IOException("Choose a separate destination for the processed image.");
        await RenderGate.WaitAsync(token);
        try
        {
            var image = await AiProcessingService.PrepareAsync(path, request, null, progress, token).ConfigureAwait(false);
            progress.Report(new("Saving linear FITS…"));
            return await Task.Run<IReadOnlyList<string>>(() =>
            {
                if (outputs.Count > 1) return image.SaveOutputs(outputs, path, destination, token);
                image.Save(path, destination, token);
                return [destination];
            }, token).ConfigureAwait(false);
        }
        finally { RenderGate.Release(); }
    }
}
