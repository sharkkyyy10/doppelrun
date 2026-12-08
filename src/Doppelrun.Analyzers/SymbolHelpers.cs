using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Doppelrun.Analyzers;

internal static class SymbolHelpers
{
    public static bool InheritsFrom(INamedTypeSymbol? type, INamedTypeSymbol baseType)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current, baseType))
            {
                return true;
            }
        }

        return false;
    }

    public static bool ImplementsOrEquals(ITypeSymbol? type, INamedTypeSymbol interfaceType)
    {
        if (type is null)
        {
            return false;
        }

        if (SymbolEqualityComparer.Default.Equals(type, interfaceType))
        {
            return true;
        }

        foreach (var iface in type.AllInterfaces)
        {
            if (SymbolEqualityComparer.Default.Equals(iface, interfaceType))
            {
                return true;
            }
        }

        return false;
    }
}

internal static class MinimalApiHelper
{
    public static bool IsMinimalApiMethodName(string name)
    {
        return name is "MapGet" or "MapPost" or "MapPut" or "MapDelete" or "MapPatch" or "MapMethods" or "Map";
    }

    public static bool IsMinimalApiLambdaArgument(
        IAnonymousFunctionOperation anonymousFunction,
        INamedTypeSymbol endpointRouteBuilderType)
    {
        var parent = anonymousFunction.Parent;
        while (parent is IDelegateCreationOperation or IConversionOperation)
        {
            parent = parent.Parent;
        }

        if (parent is not IArgumentOperation { Parent: IInvocationOperation invocation } argument)
        {
            return false;
        }

        return IsMinimalApiHandlerInvocation(invocation, endpointRouteBuilderType)
            && IsDelegateType(argument.Parameter?.Type);
    }

    private static bool IsMinimalApiHandlerInvocation(
        IInvocationOperation invocation,
        INamedTypeSymbol endpointRouteBuilderType)
    {
        var targetMethod = invocation.TargetMethod;
        if (!IsMinimalApiMethodName(targetMethod.Name))
        {
            return false;
        }

        var originalMethod = targetMethod.ReducedFrom ?? targetMethod;
        return originalMethod.IsExtensionMethod
            && originalMethod.Parameters.Length > 0
            && SymbolHelpers.ImplementsOrEquals(originalMethod.Parameters[0].Type, endpointRouteBuilderType);
    }

    private static bool IsDelegateType(ITypeSymbol? type)
    {
        return type is not null
            && (type.TypeKind == TypeKind.Delegate
                || type.SpecialType is SpecialType.System_Delegate or SpecialType.System_MulticastDelegate);
    }
}
