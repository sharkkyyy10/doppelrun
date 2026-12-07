using System.Diagnostics;
using System.Reflection;
using Doppelrun.Contracts;

namespace Doppelrun.Host.Candidate;

/// <summary>
/// Places <c>Doppelrun.Twin</c> and its private dependencies next to a candidate. Twin and Core must be byte-identical to
/// the host's own copies; the load is refused otherwise.
/// </summary>
internal static class TwinBundle
{
    /// <summary>Files that must match the host exactly.</summary>
    public static readonly string[] Exact = ["Doppelrun.Twin.dll", "Doppelrun.Core.dll"];

    /// <summary>Dependencies copied only when the candidate does not have them.</summary>
    public static readonly string[] IfMissing =
    [
        "Microsoft.AspNetCore.Mvc.Testing.dll",
        "Microsoft.AspNetCore.TestHost.dll",
        "Microsoft.Extensions.DependencyModel.dll",
        "Microsoft.Extensions.TimeProvider.Testing.dll",
    ];

    /// <summary>Directory holding the host's copy of the bundle (next to Doppelrun.Host.dll).</summary>
    public static string SourceDirectory { get; } = Path.GetDirectoryName(typeof(TwinBundle).Assembly.Location) ?? AppContext.BaseDirectory;

    /// <summary>Copies the bundle into <paramref name="candidateDirectory"/> and checks the Twin version.</summary>
    public static void Ensure(string candidateDirectory)
    {
        foreach (var file in Exact)
        {
            var source = Path.Combine(SourceDirectory, file);
            var target = Path.Combine(candidateDirectory, file);
            if (!File.Exists(source))
            {
                throw new CandidateLoadException("twin_version_mismatch", $"{file} is missing next to Doppelrun.Host.dll");
            }

            if (!File.Exists(target) || !SameBytes(source, target))
            {
                File.Copy(source, target, overwrite: true);
            }
        }

        foreach (var file in IfMissing)
        {
            var source = Path.Combine(SourceDirectory, file);
            var target = Path.Combine(candidateDirectory, file);
            if (!File.Exists(target) && File.Exists(source))
            {
                File.Copy(source, target);
            }
        }

        var hostVersion = Version(typeof(TwinBundle).Assembly.Location);
        var twinVersion = Version(Path.Combine(candidateDirectory, "Doppelrun.Twin.dll"));
        if (!string.Equals(hostVersion, twinVersion, StringComparison.Ordinal))
        {
            throw new CandidateLoadException("twin_version_mismatch", $"Doppelrun.Twin {twinVersion} does not match Doppelrun.Host {hostVersion}");
        }
    }

    private static string Version(string path) =>
        FileVersionInfo.GetVersionInfo(path).ProductVersion ?? AssemblyName.GetAssemblyName(path).Version?.ToString() ?? "?";

    private static bool SameBytes(string a, string b)
    {
        var fa = new FileInfo(a);
        var fb = new FileInfo(b);
        return fa.Length == fb.Length && File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b));
    }
}
