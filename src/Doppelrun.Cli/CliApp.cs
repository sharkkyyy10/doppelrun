using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Doppelrun.Core;
using Doppelrun.Core.Admin;
using Doppelrun.Core.Report;

namespace Doppelrun.Cli;

/// <summary>The <c>doppelrun</c> command line: push, status, pull and report.</summary>
internal sealed class CliApp(TextWriter stdout, TextWriter stderr, HttpMessageHandler? handler = null, Func<string, string?>? environment = null)
{
    public const string Usage = """
        usage:
          doppelrun push <publish-dir> --url <app-url> --key-env <VAR> --entry <App.dll> --label <label>
          doppelrun status --url <app-url> --key-env <VAR>
          doppelrun pull --url <app-url> --key-env <VAR> --out <report.json> [--since <iso-instant>]
          doppelrun report <report.json> [--open]
        """;

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
    private static readonly DateTimeOffset ZipStamp = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private readonly Func<string, string?> _environment = environment ?? Environment.GetEnvironmentVariable;

    public async Task<int> RunAsync(string[] args, CancellationToken cancellationToken)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            await stdout.WriteLineAsync(Usage).ConfigureAwait(false);
            return args.Length == 0 ? 2 : 0;
        }

        Arguments parsed;
        try
        {
            parsed = Arguments.Parse(args.Skip(1));
        }
        catch (ArgumentException e)
        {
            return await FailAsync(2, e.Message).ConfigureAwait(false);
        }

        try
        {
            return args[0] switch
            {
                "push" => await PushAsync(parsed, cancellationToken).ConfigureAwait(false),
                "status" => await StatusAsync(parsed, cancellationToken).ConfigureAwait(false),
                "pull" => await PullAsync(parsed, cancellationToken).ConfigureAwait(false),
                "report" => await ReportAsync(parsed, cancellationToken).ConfigureAwait(false),
                _ => await FailAsync(2, $"unknown command: {args[0]}\n{Usage}").ConfigureAwait(false),
            };
        }
        catch (UsageException e)
        {
            return await FailAsync(2, e.Message).ConfigureAwait(false);
        }
        catch (HttpRequestException e)
        {
            return await FailAsync(1, $"request failed: {e.Message}").ConfigureAwait(false);
        }
    }

    /// <summary>Zips a publish directory with sorted entries and fixed time stamps, plus <c>doppelrun.json</c>.</summary>
    public static byte[] Zip(string directory, string entry, string label)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                var relative = Path.GetRelativePath(directory, file).Replace('\\', '/');
                if (relative == "doppelrun.json")
                {
                    continue;
                }

                var zipEntry = zip.CreateEntry(relative, CompressionLevel.Optimal);
                zipEntry.LastWriteTime = ZipStamp;
                using var target = zipEntry.Open();
                using var source = File.OpenRead(file);
                source.CopyTo(target);
            }

            var manifest = zip.CreateEntry("doppelrun.json");
            manifest.LastWriteTime = ZipStamp;
            using var writer = new StreamWriter(manifest.Open(), new UTF8Encoding(false));
            writer.Write(JsonSerializer.Serialize(new { entry, label }));
        }

        return stream.ToArray();
    }

    private async Task<int> PushAsync(Arguments a, CancellationToken ct)
    {
        var directory = a.Positional(0, "publish directory");
        if (!Directory.Exists(directory))
        {
            throw new UsageException($"no such directory: {directory}");
        }

        var entry = a.Required("entry");
        var label = a.Required("label");
        if (!File.Exists(Path.Combine(directory, entry)))
        {
            throw new UsageException($"{entry} is not in {directory}");
        }

        var body = Zip(directory, entry, label);
        await stdout.WriteLineAsync($"pushing {label}: {body.Length / 1024.0:0.0} KiB, sha256 {Hashing.Sha256Hex(body)[..12]}").ConfigureAwait(false);
        var (status, text) = await SendAsync(a, HttpMethod.Put, "/_doppelrun/candidate", body, ct).ConfigureAwait(false);
        await stdout.WriteLineAsync(Pretty(text)).ConfigureAwait(false);
        return status == HttpStatusCode.OK ? 0 : 1;
    }

    private async Task<int> StatusAsync(Arguments a, CancellationToken ct)
    {
        var (status, text) = await SendAsync(a, HttpMethod.Get, "/_doppelrun/status", [], ct).ConfigureAwait(false);
        await stdout.WriteLineAsync(Pretty(text)).ConfigureAwait(false);
        return status == HttpStatusCode.OK ? 0 : 1;
    }

    private async Task<int> PullAsync(Arguments a, CancellationToken ct)
    {
        var output = a.Required("out");
        var path = "/_doppelrun/report" + (a.Optional("since") is { } since ? "?since=" + Uri.EscapeDataString(since) : string.Empty);
        var (status, text) = await SendAsync(a, HttpMethod.Get, path, [], ct).ConfigureAwait(false);
        if (status != HttpStatusCode.OK)
        {
            return await FailAsync(1, Pretty(text)).ConfigureAwait(false);
        }

        if (ReportValidator.Validate(text) is { Count: > 0 } errors)
        {
            return await FailAsync(1, "the server returned an invalid report:\n  " + string.Join("\n  ", errors)).ConfigureAwait(false);
        }

        await File.WriteAllTextAsync(output, text, ct).ConfigureAwait(false);
        await stdout.WriteLineAsync($"wrote {output}").ConfigureAwait(false);
        return 0;
    }

    private async Task<int> ReportAsync(Arguments a, CancellationToken ct)
    {
        var file = a.Positional(0, "report file");
        if (!File.Exists(file))
        {
            throw new UsageException($"no such file: {file}");
        }

        var json = await File.ReadAllTextAsync(file, ct).ConfigureAwait(false);
        if (ReportValidator.Validate(json) is { Count: > 0 } errors)
        {
            return await FailAsync(1, $"{file} is not a valid Doppelrun report:\n  " + string.Join("\n  ", errors)).ConfigureAwait(false);
        }

        var report = ReportJson.Deserialize(json);
        await stdout.WriteLineAsync(Summary.Render(report)).ConfigureAwait(false);
        if (a.Flag("open"))
        {
            await Viewer.ServeAsync(json, stdout, ct).ConfigureAwait(false);
        }

        return 0;
    }

    private async Task<(HttpStatusCode Status, string Body)> SendAsync(Arguments a, HttpMethod method, string path, byte[] body, CancellationToken ct)
    {
        var url = a.Required("url").TrimEnd('/');
        if (!Uri.TryCreate(url, UriKind.Absolute, out var baseUri) || baseUri.Scheme is not ("http" or "https"))
        {
            throw new UsageException($"--url must be an absolute http(s) URL, got '{url}'");
        }

        var keyVariable = a.Required("key-env");
        var key = _environment(keyVariable);
        if (string.IsNullOrEmpty(key))
        {
            throw new UsageException($"environment variable {keyVariable} is not set (it must hold the admin key)");
        }

        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var fullPath = baseUri.AbsolutePath.TrimEnd('/') + path;
        using var request = new HttpRequestMessage(method, new Uri(baseUri, fullPath));
        if (body.Length > 0)
        {
            request.Content = new ByteArrayContent(body);
            request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/zip");
        }

        request.Headers.Add(AdminSignature.TimestampHeader, timestamp.ToString(CultureInfo.InvariantCulture));
        request.Headers.Add(AdminSignature.SignatureHeader, AdminSignature.Sign(key, method.Method, fullPath, Hashing.Sha256Hex(body), timestamp));
        using var client = handler is null ? new HttpClient { Timeout = TimeSpan.FromMinutes(5) } : new HttpClient(handler, disposeHandler: false);
        using var response = await client.SendAsync(request, ct).ConfigureAwait(false);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
    }

    private static string Pretty(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return JsonSerializer.Serialize(doc.RootElement, Indented);
        }
        catch (JsonException)
        {
            return json;
        }
    }

    private async Task<int> FailAsync(int code, string message)
    {
        await stderr.WriteLineAsync(message).ConfigureAwait(false);
        return code;
    }

    private sealed class UsageException(string message) : Exception(message);

    private sealed class Arguments
    {
        private readonly List<string> _positional = [];
        private readonly Dictionary<string, string?> _named = new(StringComparer.Ordinal);

        public static Arguments Parse(IEnumerable<string> args)
        {
            var result = new Arguments();
            var list = args.ToList();
            for (var i = 0; i < list.Count; i++)
            {
                if (list[i].StartsWith("--", StringComparison.Ordinal))
                {
                    var name = list[i][2..];
                    if (name == "open")
                    {
                        result._named[name] = null;
                    }
                    else if (i + 1 < list.Count && !list[i + 1].StartsWith("--", StringComparison.Ordinal))
                    {
                        result._named[name] = list[++i];
                    }
                    else
                    {
                        throw new ArgumentException($"--{name} needs a value");
                    }
                }
                else
                {
                    result._positional.Add(list[i]);
                }
            }

            return result;
        }

        public string Positional(int index, string what) =>
            index < _positional.Count ? _positional[index] : throw new UsageException($"missing {what}\n{Usage}");

        public string Required(string name) =>
            _named.TryGetValue(name, out var v) && !string.IsNullOrEmpty(v) ? v : throw new UsageException($"missing --{name}\n{Usage}");

        public string? Optional(string name) => _named.TryGetValue(name, out var v) ? v : null;

        public bool Flag(string name) => _named.ContainsKey(name);
    }
}

