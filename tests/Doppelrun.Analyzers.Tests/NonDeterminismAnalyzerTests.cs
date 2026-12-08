using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Testing;

namespace Doppelrun.Analyzers.Tests;

public sealed class NonDeterminismAnalyzerTests
{
    private static CSharpAnalyzerTest<NonDeterminismAnalyzer, DefaultVerifier> CreateTest(string source)
    {
        var test = new CSharpAnalyzerTest<NonDeterminismAnalyzer, DefaultVerifier>
        {
            ReferenceAssemblies = TestHelpers.Net80,
            TestCode = source,
        };
        test.TestState.Sources.Add(("AspNetStubs.cs", TestHelpers.AspNetStubs));
        return test;
    }

    [Fact]
    public async Task MinimalApiHandlers_ReportDR003()
    {
        const string source = """
            using System;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Routing;

            public static class Program
            {
                public static void Register(IEndpointRouteBuilder app)
                {
                    app.MapGet("/a", () => {|DR003:DateTime.Now|});
                    app.MapPost("/b", () => {|DR003:DateTime.UtcNow|});
                    app.MapPut("/c", () => {|DR003:DateTimeOffset.Now|});
                    app.MapDelete("/d", () => {|DR003:DateTimeOffset.UtcNow|});
                    app.MapPatch("/e", () => {|DR003:Guid.NewGuid()|});
                    app.MapMethods("/f", new[] { "GET" }, () => {|DR003:DateTime.UtcNow|});
                    app.Map("/g", () => {|DR003:Guid.NewGuid()|});
                }
            }
            """;

        await CreateTest(source).RunAsync();
    }

    [Fact]
    public async Task ControllerBasePublicMethods_ReportDR003()
    {
        const string source = """
            using System;
            using Microsoft.AspNetCore.Mvc;

            public abstract class ApiControllerBase : ControllerBase
            {
            }

            public class OrdersController : ApiControllerBase
            {
                public DateTime GetNow() => {|DR003:DateTime.UtcNow|};

                public Guid GetId()
                {
                    Guid LocalHelper() => {|DR003:Guid.NewGuid()|};
                    return LocalHelper();
                }

                private DateTime PrivateHelper() => DateTime.UtcNow;
            }
            """;

        await CreateTest(source).RunAsync();
    }

    [Fact]
    public async Task MiddlewareInvokeMethods_ReportDR003()
    {
        const string source = """
            using System;
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Http;

            public class TimingMiddleware
            {
                public void Invoke(HttpContext context)
                {
                    _ = {|DR003:DateTimeOffset.UtcNow|};
                }

                public Task InvokeAsync(HttpContext context, Func<HttpContext, Task> next)
                {
                    _ = {|DR003:Guid.NewGuid()|};
                    return next(context);
                }

                public void Invoke(string notHttpContext)
                {
                    _ = DateTime.UtcNow;
                }
            }
            """;

        await CreateTest(source).RunAsync();
    }

    [Fact]
    public async Task OutsideRequestHandlers_AndTimeProviderInsideHandler_DoNotReport()
    {
        const string source = """
            using System;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Routing;

            public class ClockConsumer
            {
                public DateTime Read() => DateTime.UtcNow;
                public DateTimeOffset ReadOffset() => DateTimeOffset.Now;
                public Guid NewId() => Guid.NewGuid();
            }

            public static class Program
            {
                public static void Register(IEndpointRouteBuilder app)
                {
                    app.MapGet("/ok", (TimeProvider time) => time.GetUtcNow());
                }
            }
            """;

        await CreateTest(source).RunAsync();
    }
}
