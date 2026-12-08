using Microsoft.CodeAnalysis;

namespace Doppelrun.Analyzers;

internal static class AnalyzerDescriptors
{
    private const string Category = "Doppelrun";
    private const string HelpLinkPrefix = "https://github.com/sharkkyyy10/doppelrun/blob/main/docs/ANALYZERS.md#";

    public static DiagnosticDescriptor Create(
        string id,
        string title,
        string messageFormat,
        DiagnosticSeverity defaultSeverity,
        string description)
    {
        return new DiagnosticDescriptor(
            id: id,
            title: title,
            messageFormat: messageFormat,
            category: Category,
            defaultSeverity: defaultSeverity,
            isEnabledByDefault: true,
            description: description,
            helpLinkUri: HelpLinkPrefix + id.ToLowerInvariant());
    }
}
