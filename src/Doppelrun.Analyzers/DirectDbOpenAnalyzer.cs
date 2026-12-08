using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Doppelrun.Analyzers;

/// <summary>Reports direct calls to <c>DbConnection.Open</c> and <c>DbConnection.OpenAsync</c>.</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class DirectDbOpenAnalyzer : DiagnosticAnalyzer
{
    private static readonly DiagnosticDescriptor Rule = AnalyzerDescriptors.Create(
        id: DiagnosticIds.DirectDbOpen,
        title: "Do not call DbConnection.Open or OpenAsync directly",
        messageFormat: "Direct calls to DbConnection.Open or OpenAsync bypass connection interception",
        defaultSeverity: DiagnosticSeverity.Warning,
        description: "Direct calls to System.Data.Common.DbConnection.Open or OpenAsync bypass framework connection lifecycle interception.");

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Rule);

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static startContext =>
        {
            var dbConnectionType = startContext.Compilation.GetTypeByMetadataName("System.Data.Common.DbConnection");
            if (dbConnectionType is null)
            {
                return;
            }

            startContext.RegisterOperationAction(
                operationContext => AnalyzeInvocation(operationContext, dbConnectionType),
                OperationKind.Invocation);
        });
    }

    private static void AnalyzeInvocation(OperationAnalysisContext context, INamedTypeSymbol dbConnectionType)
    {
        var invocation = (IInvocationOperation)context.Operation;
        var targetMethod = invocation.TargetMethod;
        if (targetMethod.IsStatic || targetMethod.Name is not ("Open" or "OpenAsync"))
        {
            return;
        }

        if (IsDbConnectionOpenMethod(targetMethod, dbConnectionType))
        {
            context.ReportDiagnostic(Diagnostic.Create(Rule, invocation.Syntax.GetLocation()));
        }
    }

    private static bool IsDbConnectionOpenMethod(IMethodSymbol method, INamedTypeSymbol dbConnectionType)
    {
        for (var current = method; current is not null; current = current.OverriddenMethod)
        {
            if (SymbolEqualityComparer.Default.Equals(current.ContainingType, dbConnectionType))
            {
                return true;
            }
        }

        return SymbolHelpers.InheritsFrom(method.ContainingType, dbConnectionType);
    }
}
