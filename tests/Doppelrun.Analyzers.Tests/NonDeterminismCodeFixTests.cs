using Doppelrun.Analyzers.CodeFixes;
using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Testing;

namespace Doppelrun.Analyzers.Tests;

public sealed class NonDeterminismCodeFixTests
{
    private static CSharpCodeFixTest<NonDeterminismAnalyzer, NonDeterminismCodeFixProvider, DefaultVerifier> CreateTest(
        string source,
        string fixedSource)
    {
        var test = new CSharpCodeFixTest<NonDeterminismAnalyzer, NonDeterminismCodeFixProvider, DefaultVerifier>
        {
            ReferenceAssemblies = TestHelpers.Net80,
            TestCode = source,
            FixedCode = fixedSource,
            CodeActionEquivalenceKey = "UseTimeProvider",
        };
        test.TestState.Sources.Add(("AspNetStubs.cs", TestHelpers.AspNetStubs));
        test.FixedState.Sources.Add(("AspNetStubs.cs", TestHelpers.AspNetStubs));
        return test;
    }

    [Fact]
    public async Task DateTimeUtcNow_InMinimalApiLambda_AddsTimeProviderParameter()
    {
        const string source = """
            using System;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Routing;

            public static class Program
            {
                public static void Register(IEndpointRouteBuilder app)
                {
                    app.MapGet("/time", () => {|DR003:DateTime.UtcNow|});
                }
            }
            """;

        const string fixedSource = """
            using System;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Routing;

            public static class Program
            {
                public static void Register(IEndpointRouteBuilder app)
                {
                    app.MapGet("/time", (TimeProvider time) => time.GetUtcNow().UtcDateTime);
                }
            }
            """;

        await CreateTest(source, fixedSource).RunAsync();
    }

    [Fact]
    public async Task DateTimeOffsetUtcNow_InMinimalApiLambda_UsesGetUtcNow()
    {
        const string source = """
            using System;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Routing;

            public static class Program
            {
                public static void Register(IEndpointRouteBuilder app)
                {
                    app.MapPost("/time", (int id) =>
                    {
                        return {|DR003:DateTimeOffset.UtcNow|};
                    });
                }
            }
            """;

        const string fixedSource = """
            using System;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Routing;

            public static class Program
            {
                public static void Register(IEndpointRouteBuilder app)
                {
                    app.MapPost("/time", (int id, TimeProvider time) =>
                    {
                        return time.GetUtcNow();
                    });
                }
            }
            """;

        await CreateTest(source, fixedSource).RunAsync();
    }

    [Fact]
    public async Task WhenTimeParameterNameIsTaken_UsesTimeProvider()
    {
        const string source = """
            using System;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Routing;

            public static class Program
            {
                public static void Register(IEndpointRouteBuilder app)
                {
                    app.MapGet("/time", (string time) => {|DR003:DateTime.UtcNow|});
                }
            }
            """;

        const string fixedSource = """
            using System;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Routing;

            public static class Program
            {
                public static void Register(IEndpointRouteBuilder app)
                {
                    app.MapGet("/time", (string time, TimeProvider timeProvider) => timeProvider.GetUtcNow().UtcDateTime);
                }
            }
            """;

        await CreateTest(source, fixedSource).RunAsync();
    }

    [Fact]
    public async Task ControllerMethodAndGuidNewGuid_OfferNoCodeFix()
    {
        const string source = """
            using System;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.AspNetCore.Routing;

            public class MyController : ControllerBase
            {
                public DateTime Get() => {|DR003:DateTime.UtcNow|};
            }

            public static class Program
            {
                public static void Register(IEndpointRouteBuilder app)
                {
                    app.MapGet("/id", () => {|DR003:Guid.NewGuid()|});
                }
            }
            """;

        var test = CreateTest(source, source);
        test.NumberOfIncrementalIterations = 0;
        await test.RunAsync();
    }

    [Fact]
    public async Task AsyncMinimalApiLambda_OnWebApplication_AddsTimeProvider()
    {
        const string source = """
            using System;
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Routing;

            public sealed class WebApplication : IEndpointRouteBuilder
            {
            }

            public static class Program
            {
                public static void Register(WebApplication app)
                {
                    app.MapGet("/async", async () =>
                    {
                        await Task.Yield();
                        return {|DR003:DateTime.UtcNow|};
                    });
                }
            }
            """;

        const string fixedSource = """
            using System;
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Routing;

            public sealed class WebApplication : IEndpointRouteBuilder
            {
            }

            public static class Program
            {
                public static void Register(WebApplication app)
                {
                    app.MapGet("/async", async (TimeProvider time) =>
                    {
                        await Task.Yield();
                        return time.GetUtcNow().UtcDateTime;
                    });
                }
            }
            """;

        await CreateTest(source, fixedSource).RunAsync();
    }

    [Fact]
    public void CodeFixProvider_ExposesExpectedIdAndFixAllProvider()
    {
        var provider = new NonDeterminismCodeFixProvider();
        Assert.Equal(DiagnosticIds.NonDeterminism, Assert.Single(provider.FixableDiagnosticIds));
        Assert.NotNull(provider.GetFixAllProvider());
    }
}
