using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Doppelrun.Analyzers;

/// <summary>Reports static mutable fields declared in executable assemblies.</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class StaticMutableStateAnalyzer : DiagnosticAnalyzer
{
    private static readonly DiagnosticDescriptor Rule = AnalyzerDescriptors.Create(
        id: DiagnosticIds.StaticMutableState,
        title: "Avoid static mutable fields in application assemblies",
        messageFormat: "Statics persist across exchanges and cannot be replayed",
        defaultSeverity: DiagnosticSeverity.Info,
        description: "Static mutable fields persist state across exchanges and cannot be isolated or replayed.");

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Rule);

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static startContext =>
        {
            if (startContext.Compilation.Options.OutputKind is not (OutputKind.ConsoleApplication or OutputKind.WindowsApplication))
            {
                return;
            }

            startContext.RegisterSymbolAction(AnalyzeField, SymbolKind.Field);
        });
    }

    private static void AnalyzeField(SymbolAnalysisContext context)
    {
        var field = (IFieldSymbol)context.Symbol;
        if (field.IsImplicitlyDeclared || !field.IsStatic || field.IsReadOnly || field.IsConst)
        {
            return;
        }

        var location = field.Locations.Length > 0 ? field.Locations[0] : Location.None;
        context.ReportDiagnostic(Diagnostic.Create(Rule, location));
    }
}
