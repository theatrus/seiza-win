using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Seiza.App.Models;

namespace Seiza.App.Services;

/// <summary>Full-image results only, serialized by the model store gate. Each reader gets its own
/// working copy, so pruning the disk cache never invalidates a preview or an in-flight save.</summary>
internal sealed class AiFileResultCache(string root, long budget = 4L << 30, int capacity = 12)
{
    internal static string Digest(string path, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var input = File.OpenRead(path);
        byte[] buffer = new byte[1024 * 1024];
        int read;
        while ((read = input.Read(buffer)) != 0)
        {
            token.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, read);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    internal static string Key(string sourceDigest, string extension, AiFileToolSettings settings,
        string card, string outputVersion, string backend, nuint tile, string dependencies)
    {
        var key = new JsonArray("v1", sourceDigest, extension.ToLowerInvariant(), settings.ModelName,
            settings.Request(string.Empty), settings.Backend, card, outputVersion, backend, (long)tile, dependencies);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key.ToJsonString())));
    }

    internal static string Dependencies(string runtime, CatalogStatus? catalog)
    {
        var files = new JsonArray();
        foreach (string? path in new[] { runtime, catalog?.StarCatalog.Path, catalog?.Objects.Path })
        {
            if (path is null) { files.Add((JsonNode?)null); continue; }
            var file = new FileInfo(path);
            files.Add(new JsonArray(file.FullName, file.Exists ? file.Length : -1,
                file.LastWriteTimeUtc.Ticks, WindowsFileIdentity.TryGet(path)));
        }
        return files.ToJsonString();
    }

    internal AiFileModelResult? Read(string key, AiFileToolSettings settings, CancellationToken token)
    {
        string folder = Path.Combine(root, key);
        if (!Directory.Exists(folder)) return null;
        var result = new AiFileModelResult(settings);
        bool complete = false;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder, "manifest.json")));
            JsonElement manifest = doc.RootElement;
            foreach (var layer in result.Layers)
            {
                token.ThrowIfCancellationRequested();
                string name = AiFileToolSettings.FileName(layer);
                string target = result.PathFor(layer);
                File.Copy(Path.Combine(folder, name), target);
                if (Digest(target, token) != manifest.GetProperty(name).GetString()) return null;
            }
            result.Notes = manifest.GetProperty("notes").EnumerateArray().Select(note => note.GetString()!).ToArray();
            Directory.SetLastWriteTimeUtc(folder, DateTime.UtcNow);
            complete = true;
            return result;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            JsonException or InvalidOperationException or KeyNotFoundException) { return null; }
        finally
        {
            if (!complete) result.Dispose();
        }
    }

    internal void Store(string key, AiFileModelResult result, CancellationToken token)
    {
        string staging = Path.Combine(root, $".pending-{Guid.NewGuid():N}");
        try
        {
            if (result.Layers.Sum(layer => new FileInfo(result.PathFor(layer)).Length) > budget) return;
            Directory.CreateDirectory(staging);
            var notes = new JsonArray();
            foreach (string note in result.Notes) notes.Add(note);
            var manifest = new JsonObject { ["notes"] = notes };
            foreach (var layer in result.Layers)
            {
                token.ThrowIfCancellationRequested();
                string name = AiFileToolSettings.FileName(layer);
                string target = Path.Combine(staging, name);
                File.Copy(result.PathFor(layer), target);
                manifest[name] = Digest(target, token);
            }
            File.WriteAllText(Path.Combine(staging, "manifest.json"), manifest.ToJsonString());
            token.ThrowIfCancellationRequested();
            string destination = Path.Combine(root, key);
            RestorationService.DeleteStagingDirectory(destination);
            Directory.Move(staging, destination);
            Trim();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A full or unavailable cache must not discard a completed run.
        }
        finally { RestorationService.DeleteStagingDirectory(staging); }
    }

    private void Trim()
    {
        long remaining = budget;
        int slots = capacity;
        foreach (var entry in new DirectoryInfo(root).EnumerateDirectories().OrderByDescending(item => item.LastWriteTimeUtc))
        {
            if (entry.Name.StartsWith(".pending-", StringComparison.Ordinal))
            {
                if (entry.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1)) RestorationService.DeleteStagingDirectory(entry.FullName);
                continue;
            }
            if (entry.Name.Length != 64 || !entry.Name.All(char.IsAsciiHexDigit)) continue;
            long bytes = entry.EnumerateFiles().Sum(file => file.Length);
            if (slots == 0 || bytes > remaining) RestorationService.DeleteStagingDirectory(entry.FullName);
            else { remaining -= bytes; slots--; }
        }
    }
}
