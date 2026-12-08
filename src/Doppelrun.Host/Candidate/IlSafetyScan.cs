using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace Doppelrun.Host.Candidate;

/// <summary>What a scan finding means.</summary>
public enum ScanKind
{
    /// <summary>I/O that bypasses dependency injection, which replay cannot intercept.</summary>
    Io,

    /// <summary>Non-determinism (clock, random, new ids): not a blocker, but a source of diff noise.</summary>
    Noise,
}

/// <summary>One member reference found by the scan.</summary>
/// <param name="Assembly">Simple name of the assembly that references it.</param>
/// <param name="Kind">I/O or noise.</param>
/// <param name="Member">The referenced member, as <c>Namespace.Type::Member</c>.</param>
/// <param name="Allowed">True when the assembly is on the allow-list.</param>
public sealed record ScanFinding(string Assembly, ScanKind Kind, string Member, bool Allowed)
{
    /// <inheritdoc />
    public override string ToString() => $"{Kind.ToString().ToLowerInvariant()}{(Allowed ? " (allowed)" : string.Empty)}: {Assembly} references {Member}";
}

/// <summary>Result of scanning a candidate directory.</summary>
/// <param name="Findings">All findings, sorted.</param>
/// <param name="AssembliesScanned">Managed assemblies read.</param>
public sealed record ScanResult(IReadOnlyList<ScanFinding> Findings, int AssembliesScanned)
{
    /// <summary>True when an I/O finding exists outside allow-listed assemblies.</summary>
    public bool HasUnsafeIo => Findings.Any(f => f.Kind == ScanKind.Io && !f.Allowed);
}

/// <summary>
/// Reads every assembly of a candidate with <see cref="System.Reflection.Metadata"/>, without loading it, and reports
/// member references to I/O that dependency injection cannot reroute and to sources of non-determinism.
/// </summary>
public static class IlSafetyScan
{
    /// <summary>Assemblies whose findings are expected: data providers replaced by interceptors, test hosting, Doppelrun itself.</summary>
    public static IReadOnlyList<string> DefaultAllowList { get; } =
    [
        "Doppelrun.*", "Microsoft.EntityFrameworkCore*", "Microsoft.Data.Sqlite", "SQLitePCLRaw.*", "Microsoft.AspNetCore.*",
        "Microsoft.Extensions.*", "Npgsql*", "Microsoft.Data.SqlClient", "MySqlConnector", "Pomelo.*",
    ];

    private static readonly string[] FileWrites =
    [
        "WriteAllText", "WriteAllTextAsync", "WriteAllBytes", "WriteAllBytesAsync", "WriteAllLines", "WriteAllLinesAsync",
        "AppendAllText", "AppendAllTextAsync", "AppendAllLines", "AppendAllLinesAsync", "AppendText", "Create", "CreateText",
        "Delete", "Move", "Copy", "Replace", "OpenWrite", "Open", "SetAttributes", "Encrypt", "Decrypt",
    ];

    /// <summary>Scans the managed assemblies in <paramref name="directory"/>.</summary>
    public static ScanResult Scan(string directory, IEnumerable<string>? extraAllowList = null)
    {
        var allow = DefaultAllowList.Concat(extraAllowList ?? []).ToList();
        var findings = new List<ScanFinding>();
        var scanned = 0;
        foreach (var path in Directory.EnumerateFiles(directory, "*.dll", SearchOption.TopDirectoryOnly).Order(StringComparer.Ordinal))
        {
            using var stream = File.OpenRead(path);
            using var pe = new PEReader(stream);
            if (!pe.HasMetadata)
            {
                continue;
            }

            var reader = pe.GetMetadataReader();
            if (!reader.IsAssembly)
            {
                continue;
            }

            scanned++;
            var name = reader.GetString(reader.GetAssemblyDefinition().Name);
            var allowed = CandidateLoadContext.Matches(name, allow);
            foreach (var handle in reader.MemberReferences)
            {
                var member = reader.GetMemberReference(handle);
                var type = ParentType(reader, member.Parent);
                if (type is null)
                {
                    continue;
                }

                var memberName = reader.GetString(member.Name);
                if (Classify(type, memberName) is { } kind)
                {
                    findings.Add(new ScanFinding(name, kind, $"{type}::{memberName}", allowed));
                }
            }
        }

        var distinct = findings.Distinct()
            .OrderBy(f => f.Allowed)
            .ThenBy(f => f.Kind)
            .ThenBy(f => f.Assembly, StringComparer.Ordinal)
            .ThenBy(f => f.Member, StringComparer.Ordinal)
            .ToList();
        return new ScanResult(distinct, scanned);
    }

    /// <summary>Classifies a referenced member, or returns <c>null</c> when it is harmless.</summary>
    public static ScanKind? Classify(string type, string member)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type switch
        {
            "System.Net.Http.HttpClient" when member == ".ctor" => ScanKind.Io,
            _ when type.StartsWith("System.Net.Sockets.", StringComparison.Ordinal) => ScanKind.Io,
            "System.IO.File" when FileWrites.Contains(member) => ScanKind.Io,
            "System.IO.FileStream" when member == ".ctor" => ScanKind.Io,
            "System.Diagnostics.Process" when member == "Start" => ScanKind.Io,
            "System.Environment" when member == "Exit" => ScanKind.Io,
            _ when member is "Open" or "OpenAsync" && (type == "System.Data.Common.DbConnection" || type.EndsWith("Connection", StringComparison.Ordinal)) => ScanKind.Io,
            "System.Random" when member == ".ctor" => ScanKind.Noise,
            "System.DateTime" or "System.DateTimeOffset" when member is "get_Now" or "get_UtcNow" => ScanKind.Noise,
            "System.Guid" when member is "NewGuid" or "CreateVersion7" => ScanKind.Noise,
            _ => null,
        };
    }

    private static string? ParentType(MetadataReader reader, EntityHandle parent)
    {
        switch (parent.Kind)
        {
            case HandleKind.TypeReference:
                var tr = reader.GetTypeReference((TypeReferenceHandle)parent);
                var ns = reader.GetString(tr.Namespace);
                var name = reader.GetString(tr.Name);
                if (tr.ResolutionScope.Kind == HandleKind.TypeReference)
                {
                    return ParentType(reader, tr.ResolutionScope) + "+" + name;
                }

                return ns.Length == 0 ? name : ns + "." + name;
            case HandleKind.TypeSpecification:
                var spec = reader.GetTypeSpecification((TypeSpecificationHandle)parent);
                var blob = reader.GetBlobReader(spec.Signature);
                if (blob.ReadSignatureTypeCode() == SignatureTypeCode.GenericTypeInstance)
                {
                    blob.ReadSignatureTypeCode();
                    return ParentType(reader, blob.ReadTypeHandle());
                }

                return null;
            default:
                return null;
        }
    }
}
