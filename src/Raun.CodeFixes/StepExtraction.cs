using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Simplification;
using Microsoft.CodeAnalysis.Text;

namespace Raun.CodeFixes;

/// <summary>
/// The code a RAUN002 fix moves: the reported statement, or the run of adjacent plain statements
/// around it, in a [Scenario] body; and the phases whose step classes can take it.
/// </summary>
internal sealed class StepExtraction
{
    private static readonly SymbolDisplayFormat TypeFormat = SymbolDisplayFormat.FullyQualifiedFormat
        .AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    private StepExtraction(Document document, SyntaxNode root, SemanticModel model, BlockSyntax block,
        INamedTypeSymbol scenario, IReadOnlyList<PhaseTarget> targets, IReadOnlyList<StatementRun> runs)
    {
        Document = document;
        Root = root;
        Model = model;
        Block = block;
        Scenario = scenario;
        Targets = targets;
        Runs = runs;
    }

    internal Document Document { get; }
    internal SyntaxNode Root { get; }
    internal SemanticModel Model { get; }
    internal BlockSyntax Block { get; }
    internal INamedTypeSymbol Scenario { get; }
    internal IReadOnlyList<PhaseTarget> Targets { get; }

    /// <summary>The reported statement alone, then the longer run of plain statements around it, if any.</summary>
    internal IReadOnlyList<StatementRun> Runs { get; }

    internal IEnumerable<string> Phases => Targets.Select(t => t.Property.Name);

