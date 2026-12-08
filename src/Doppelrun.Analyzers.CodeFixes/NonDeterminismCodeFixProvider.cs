using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Composition;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Operations;

namespace Doppelrun.Analyzers.CodeFixes;

/// <summary>Replaces <c>DateTime.UtcNow</c> and <c>DateTimeOffset.UtcNow</c> in minimal-API handler lambdas with <c>TimeProvider</c>.</summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(NonDeterminismCodeFixProvider))]
[Shared]
public sealed class NonDeterminismCodeFixProvider : CodeFixProvider
{
    private const string CodeFixTitle = "Use TimeProvider";
    private const string EquivalenceKey = "UseTimeProvider";

    /// <inheritdoc />
    public override ImmutableArray<string> FixableDiagnosticIds { get; } =
        ImmutableArray.Create(DiagnosticIds.NonDeterminism);

    /// <inheritdoc />
    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    /// <inheritdoc />
    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return;
        }

        var semanticModel = await context.Document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);
        if (semanticModel is null)
        {
            return;
        }

        var compilation = semanticModel.Compilation;
        var endpointRouteBuilderType = compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Routing.IEndpointRouteBuilder");
        var timeProviderType = compilation.GetTypeByMetadataName("System.TimeProvider");
        var dateTimeType = compilation.GetTypeByMetadataName("System.DateTime");
        var dateTimeOffsetType = compilation.GetTypeByMetadataName("System.DateTimeOffset");

        if (endpointRouteBuilderType is null || timeProviderType is null)
        {
            return;
        }

        foreach (var diagnostic in context.Diagnostics)
        {
            var node = root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true);
            var memberAccess = node as MemberAccessExpressionSyntax ?? node.FirstAncestorOrSelf<MemberAccessExpressionSyntax>();
            if (memberAccess is null)
            {
                continue;
            }

            if (semanticModel.GetSymbolInfo(memberAccess, context.CancellationToken).Symbol is not IPropertySymbol property
                || !property.IsStatic
                || property.Name != "UtcNow")
            {
                continue;
            }

            bool isDateTimeOffset;
            if (SymbolEqualityComparer.Default.Equals(property.ContainingType, dateTimeType))
            {
                isDateTimeOffset = false;
            }
            else if (SymbolEqualityComparer.Default.Equals(property.ContainingType, dateTimeOffsetType))
            {
                isDateTimeOffset = true;
            }
            else
            {
                continue;
            }

            var handlerLambda = FindEnclosingMinimalApiLambda(
                memberAccess,
                semanticModel,
                endpointRouteBuilderType,
                context.CancellationToken);

            if (handlerLambda is null)
            {
                continue;
            }

            context.RegisterCodeFix(
                CodeAction.Create(
                    title: CodeFixTitle,
                    createChangedDocument: ct => ApplyFixAsync(
                        context.Document,
                        root,
                        semanticModel,
                        memberAccess,
                        handlerLambda,
                        isDateTimeOffset,
                        timeProviderType,
                        ct),
                    equivalenceKey: EquivalenceKey),
                diagnostic);
        }
    }

    private static LambdaExpressionSyntax? FindEnclosingMinimalApiLambda(
        SyntaxNode node,
        SemanticModel semanticModel,
        INamedTypeSymbol endpointRouteBuilderType,
        CancellationToken cancellationToken)
    {
        foreach (var lambda in node.Ancestors().OfType<LambdaExpressionSyntax>())
        {
            if (semanticModel.GetOperation(lambda, cancellationToken) is IAnonymousFunctionOperation anonymousFunction
                && MinimalApiHelper.IsMinimalApiLambdaArgument(anonymousFunction, endpointRouteBuilderType))
            {
                return lambda;
            }
        }

        return null;
    }

    private static Task<Document> ApplyFixAsync(
        Document document,
        SyntaxNode root,
        SemanticModel semanticModel,
        MemberAccessExpressionSyntax memberAccess,
        LambdaExpressionSyntax handlerLambda,
        bool isDateTimeOffset,
        INamedTypeSymbol timeProviderType,
        CancellationToken cancellationToken)
    {
        var parameterName = ChooseParameterName(handlerLambda, semanticModel);
        var replacementText = isDateTimeOffset
            ? $"{parameterName}.GetUtcNow()"
            : $"{parameterName}.GetUtcNow().UtcDateTime";

        var replacementExpression = SyntaxFactory.ParseExpression(replacementText)
            .WithLeadingTrivia(memberAccess.GetLeadingTrivia())
            .WithTrailingTrivia(memberAccess.GetTrailingTrivia());

        var updatedLambda = handlerLambda.ReplaceNode(memberAccess, replacementExpression);
        var typeSyntax = CreateTimeProviderTypeSyntax(handlerLambda, semanticModel, timeProviderType);
        var newParameter = SyntaxFactory.Parameter(SyntaxFactory.Identifier(parameterName))
            .WithType(typeSyntax.WithTrailingTrivia(SyntaxFactory.Space));

        updatedLambda = AddParameterToLambda(
            updatedLambda,
            handlerLambda,
            newParameter,
            semanticModel,
            cancellationToken);

        var newRoot = root.ReplaceNode(handlerLambda, updatedLambda);
        return Task.FromResult(document.WithSyntaxRoot(newRoot));
    }

    private static string ChooseParameterName(LambdaExpressionSyntax lambda, SemanticModel semanticModel)
    {
        var takenNames = new HashSet<string>(StringComparer.Ordinal);

        switch (lambda)
        {
            case SimpleLambdaExpressionSyntax simple:
                takenNames.Add(simple.Parameter.Identifier.ValueText);
                break;
            case ParenthesizedLambdaExpressionSyntax parenthesized:
                foreach (var param in parenthesized.ParameterList.Parameters)
                {
                    takenNames.Add(param.Identifier.ValueText);
                }

                break;
        }

        foreach (var symbol in semanticModel.LookupSymbols(lambda.SpanStart))
        {
            if (symbol is ILocalSymbol or IParameterSymbol)
            {
                takenNames.Add(symbol.Name);
            }
        }

        foreach (var descendant in lambda.Body.DescendantNodes())
        {
            switch (descendant)
            {
                case VariableDeclaratorSyntax variable:
                    takenNames.Add(variable.Identifier.ValueText);
                    break;
                case SingleVariableDesignationSyntax designation:
                    takenNames.Add(designation.Identifier.ValueText);
                    break;
                case ParameterSyntax parameter:
                    takenNames.Add(parameter.Identifier.ValueText);
                    break;
                case LocalFunctionStatementSyntax localFunction:
                    takenNames.Add(localFunction.Identifier.ValueText);
                    break;
            }
        }

        if (!takenNames.Contains("time"))
        {
            return "time";
        }

        if (!takenNames.Contains("timeProvider"))
        {
            return "timeProvider";
        }

        var suffix = 2;
        while (takenNames.Contains($"timeProvider{suffix}"))
        {
            suffix++;
        }

        return $"timeProvider{suffix}";
    }

    private static TypeSyntax CreateTimeProviderTypeSyntax(
        LambdaExpressionSyntax lambda,
        SemanticModel semanticModel,
        INamedTypeSymbol timeProviderType)
    {
        var inScope = semanticModel.LookupNamespacesAndTypes(lambda.SpanStart, name: "TimeProvider");
        foreach (var symbol in inScope)
        {
            if (SymbolEqualityComparer.Default.Equals(symbol, timeProviderType))
            {
                return SyntaxFactory.ParseTypeName("TimeProvider");
            }
        }

        return SyntaxFactory.ParseTypeName("System.TimeProvider");
    }

    private static LambdaExpressionSyntax AddParameterToLambda(
        LambdaExpressionSyntax updatedLambda,
        LambdaExpressionSyntax originalLambda,
        ParameterSyntax newParameter,
        SemanticModel semanticModel,
        CancellationToken cancellationToken)
    {
        if (updatedLambda is ParenthesizedLambdaExpressionSyntax parenLambda)
        {
            var originalParen = (ParenthesizedLambdaExpressionSyntax)originalLambda;
            var parameters = parenLambda.ParameterList.Parameters;

            if (parameters.Count > 0 && parameters.Any(static p => p.Type is null))
            {
                var typedParams = new List<ParameterSyntax>(parameters.Count + 1);
                for (var i = 0; i < parameters.Count; i++)
                {
                    var param = parameters[i];
                    if (param.Type is null
                        && semanticModel.GetDeclaredSymbol(originalParen.ParameterList.Parameters[i], cancellationToken) is { } sym)
                    {
                        var typeName = sym.Type.ToMinimalDisplayString(semanticModel, originalLambda.SpanStart);
                        param = param.WithType(SyntaxFactory.ParseTypeName(typeName).WithTrailingTrivia(SyntaxFactory.Space));
                    }

                    typedParams.Add(param);
                }

                typedParams.Add(newParameter);
                return parenLambda
                    .WithParameterList(parenLambda.ParameterList.WithParameters(SyntaxFactory.SeparatedList(typedParams)))
                    .WithAdditionalAnnotations(Formatter.Annotation);
            }

            return parenLambda
                .WithParameterList(parenLambda.ParameterList.AddParameters(newParameter))
                .WithAdditionalAnnotations(Formatter.Annotation);
        }

        if (updatedLambda is SimpleLambdaExpressionSyntax simpleLambda)
        {
            var originalSimple = (SimpleLambdaExpressionSyntax)originalLambda;
            var existingParam = simpleLambda.Parameter;
            if (existingParam.Type is null
                && semanticModel.GetDeclaredSymbol(originalSimple.Parameter, cancellationToken) is { } sym)
            {
                var typeName = sym.Type.ToMinimalDisplayString(semanticModel, originalLambda.SpanStart);
                existingParam = existingParam.WithType(SyntaxFactory.ParseTypeName(typeName).WithTrailingTrivia(SyntaxFactory.Space));
            }

            var parameterList = SyntaxFactory.ParameterList(
                SyntaxFactory.SeparatedList(new[] { existingParam.WithoutTrivia(), newParameter }));

            return SyntaxFactory.ParenthesizedLambdaExpression(
                    simpleLambda.AttributeLists,
                    simpleLambda.Modifiers,
                    returnType: null,
                    parameterList,
                    simpleLambda.ArrowToken,
                    simpleLambda.Block,
                    simpleLambda.ExpressionBody)
                .WithLeadingTrivia(simpleLambda.GetLeadingTrivia())
                .WithTrailingTrivia(simpleLambda.GetTrailingTrivia())
                .WithAdditionalAnnotations(Formatter.Annotation);
        }

        return updatedLambda;
    }
}
