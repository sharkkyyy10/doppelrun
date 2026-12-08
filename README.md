# Doppelrun

**Your next release, rehearsing live inside production, touching nothing.**

Doppelrun loads the next build of an ASP.NET Core app into a collectible `AssemblyLoadContext` inside the running
production process. After a sampled user has been answered, it replays the same request into the new build, answers
every database query and outgoing HTTP call from the live request's own recording, and diffs both the responses and the
database writes and calls the new build *would have made*. No staging environment, no service mesh, no second
deployment.

**Live site and report viewer:** https://doppelrun.shantpaulchanditala.workers.dev

![The report viewer showing v2's one-cent rounding change on POST /orders](docs/screenshot-report.png)

## What the end-to-end test measured

`tests/Doppelrun.E2E.Tests` hosts ShopApi v1 with Doppelrun, pushes ShopApi v2 through the signed admin endpoint and
sends 300 deterministic requests. v2 has three deliberate changes: totals round half away from zero, orders reserve
stock with a new `UPDATE`, and product listings gain a `currency` field. From `docs/results/e2e.json` and
`site/public/demo/report.json` (16 cores, Linux, .NET 10.0.15). Latency is measured with paired requests: each is sent
mirrored, then at once again with mirroring off, so both see the same machine state; the difference is what Doppelrun
adds to the request path (the CPU that replays use in the background is a separate cost, see the limits):

| | |
|---|---|
| Exchanges compared | 300 of 300, 0 candidate errors |
| Findings | 4 signatures for the 3 changes (the rounding change shows in the response and in the `INSERT`), each one-cent total change exact |
| Masked as noise by the control twin | 2: `servedAt` (served by v1 and v2) and the order's `CreatedAt` |
| Outgoing requests made by the candidate or control twin | 0 (checked with a `DiagnosticListener` on `System.Net.Http`) |
| Primary latency over the 300 requests, p50 / p99, mirrored | 1.106 ms / 5.45 ms |
| The same requests sent again at once with mirroring off, p50 / p99 | 0.986 ms / 3.221 ms |
| Added latency, p50 / p99 (median of 5 rounds of 200 paired requests) | 0.075 ms / 0.933 ms; per-round p99: 1.632, 0.933, 0.517, 1.475, −0.704 ms (CI fails above 25 ms) |
| Candidate replay time, p50 / p95 | 0.62 ms / 2.22 ms |
| Unload verified after | 2 garbage-collection passes |

## Quickstart

```csharp
builder.Services.AddDbContext<ShopDb>(o => o.UseSqlite(connectionString));
builder.Services.AddDoppelrun(o =>
{
    o.SampleRate = 0.05;                                   // share of requests mirrored
    o.AdminKey = builder.Configuration["Doppelrun:AdminKey"];
});                                                        // after AddDbContext
var app = builder.Build();
app.UseDoppelrun();                                        // first in the pipeline
app.MapDoppelrunAdmin();                                   // /_doppelrun/*, HMAC-signed
```

```bash
dotnet publish -c Release -o ./v2
export DOPPELRUN_KEY=...                                   # the admin key; never printed
doppelrun push ./v2 --url https://shop.example.com --key-env DOPPELRUN_KEY --entry ShopApi.dll --label v2.0.0-rc1
doppelrun status --url https://shop.example.com --key-env DOPPELRUN_KEY
doppelrun pull --url https://shop.example.com --key-env DOPPELRUN_KEY --out report.json
doppelrun report report.json --open
```

Packages are not on nuget.org. Build them with `dotnet pack -c Release -o ./packages` (or take the `.nupkg` files
attached to a GitHub release), add the folder as a local feed (`dotnet nuget add source ./packages`), then reference
`Doppelrun.Host` and install the tool with `dotnet tool install -g Doppelrun.Cli --add-source ./packages`.

## How it works

1. **Record.** For a sampled request, the primary's EF Core result sets, outgoing `IHttpClientFactory` calls and
   response are copied onto a tape, and EF Core gets a fresh reader over the copied rows. The exchange is handed to a
   bounded queue only after the response was sent.
2. **Replay.** The candidate runs its real `Program` through `WebApplicationFactory` on an in-memory server inside its
   own collectible context, with its own EF Core and NuGet copies. Its connections never open, its HTTP clients get a
   replay handler, its `TimeProvider` is frozen at the request's start: every answer comes from the tape.
3. **Diff.** Responses are compared as canonical JSON. Database writes and outgoing calls are aligned with a Myers diff
   and compared column by column (`INSERT Orders Total: 8.92 → 8.93`).
4. **Mask noise.** The primary's own build runs as a control twin on the same exchanges, after Diffy; a field on which
   primary and control disagree in three exchanges is masked.
5. **Unload.** A new push unloads the previous candidate and proves its context was collected. A leak blocks further
   loads until restart and lists the types still rooted.

Before any candidate code runs, an IL scan reads every assembly with `System.Reflection.Metadata` and refuses a build
that references `new HttpClient()`, sockets, file writes, `Process.Start`, `Environment.Exit` or direct connection
opens. Analyzers DR001–DR004 ([docs/ANALYZERS.md](docs/ANALYZERS.md)) flag the same patterns at build time. The report
format is in [docs/REPORT_SCHEMA.md](docs/REPORT_SCHEMA.md).

## Prior art

Diffy (Twitter) for the primary/secondary noise baseline; Keploy for recording and replaying HTTP and EF Core traffic as
tests; GitHub Scientist and Scientist.NET for control/candidate experiments in one build; network shadowing (Istio
mirroring, Gloo shadowing); and `WebApplicationFactory`, which Doppelrun reuses to host the candidate. We found no tool
that combines in-process lockstep execution with I/O replay from the primary's recording and intent diffing, but that is
the result of a search, not a claim of being first.

## Honest limits

- Mirroring roughly doubles CPU for sampled requests, three times with the control twin on.
- Statics in shared framework assemblies are shared between the app and its candidates.
- Only EF Core relational and `IHttpClientFactory` I/O is replayed in v1.
- A candidate whose query SQL differs from the primary's gets no recorded rows (reported as `unrecorded` and `skipped`).
- Startup work in a candidate runs without a tape: reads are empty and writes are dropped.
- The SQLite driver is shared with candidates; isolated, it kept candidate contexts alive in our heap dumps.
- Providers that refuse a connection that was never opened are out of scope; the tests use SQLite.

Every difference from the build plan is listed with its reason in [docs/DEVIATIONS.md](docs/DEVIATIONS.md).

## Privacy

Tapes, responses and reports stay inside your process; nothing is sent anywhere. Reports include example request and
response bodies truncated to 2 kB, so treat them like logs. The site has no analytics and loads nothing from third
parties; a report opened in its viewer is read in the browser and never uploaded.

## Development

```bash
bash scripts/setup.sh      # .NET tools and packages, site dependencies, Playwright Chromium
bash scripts/check.sh      # format, build (warnings are errors), tests incl. end-to-end, pack, site, deploy dry run
DOPPELRUN_WRITE_DEMO=1 dotnet test tests/Doppelrun.E2E.Tests -c Release   # regenerate the demo report and results
```

See [CONTRIBUTING.md](CONTRIBUTING.md) and [SECURITY.md](SECURITY.md). MIT licensed.
