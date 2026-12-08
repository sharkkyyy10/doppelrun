using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Doppelrun.Analyzers;

/// <summary>Reports direct instantiation of <c>System.Net.Http.HttpClient</c>.</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class DirectHttpClientAnalyzer : DiagnosticAnalyzer
{
    private static readonly DiagnosticDescriptor Rule = AnalyzerDescriptors.Create(
        id: DiagnosticIds.DirectHttpClient,
        title: "Do not directly construct HttpClient",
        messageFormat: "candidate isolation cannot intercept a directly constructed HttpClient; use IHttpClientFactory",
        defaultSeverity: DiagnosticSeverity.Warning,
        description: "Directly constructed HttpClient instances bypass IHttpClientFactory handler registration and candidate isolation.");

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Rule);

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static startContext =>
        {
            var httpClientType = startContext.Compilation.GetTypeByMetadataName("System.Net.Http.HttpClient");
            if (httpClientType is null)
            {
                return;
            }

            startContext.RegisterOperationAction(
                operationContext => AnalyzeObjectCreation(operationContext, httpClientType),
                OperationKind.ObjectCreation);
        });
    }

    private static void AnalyzeObjectCreation(OperationAnalysisContext context, INamedTypeSymbol httpClientType)
    {
        var creation = (IObjectCreationOperation)context.Operation;
        if (SymbolEqualityComparer.Default.Equals(creation.Type, httpClientType))
        {
            context.ReportDiagnostic(Diagnostic.Create(Rule, creation.Syntax.GetLocation()));
        }
    }
}
