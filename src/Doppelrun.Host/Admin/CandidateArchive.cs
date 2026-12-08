using System.IO.Compression;
using System.Text.Json;
using Doppelrun.Contracts;

namespace Doppelrun.Host.Admin;

/// <summary>The <c>doppelrun.json</c> manifest at the root of an uploaded candidate.</summary>
/// <param name="Entry">Entry assembly file name, for example <c>ShopApi.dll</c>.</param>
/// <param name="Label">Human label, for example <c>v2.0.0-rc1</c>.</param>
public sealed record CandidateManifest(string Entry, string Label);

/// <summary>Unpacks uploaded candidate zips safely.</summary>
internal static class CandidateArchive
{
    public const int MaxEntries = 5_000;
    public const long MaxUnpackedBytes = 200L * 1024 * 1024;
    public const string ManifestName = "doppelrun.json";

    /// <summary>
    /// Extracts <paramref name="zip"/> into <paramref name="target"/> (replacing it) and reads the manifest. Rejects
    /// paths that escape the target, archives with more than 5,000 entries, and more than 200 MiB unpacked
    /// (counted while extracting, not trusted from the headers).
    /// </summary>
    public static CandidateManifest Extract(Stream zip, string target)
    {
        try
        {
            return ExtractCore(zip, target);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException)
        {
            TryDelete(target);
            throw new CandidateLoadException("archive_rejected", $"the archive could not be unpacked: {e.Message}");
        }
        catch (CandidateLoadException)
        {
            TryDelete(target);
            throw;
        }
    }

    /// <summary>Deletes a directory if it exists, ignoring failures.</summary>
    public static void TryDelete(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Best effort: a leftover staging directory only costs disk space.
        }
    }

    private static CandidateManifest ExtractCore(Stream zip, string target)
    {
        using var archive = new ZipArchive(zip, ZipArchiveMode.Read, leaveOpen: true);
        if (archive.Entries.Count > MaxEntries)
        {
            throw new CandidateLoadException("archive_rejected", $"the archive has {archive.Entries.Count} entries; at most {MaxEntries} are allowed");
        }

        if (Directory.Exists(target))
        {
            Directory.Delete(target, recursive: true);
        }

        Directory.CreateDirectory(target);
        var root = Path.GetFullPath(target) + Path.DirectorySeparatorChar;
        long total = 0;
        var buffer = new byte[81920];
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (name.Trim('/').Length == 0)
            {
                throw new CandidateLoadException("archive_rejected", "the archive contains an entry with an empty name");
            }

            var destination = Path.GetFullPath(Path.Combine(root, name));
            if (Path.IsPathRooted(name) || !destination.StartsWith(root, StringComparison.Ordinal))
            {
                throw new CandidateLoadException("archive_rejected", $"entry '{entry.FullName}' would be written outside the candidate directory");
            }

            if (name.EndsWith('/'))
            {
                Directory.CreateDirectory(destination);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            using var input = entry.Open();
            using var output = File.Create(destination);
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                total += read;
                if (total > MaxUnpackedBytes)
                {
                    throw new CandidateLoadException("archive_rejected", $"the archive unpacks to more than {MaxUnpackedBytes / (1024 * 1024)} MiB");
                }

                output.Write(buffer, 0, read);
            }
        }

        var manifestPath = Path.Combine(target, ManifestName);
        if (!File.Exists(manifestPath))
        {
            throw new CandidateLoadException("archive_rejected", $"{ManifestName} is missing at the root of the archive");
        }

        return ReadManifest(File.ReadAllText(manifestPath));
    }

    /// <summary>Parses and validates a manifest.</summary>
    public static CandidateManifest ReadManifest(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var entry = doc.RootElement.TryGetProperty("entry", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
            var label = doc.RootElement.TryGetProperty("label", out var l) && l.ValueKind == JsonValueKind.String ? l.GetString() : null;
            if (string.IsNullOrWhiteSpace(entry) || string.IsNullOrWhiteSpace(label) || label.Length > 100)
            {
                throw new CandidateLoadException("archive_rejected", $"{ManifestName} needs string fields \"entry\" and \"label\" (label at most 100 characters)");
            }

            return new CandidateManifest(entry, label);
        }
        catch (JsonException e)
        {
            throw new CandidateLoadException("archive_rejected", $"{ManifestName} is not valid JSON: {e.Message}");
        }
    }
}
