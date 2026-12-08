using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Doppelrun.Analyzers.Tests;

public sealed class DescriptorMetadataTests
{
    public static TheoryData<DiagnosticAnalyzer, string, DiagnosticSeverity, string, string> AnalyzerDescriptors => new()
    {
        {
            new DirectHttpClientAnalyzer(),
            DiagnosticIds.DirectHttpClient,
            DiagnosticSeverity.Warning,
            "https://github.com/sharkkyyy10/doppelrun/blob/main/docs/ANALYZERS.md#dr001",
            "candidate isolation cannot intercept a directly constructed HttpClient; use IHttpClientFactory"
        },
        {
            new DirectDbOpenAnalyzer(),
            DiagnosticIds.DirectDbOpen,
            DiagnosticSeverity.Warning,
            "https://github.com/sharkkyyy10/doppelrun/blob/main/docs/ANALYZERS.md#dr002",
            "Direct calls to DbConnection.Open or OpenAsync bypass connection interception"
        },
        {
            new NonDeterminismAnalyzer(),
            DiagnosticIds.NonDeterminism,
            DiagnosticSeverity.Info,
            "https://github.com/sharkkyyy10/doppelrun/blob/main/docs/ANALYZERS.md#dr003",
            "prefer TimeProvider or an injected generator to reduce diff noise"
        },
        {
            new StaticMutableStateAnalyzer(),
            DiagnosticIds.StaticMutableState,
            DiagnosticSeverity.Info,
            "https://github.com/sharkkyyy10/doppelrun/blob/main/docs/ANALYZERS.md#dr004",
            "Statics persist across exchanges and cannot be replayed"
        },
    };

    [Theory]
    [MemberData(nameof(AnalyzerDescriptors))]
    public void SupportedDiagnostic_HasExpectedMetadata(
        DiagnosticAnalyzer analyzer,
        string expectedId,
        DiagnosticSeverity expectedSeverity,
        string expectedHelpLink,
        string expectedMessage)
    {
        var descriptor = Assert.Single(analyzer.SupportedDiagnostics);
        Assert.Equal(expectedId, descriptor.Id);
        Assert.Equal(expectedSeverity, descriptor.DefaultSeverity);
        Assert.Equal("Doppelrun", descriptor.Category);
        Assert.Equal(expectedHelpLink, descriptor.HelpLinkUri);
        Assert.Equal(expectedMessage, descriptor.MessageFormat.ToString());
        Assert.True(descriptor.IsEnabledByDefault);
    }
}