    internal static async Task<StepExtraction?> ReadAsync(Document document, TextSpan span, CancellationToken cancellationToken)
    {
        if (!await ResourceEditSafety.IsEditableAsync(document, cancellationToken).ConfigureAwait(false))
            return null;
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || !root.FullSpan.Contains(span))
            return null;
        var statement = root.FindNode(span, getInnermostNodeForTie: true).FirstAncestorOrSelf<StatementSyntax>();
        if (statement is not (ExpressionStatementSyntax or LocalDeclarationStatementSyntax) || !IsMovable(statement)
            || statement.Parent is not BlockSyntax block
            || block.FirstAncestorOrSelf<MemberDeclarationSyntax>() is not MethodDeclarationSyntax method
            || block.Ancestors().TakeWhile(a => a != method).Any(a => a is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax))
            return null;
        var model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        var scenarioAttribute = model?.Compilation.GetTypeByMetadataName("Raun.ScenarioAttribute");
        if (model is null || scenarioAttribute is null
            || model.GetDeclaredSymbol(method, cancellationToken) is not IMethodSymbol scenarioMethod
            || !scenarioMethod.GetAttributes().Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, scenarioAttribute)))
            return null;
        var targets = await PhaseTargetsAsync(document, model.Compilation, scenarioMethod.ContainingType, cancellationToken).ConfigureAwait(false);
        if (targets.Count == 0)
            return null;

        var index = block.Statements.IndexOf(statement);
        var first = index;
        var last = index;
        while (first > 0 && IsPlain(block.Statements[first - 1]))
            first--;
        while (last < block.Statements.Count - 1 && IsPlain(block.Statements[last + 1]))
            last++;
        var runs = new List<StatementRun> { new(index, 1, isRun: false) };
        if (last > first)
            runs.Add(new StatementRun(first, last - first + 1, isRun: true));
        return new StepExtraction(document, root, model, block, scenarioMethod.ContainingType, targets, runs);
    }

    internal async Task<Solution?> MoveAsync(StatementRun run, string phase, CancellationToken cancellationToken)
    {
        var target = Targets.First(t => t.Property.Name == phase);
        var statements = Block.Statements.Skip(run.Start).Take(run.Count).ToList();
        var flow = Analyze(statements);
        if (flow is null)
            return null;
        if (target.Declaration.Span.Contains(Block.Span))
            return null;

        var name = FreshName(target.Type);
        var newline = (await Document.GetTextAsync(cancellationToken).ConfigureAwait(false)).ToString().Contains("\r\n") ? "\r\n" : "\n";
        var method = StepMethod(name, statements, flow, newline);
        var call = Call(phase, name, flow, statements);

        var solution = Document.Project.Solution;
        var kept = Block.Statements.Where((_, i) => i < run.Start || i >= run.Start + run.Count).ToList();
        kept.Insert(run.Start, call);
        var newBlock = Block.WithStatements(SyntaxFactory.List(kept));
        Solution changed;
        if (target.Document.Id == Document.Id)
        {
            changed = solution.WithDocumentSyntaxRoot(Document.Id, Root.ReplaceNodes(new SyntaxNode[] { Block, target.Declaration },
                (original, _) => original == Block ? newBlock : target.Declaration.AddMembers(method)));
        }
        else
        {
            var stepRoot = (await target.Document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false))!;
            changed = solution.WithDocumentSyntaxRoot(Document.Id, Root.ReplaceNode(Block, newBlock))
                .WithDocumentSyntaxRoot(target.Document.Id, stepRoot.ReplaceNode(target.Declaration, target.Declaration.AddMembers(method)));
            // The moved code may name types through the scenario's namespace, then through its file's usings.
            var bare = changed;
            foreach (var withFileUsings in new[] { false, true })
            {
                if (!await IntroducesErrorsAsync(changed, cancellationToken).ConfigureAwait(false))
                    return changed;
                if ((await bare.GetDocument(target.Document.Id)!.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false)) is not CompilationUnitSyntax unit)
                    return null;
                changed = bare.WithDocumentSyntaxRoot(target.Document.Id, unit.AddUsings(MissingUsings(unit, target, withFileUsings).ToArray()));
            }
        }
        return await IntroducesErrorsAsync(changed, cancellationToken).ConfigureAwait(false) ? null : changed;
    }

    private async Task<bool> IntroducesErrorsAsync(Solution changed, CancellationToken cancellationToken)
    {
        var after = await changed.GetProject(Document.Project.Id)!.GetCompilationAsync(cancellationToken).ConfigureAwait(false);
        return after is null || ResourceEditSafety.IntroducesCompilerErrors(Model.Compilation, after, cancellationToken);
    }

    private IEnumerable<UsingDirectiveSyntax> MissingUsings(CompilationUnitSyntax stepUnit, PhaseTarget target, bool withFileUsings)
    {
        var present = new HashSet<string>(stepUnit.Usings.Select(u => u.NormalizeWhitespace().ToString()), StringComparer.Ordinal);
        var wanted = withFileUsings ? ((CompilationUnitSyntax)Root).Usings.Select(u => u.WithoutTrivia()).ToList() : [];
        var scenarioNamespace = Scenario.ContainingNamespace;
        if (!scenarioNamespace.IsGlobalNamespace
            && !SymbolEqualityComparer.Default.Equals(scenarioNamespace, target.Type.ContainingNamespace))
            wanted.Add(SyntaxFactory.UsingDirective(SyntaxFactory.ParseName(scenarioNamespace.ToDisplayString())));
        foreach (var directive in wanted)
        {
            if (present.Add(directive.NormalizeWhitespace().ToString()))
                yield return directive.NormalizeWhitespace().WithTrailingTrivia(SyntaxFactory.ElasticCarriageReturnLineFeed)
                    .WithAdditionalAnnotations(Formatter.Annotation);
        }
    }

    /// <summary>Data flow across the moved statements, or null when they cannot stand alone in a step.</summary>
    private DataFlow? Analyze(List<StatementSyntax> statements)
    {
        var flow = Model.AnalyzeDataFlow(statements[0], statements[statements.Count - 1]);
        var control = Model.AnalyzeControlFlow(statements[0], statements[statements.Count - 1]);
        if (flow is not { Succeeded: true } || control is not { Succeeded: true }
            || control.ExitPoints.Length != 0 || !control.EndPointIsReachable
            || statements.Any(s => s.ContainsDirectives))
            return null;
        var declared = flow.VariablesDeclared;
        // A step gets copies: a write to a scenario local would be lost.
        if (flow.WrittenInside.Any(s => !declared.Contains(s, SymbolEqualityComparer.Default)))
            return null;
        if (flow.ReadInside.Any(s => s is IParameterSymbol { IsThis: true })
            || statements.Any(s => s.DescendantNodes().Any(n => n is ThisExpressionSyntax or BaseExpressionSyntax)
                || s.DescendantNodes().OfType<SimpleNameSyntax>().Any(UsesScenarioMember)))
            return null;

        var inputs = flow.ReadInside
            .Where(s => !declared.Contains(s, SymbolEqualityComparer.Default) && s is ILocalSymbol or IParameterSymbol)
            .Distinct<ISymbol>(SymbolEqualityComparer.Default)
            .OrderBy(s => s.Locations.FirstOrDefault()?.SourceSpan.Start ?? 0)
            .ToList();
        var outputs = declared
            .Where(s => flow.ReadOutside.Contains(s, SymbolEqualityComparer.Default) || flow.WrittenOutside.Contains(s, SymbolEqualityComparer.Default))
            .ToList();
        if (outputs.Count > 1 || outputs.Any(o => o is not ILocalSymbol { IsRef: false, IsConst: false })
            || inputs.Any(i => i is ILocalSymbol { IsRef: true } or IParameterSymbol { RefKind: not RefKind.None }))
            return null;
        var output = (ILocalSymbol?)outputs.FirstOrDefault();
        if (inputs.Select(TypeOf).Concat(output is null ? [] : [output.Type]).Any(t => !IsNameable(t)))
            return null;

        var isAsync = statements.Any(s => s.DescendantNodes(n => n is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax))
            .OfType<AwaitExpressionSyntax>().Any());
        return new DataFlow(inputs, output, isAsync);
    }

    /// <summary>An unqualified reference to the scenario class's own members, which a step cannot see.</summary>
    private bool UsesScenarioMember(SimpleNameSyntax name)
    {
        if (name.Parent is MemberAccessExpressionSyntax access && access.Name == name
            || name.Parent is MemberBindingExpressionSyntax or QualifiedNameSyntax or NameColonSyntax
            || name.Parent is AssignmentExpressionSyntax { Parent: InitializerExpressionSyntax } assignment && assignment.Left == name)
            return false;
        var symbol = Model.GetSymbolInfo(name).Symbol;
        if (symbol is null or ILocalSymbol or IParameterSymbol or IRangeVariableSymbol or ILabelSymbol or ITypeParameterSymbol
            || symbol.ContainingType is not { } owner)
            return false;
        for (var current = Scenario; current is not null; current = current.BaseType)
        {
            if (current.SpecialType == SpecialType.System_Object)
                break;
            if (SymbolEqualityComparer.Default.Equals(current, owner.OriginalDefinition) || SymbolEqualityComparer.Default.Equals(current, owner))
                return true;
        }
        return false;
    }

    private static ITypeSymbol TypeOf(ISymbol symbol) => symbol switch
    {
        ILocalSymbol local => local.Type,
        IParameterSymbol parameter => parameter.Type,
        _ => throw new InvalidOperationException(),
    };

    private static bool IsNameable(ITypeSymbol type) => type switch
    {
        { IsAnonymousType: true } or { IsRefLikeType: true } or IErrorTypeSymbol or IPointerTypeSymbol or IFunctionPointerTypeSymbol => false,
        IArrayTypeSymbol array => IsNameable(array.ElementType),
        INamedTypeSymbol named => named.TypeArguments.All(IsNameable),
        _ => true,
    };

    private static string FreshName(INamedTypeSymbol type)
    {
        bool Taken(string candidate)
        {
            for (var current = type; current is not null; current = current.BaseType)
                if (!current.GetMembers(candidate).IsEmpty || !current.GetTypeMembers(candidate).IsEmpty)
                    return true;
            return false;
        }

        var name = "NewStep";
        for (var n = 2; Taken(name); n++)
            name = "NewStep" + n;
        return name;
    }

    private static TypeSyntax TypeSyntaxFor(ITypeSymbol type)
        => SyntaxFactory.ParseTypeName(type.ToDisplayString(TypeFormat)).WithAdditionalAnnotations(Simplifier.Annotation);

    private static SyntaxToken Identifier(string name)
        => SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None || SyntaxFacts.GetContextualKeywordKind(name) == SyntaxKind.AwaitKeyword
            ? SyntaxFactory.Identifier(default, SyntaxKind.IdentifierToken, "@" + name, name, default)
            : SyntaxFactory.Identifier(name);

    private static MethodDeclarationSyntax StepMethod(string name, List<StatementSyntax> statements, DataFlow flow, string newline)
    {
        const string task = "global::System.Threading.Tasks.Task";
        var body = statements.ToList();
        // A comment above the first moved statement describes the scenario line, so it stays with the call;
        // a comment after the last stays there too.
        body[0] = body[0].WithLeadingTrivia(SyntaxFactory.ElasticMarker);
        body[body.Count - 1] = body[body.Count - 1].WithTrailingTrivia(SyntaxFactory.ElasticCarriageReturnLineFeed);
        var result = flow.Output is { } output ? Identifier(output.Name).Text : null;
        var returnStatement = (flow.IsAsync, result) switch
        {
            (true, null) => null,
            (true, _) => "return " + result + ";",
            (false, null) => "return " + task + ".CompletedTask;",
            (false, _) => "return " + task + ".FromResult(" + result + ");",
        };
        if (returnStatement is not null)
        {
            body.Add(SyntaxFactory.ParseStatement(returnStatement)
                .WithLeadingTrivia(SyntaxFactory.ElasticMarker).WithTrailingTrivia(SyntaxFactory.ElasticCarriageReturnLineFeed)
                .WithAdditionalAnnotations(Simplifier.Annotation));
        }

        var returnType = SyntaxFactory.ParseTypeName(flow.Output is null ? task : task + "<" + flow.Output.Type.ToDisplayString(TypeFormat) + ">");
        var modifiers = SyntaxFactory.TokenList(SyntaxFactory.Token(SyntaxKind.PublicKeyword));
        if (flow.IsAsync)
            modifiers = modifiers.Add(SyntaxFactory.Token(SyntaxKind.AsyncKeyword));
        return SyntaxFactory.MethodDeclaration(returnType.WithAdditionalAnnotations(Simplifier.Annotation),
                SyntaxFactory.Identifier(name).WithAdditionalAnnotations(RenameAnnotation.Create()))
            .WithModifiers(modifiers)
            .WithParameterList(SyntaxFactory.ParameterList(SyntaxFactory.SeparatedList(flow.Inputs.Select(input =>
                SyntaxFactory.Parameter(Identifier(input.Name)).WithType(TypeSyntaxFor(TypeOf(input)))))))
            .WithBody(SyntaxFactory.Block(body))
            .WithLeadingTrivia(SyntaxFactory.EndOfLine(newline))
            .WithAdditionalAnnotations(Formatter.Annotation);
    }

    private static StatementSyntax Call(string phase, string name, DataFlow flow, List<StatementSyntax> statements)
    {
        var awaited = SyntaxFactory.AwaitExpression(SyntaxFactory.InvocationExpression(
            SyntaxFactory.MemberAccessExpression(SyntaxKind.SimpleMemberAccessExpression,
                SyntaxFactory.IdentifierName(phase), SyntaxFactory.IdentifierName(name)),
            SyntaxFactory.ArgumentList(SyntaxFactory.SeparatedList(flow.Inputs.Select(input =>
                SyntaxFactory.Argument(SyntaxFactory.IdentifierName(Identifier(input.Name))))))));
        StatementSyntax call = flow.Output is not { } output
            ? SyntaxFactory.ExpressionStatement(awaited)
            : SyntaxFactory.LocalDeclarationStatement(SyntaxFactory.VariableDeclaration(DeclaredType(output, statements),
                SyntaxFactory.SingletonSeparatedList(SyntaxFactory.VariableDeclarator(Identifier(output.Name))
                    .WithInitializer(SyntaxFactory.EqualsValueClause(awaited)))));
        call = call.NormalizeWhitespace();
        var nameToken = call.DescendantNodes().OfType<MemberAccessExpressionSyntax>().First().Name.Identifier;
        call = call.ReplaceToken(nameToken, nameToken.WithAdditionalAnnotations(RenameAnnotation.Create()));
        return call.WithLeadingTrivia(statements[0].GetLeadingTrivia())
            .WithTrailingTrivia(statements[statements.Count - 1].GetTrailingTrivia());
    }

    /// <summary>The output keeps how the scenario declared it: <c>var</c>, or its written type.</summary>
    private static TypeSyntax DeclaredType(ILocalSymbol output, List<StatementSyntax> statements)
    {
        var declaration = statements.OfType<LocalDeclarationStatementSyntax>()
            .Select(s => s.Declaration)
            .FirstOrDefault(d => d.Variables.Any(v => v.Identifier.ValueText == output.Name));
        return declaration is null || declaration.Type.IsVar
            ? SyntaxFactory.IdentifierName("var")
            : declaration.Type.WithoutTrivia();
    }

    /// <summary>Statements the scenario parser reports as RAUN002 rather than lowering or refusing otherwise.</summary>
    private static bool IsPlain(StatementSyntax statement) => statement switch
    {
        ExpressionStatementSyntax expression => expression.Expression is not (AwaitExpressionSyntax
            or AssignmentExpressionSyntax { Right: AwaitExpressionSyntax }),
        LocalDeclarationStatementSyntax local => IsMovable(local)
            && (local.Declaration.Variables.Count != 1
                || local.Declaration.Variables[0].Initializer is { Value: not AwaitExpressionSyntax }),
        _ => false,
    };

    private static bool IsMovable(StatementSyntax statement)
        => statement is not LocalDeclarationStatementSyntax local
            || local.UsingKeyword.IsKind(SyntaxKind.None) && !local.IsConst;

    private static async Task<IReadOnlyList<PhaseTarget>> PhaseTargetsAsync(Document document, Compilation compilation,
        INamedTypeSymbol scenario, CancellationToken cancellationToken)
    {
        var phase = compilation.GetTypeByMetadataName("Raun.Phase");
        var targets = new List<PhaseTarget>();
        if (phase is null)
            return targets;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var current = scenario; current is not null; current = current.BaseType)
        {
            foreach (var property in current.GetMembers().OfType<IPropertySymbol>())
            {
                if (!seen.Add(property.Name) || property.IsStatic || property.IsIndexer || property.GetMethod is null
                    || property.DeclaredAccessibility != Accessibility.Public
                    || property.Type is not INamedTypeSymbol { TypeKind: TypeKind.Class } type || !DerivesFrom(type, phase))
                    continue;
                foreach (var reference in type.DeclaringSyntaxReferences)
                {
                    var stepDocument = document.Project.GetDocument(reference.SyntaxTree);
                    if (stepDocument is null
                        || !await ResourceEditSafety.IsEditableAsync(stepDocument, cancellationToken).ConfigureAwait(false)
                        || await reference.GetSyntaxAsync(cancellationToken).ConfigureAwait(false) is not ClassDeclarationSyntax declaration)
                        continue;
                    targets.Add(new PhaseTarget(property, type, stepDocument, declaration));
                    break;
                }
            }
        }
        return targets;
    }

    private static bool DerivesFrom(INamedTypeSymbol type, INamedTypeSymbol expected)
    {
        for (var current = type.BaseType; current is not null; current = current.BaseType)
            if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, expected))
                return true;
        return false;
    }

    internal sealed class StatementRun(int start, int count, bool isRun)
    {
        internal int Start { get; } = start;
        internal int Count { get; } = count;
        internal bool IsRun { get; } = isRun;
    }

    internal sealed class PhaseTarget(IPropertySymbol property, INamedTypeSymbol type, Document document, ClassDeclarationSyntax declaration)
    {
        internal IPropertySymbol Property { get; } = property;
        internal INamedTypeSymbol Type { get; } = type;
        internal Document Document { get; } = document;
        internal ClassDeclarationSyntax Declaration { get; } = declaration;
    }

    private sealed class DataFlow(IReadOnlyList<ISymbol> inputs, ILocalSymbol? output, bool isAsync)
    {
        internal IReadOnlyList<ISymbol> Inputs { get; } = inputs;
        internal ILocalSymbol? Output { get; } = output;
        internal bool IsAsync { get; } = isAsync;
    }
}
