# Deviations from the build plan

Every place where this repository differs from `docs/BUILD_PLAN.md`, and why.

| Area | Plan | What was done | Why |
|---|---|---|---|
| Analyzer packaging | One `Doppelrun.Analyzers` project | `Doppelrun.Analyzers` (diagnostics) plus `Doppelrun.Analyzers.CodeFixes` (code fixes); both ship inside the Host package under `analyzers/dotnet/cs` | Code fixes need `Microsoft.CodeAnalysis.Workspaces`; keeping them out of the diagnostic assembly stops the compiler from loading Workspaces (Roslyn rule RS1038). |
| Packages | Host, Twin, Contracts, Analyzers (inside Host), Cli | The same, plus `Doppelrun.Core` | Host, Twin and Cli all depend on the pure diff engine; a package dependency is cleaner than copying the DLL into three packages. |
| `System.Reflection.Metadata` | Pinned package | Used from the shared framework | It is part of .NET 10; referencing the package is reported as unnecessary (NU1510) and the build treats warnings as errors. |
| CSP `frame-ancestors` | In the `<meta>` CSP | Sent as a response header (`site/public/_headers`, and by `vite preview`) | Browsers ignore `frame-ancestors` in a `<meta>` tag and log a console error, which would fail the "zero console errors" test. The rest of the policy is in the `<meta>` tag verbatim. |
