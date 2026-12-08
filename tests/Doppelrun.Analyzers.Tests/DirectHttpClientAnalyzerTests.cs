using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Testing;

namespace Doppelrun.Analyzers.Tests;

public sealed class DirectHttpClientAnalyzerTests
{
    [Fact]
    public async Task DirectHttpClientCreation_ReportsDR001()
    {
        const string source = """
            using System.Net.Http;

            public class Service
            {
                public HttpClient Create()
                {
                    return {|DR001:new HttpClient()|};
                }
            }
            """;

        var test = new CSharpAnalyzerTest<DirectHttpClientAnalyzer, DefaultVerifier>
        {
            ReferenceAssemblies = TestHelpers.Net80,
            TestCode = source,
        };

        await test.RunAsync();
    }

    [Fact]
    public async Task DirectHttpClientTargetTypedCreation_ReportsDR001()
    {
        const string source = """
            using System.Net.Http;

            public class Service
            {
                public HttpClient Create()
                {
                    HttpClient client = {|DR001:new(new HttpClientHandler())|};
                    return client;
                }
            }
            """;

        var test = new CSharpAnalyzerTest<DirectHttpClientAnalyzer, DefaultVerifier>
        {
            ReferenceAssemblies = TestHelpers.Net80,
            TestCode = source,
        };

        await test.RunAsync();
    }

    [Fact]
    public async Task HttpClientFactoryUsage_DoesNotReport()
    {
        const string source = """
            using System.Net.Http;

            public interface IHttpClientFactory
            {
                HttpClient CreateClient(string name);
            }

            public class Service
            {
                private readonly IHttpClientFactory _factory;

                public Service(IHttpClientFactory factory)
                {
                    _factory = factory;
                }

                public HttpClient Create()
                {
                    return _factory.CreateClient("api");
                }
            }
            """;

        var test = new CSharpAnalyzerTest<DirectHttpClientAnalyzer, DefaultVerifier>
        {
            ReferenceAssemblies = TestHelpers.Net80,
            TestCode = source,
        };

        await test.RunAsync();
    }
}
