using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Doppelrun.Analyzers;

/// <summary>Reports non-deterministic time and identifier APIs used inside request handlers.</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class NonDeterminismAnalyzer : DiagnosticAnalyzer
{
    private static readonly DiagnosticDescriptor Rule = AnalyzerDescriptors.Create(
        id: DiagnosticIds.NonDeterminism,
        title: "Avoid non-deterministic time or Guid generation inside request handlers",
        messageFormat: "prefer TimeProvider or an injected generator to reduce diff noise",
        defaultSeverity: DiagnosticSeverity.Info,
        description: "Calling DateTime.Now, DateTime.UtcNow, DateTimeOffset.Now, DateTimeOffset.UtcNow, or Guid.NewGuid() inside a request handler introduces diff noise during replay.");

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Rule);

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static startContext =>
        {
            var compilation = startContext.Compilation;
            var endpointRouteBuilderType = compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Routing.IEndpointRouteBuilder");
            var controllerBaseType = compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Mvc.ControllerBase");
            var httpContextType = compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Http.HttpContext");

            if (endpointRouteBuilderType is null && controllerBaseType is null && httpContextType is null)
            {
                return;
            }

            var dateTimeType = compilation.GetTypeByMetadataName("System.DateTime");
            var dateTimeOffsetType = compilation.GetTypeByMetadataName("System.DateTimeOffset");
            var guidType = compilation.GetTypeByMetadataName("System.Guid");

            if (dateTimeType is null && dateTimeOffsetType is null && guidType is null)
            {
                return;
            }

            startContext.RegisterOperationAction(
                operationContext => AnalyzeOperation(
                    operationContext,
                    dateTimeType,
                    dateTimeOffsetType,
                    guidType,
                    endpointRouteBuilderType,
                    controllerBaseType,
                    httpContextType),
                OperationKind.PropertyReference,
                OperationKind.Invocation);
        });
    }

    private static void AnalyzeOperation(
        OperationAnalysisContext context,
        INamedTypeSymbol? dateTimeType,
        INamedTypeSymbol? dateTimeOffsetType,
        INamedTypeSymbol? guidType,
        INamedTypeSymbol? endpointRouteBuilderType,
        INamedTypeSymbol? controllerBaseType,
        INamedTypeSymbol? httpContextType)
    {
        var isTargetOperation = context.Operation switch
        {
            IPropertyReferenceOperation propRef => IsNonDeterministicTimeProperty(propRef.Property, dateTimeType, dateTimeOffsetType),
            IInvocationOperation invocation => IsGuidNewGuid(invocation.TargetMethod, guidType),
            _ => false,
        };

        if (!isTargetOperation)
        {
            return;
        }

        if (IsInsideRequestHandler(
            context.Operation,
            context.ContainingSymbol,
            endpointRouteBuilderType,
            controllerBaseType,
            httpContextType))
        {
            context.ReportDiagnostic(Diagnostic.Create(Rule, context.Operation.Syntax.GetLocation()));
        }
    }

    private static bool IsNonDeterministicTimeProperty(
        IPropertySymbol property,
        INamedTypeSymbol? dateTimeType,
        INamedTypeSymbol? dateTimeOffsetType)
    {
        if (!property.IsStatic || property.Name is not ("Now" or "UtcNow"))
        {
            return false;
        }

        return SymbolEqualityComparer.Default.Equals(property.ContainingType, dateTimeType)
            || SymbolEqualityComparer.Default.Equals(property.ContainingType, dateTimeOffsetType);
    }

    private static bool IsGuidNewGuid(IMethodSymbol method, INamedTypeSymbol? guidType)
    {
        return method.IsStatic
            && method.Name == "NewGuid"
            && method.Parameters.Length == 0
            && SymbolEqualityComparer.Default.Equals(method.ContainingType, guidType);
    }

    private static bool IsInsideRequestHandler(
        IOperation operation,
        ISymbol? containingSymbol,
        INamedTypeSymbol? endpointRouteBuilderType,
        INamedTypeSymbol? controllerBaseType,
        INamedTypeSymbol? httpContextType)
    {
        if (endpointRouteBuilderType is not null)
        {
            for (var current = operation.Parent; current is not null; current = current.Parent)
            {
                if (current is IAnonymousFunctionOperation anonymousFunction
                    && MinimalApiHelper.IsMinimalApiLambdaArgument(anonymousFunction, endpointRouteBuilderType))
                {
                    return true;
                }
            }
        }

        for (var current = containingSymbol; current is IMethodSymbol method; current = current.ContainingSymbol)
        {
            if (IsControllerActionMethod(method, controllerBaseType)
                || IsMiddlewareInvokeMethod(method, httpContextType))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsControllerActionMethod(IMethodSymbol method, INamedTypeSymbol? controllerBaseType)
    {
        return controllerBaseType is not null
            && method.MethodKind == MethodKind.Ordinary
            && !method.IsStatic
            && method.DeclaredAccessibility == Accessibility.Public
            && SymbolHelpers.InheritsFrom(method.ContainingType?.BaseType, controllerBaseType);
    }

    private static bool IsMiddlewareInvokeMethod(IMethodSymbol method, INamedTypeSymbol? httpContextType)
    {
        if (httpContextType is null
            || method.MethodKind != MethodKind.Ordinary
            || method.Name is not ("Invoke" or "InvokeAsync"))
        {
            return false;
        }

        foreach (var parameter in method.Parameters)
        {
            if (SymbolEqualityComparer.Default.Equals(parameter.Type, httpContextType))
            {
                return true;
            }
        }

        return false;
    }
}