/// <summary>Terminal rendering of a report.</summary>
internal static class Summary
{
    public static string Render(Contracts.Report r)
    {
        var sb = new StringBuilder();
        var real = r.Findings.Where(f => !f.Noisy).ToList();
        sb.AppendLine(CultureInfo.InvariantCulture, $"candidate {r.Candidate.Label}: {r.Exchanges} exchanges compared, {r.Stats.CandidateErrors} candidate errors");
        sb.AppendLine(CultureInfo.InvariantCulture, $"{real.Count} findings, {r.Findings.Count - real.Count} noisy, {r.Noise.Count} noise masks");
        foreach (var group in real.GroupBy(f => f.Endpoint, StringComparer.Ordinal))
        {
            sb.AppendLine().AppendLine(group.Key);
            foreach (var f in group)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"  {f.Count,5} × {f.Signature}");
                foreach (var c in f.Examples.FirstOrDefault()?.Changes.Take(3) ?? [])
                {
                    sb.AppendLine(CultureInfo.InvariantCulture, $"          {c.Field}: {c.Primary ?? "∅"} → {c.Candidate ?? "∅"}");
                }
            }
        }

        if (r.Noise.Count > 0)
        {
            sb.AppendLine().AppendLine("masked as noise:");
            foreach (var m in r.Noise)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"  {m.Endpoint} {m.Path} ({m.Observations} exchanges)");
            }
        }

        return sb.ToString().TrimEnd();
    }
}

/// <summary>Serves the bundled report viewer and the report on 127.0.0.1 until cancelled.</summary>
internal static class Viewer
{
    public static async Task ServeAsync(string reportJson, TextWriter stdout, CancellationToken ct)
    {
        var html = Html();
        var port = FreePort();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        var url = $"http://127.0.0.1:{port}/";
        await stdout.WriteLineAsync($"viewer: {url} (Ctrl+C to stop)").ConfigureAwait(false);
        Open(url);
        using var registration = ct.Register(listener.Stop);
        while (!ct.IsCancellationRequested)
        {
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException)
            {
                break;
            }

            var (type, body) = context.Request.Url?.AbsolutePath == "/report.json"
                ? ("application/json", reportJson)
                : ("text/html; charset=utf-8", html);
            var bytes = Encoding.UTF8.GetBytes(body);
            context.Response.ContentType = type;
            context.Response.Headers["Content-Security-Policy"] = "default-src 'self'; style-src 'self' 'unsafe-inline'; script-src 'self' 'unsafe-inline'; connect-src 'self'";
            await context.Response.OutputStream.WriteAsync(bytes, ct).ConfigureAwait(false);
            context.Response.Close();
        }
    }

    internal static string Html()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Doppelrun.Cli.viewer.html")
            ?? throw new InvalidOperationException("viewer resource missing");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static int FreePort()
    {
        var socket = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        var port = ((IPEndPoint)socket.LocalEndpoint).Port;
        socket.Stop();
        return port;
    }

    private static void Open(string url)
    {
        try
        {
            var opener = OperatingSystem.IsWindows() ? "explorer" : OperatingSystem.IsMacOS() ? "open" : "xdg-open";
            using var _ = Process.Start(new ProcessStartInfo(opener, url) { UseShellExecute = false });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // No browser launcher on this machine: the URL is printed above.
        }
    }
}
