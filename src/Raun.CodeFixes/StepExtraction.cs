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

    private StepExtraction(Document document, SyntaxNode root, SemanticModel model, SyntaxNode container,
        IReadOnlyList<StatementSyntax> statements, INamedTypeSymbol scenario, IReadOnlyList<PhaseTarget> targets,
        IReadOnlyList<StatementRun> runs)
    {
        Document = document;
        Root = root;
        Model = model;
        Container = container;
        Statements = statements;
        Scenario = scenario;
        Targets = targets;
        Runs = runs;
    }

    internal Document Document { get; }
    internal SyntaxNode Root { get; }
    internal SemanticModel Model { get; }

    /// <summary>What holds the moved statements: a block, a switch section, or a braceless if/else arm
    /// (the statement itself, then the only one).</summary>
    private SyntaxNode Container { get; }

    private IReadOnlyList<StatementSyntax> Statements { get; }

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
            || Holder(statement) is not ({ } container, { } statements)
            || statement.FirstAncestorOrSelf<MemberDeclarationSyntax>() is not MethodDeclarationSyntax method
            || statement.Ancestors().TakeWhile(a => a != method).Any(a => a is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax))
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

        var index = statements.ToList().IndexOf(statement);
        var first = index;
        var last = index;
        while (first > 0 && IsPlain(statements[first - 1]))
            first--;
        while (last < statements.Count - 1 && IsPlain(statements[last + 1]))
            last++;
        var runs = new List<StatementRun> { new(index, 1, isRun: false) };
        if (last > first)
            runs.Add(new StatementRun(first, last - first + 1, isRun: true));
        return new StepExtraction(document, root, model, container, statements, scenarioMethod.ContainingType, targets, runs);
    }

    /// <summary>
    /// Where a statement sits: a block's or a switch section's list, or alone as a braceless if/else arm.
    /// A braceless arm holds one expression statement, and takes back the one awaited call.
    /// </summary>
    private static (SyntaxNode Container, IReadOnlyList<StatementSyntax> Statements)? Holder(StatementSyntax statement)
        => statement.Parent switch
        {
            BlockSyntax block => (block, block.Statements),
            SwitchSectionSyntax section => (section, section.Statements),
            IfStatementSyntax or ElseClauseSyntax when statement is ExpressionStatementSyntax => (statement, new[] { statement }),
            _ => null,
        };

    /// <summary>Whether the move can be offered: the checks that need no edited compilation. Whether the
    /// edit compiles is only known on applying it, which then leaves the code as it was.</summary>
    internal bool CanMove(StatementRun run, string phase)
    {
        var target = Targets.First(t => t.Property.Name == phase);
        return !target.Declaration.Span.Contains(Container.Span) && Analyze(StatementsOf(run)) is not null;
    }

    private List<StatementSyntax> StatementsOf(StatementRun run) => Statements.Skip(run.Start).Take(run.Count).ToList();

    private SyntaxNode Replace(StatementRun run, StatementSyntax call)
    {
        var kept = Statements.Where((_, i) => i < run.Start || i >= run.Start + run.Count).ToList();
        kept.Insert(run.Start, call);
        return Container switch
        {
            BlockSyntax block => block.WithStatements(SyntaxFactory.List(kept)),
            SwitchSectionSyntax section => section.WithStatements(SyntaxFactory.List(kept)),
            _ => call,
        };
    }

    /// <summary>
    /// The edited solution, or null when the move does not stand: it cannot be made, or it would add a
    /// compiler error to the scenario's file or the step class's.
    /// </summary>
    internal async Task<Solution?> MoveAsync(StatementRun run, string phase, CancellationToken cancellationToken)
    {
        var target = Targets.First(t => t.Property.Name == phase);
        var statements = StatementsOf(run);
        var flow = Analyze(statements);
        if (flow is null || target.Declaration.Span.Contains(Container.Span))
            return null;

        // Every name is written out in full where it was bound, so the step's file cannot bind it to
        // anything else; the simplifier then shortens each only as far as it still binds the same there.
        var expanded = new List<StatementSyntax>();
        foreach (var statement in statements)
        {
            expanded.Add(await Simplifier.ExpandAsync(statement, Document, cancellationToken: cancellationToken).ConfigureAwait(false));
        }

        var name = FreshName(target.Type);
        var newline = (await Document.GetTextAsync(cancellationToken).ConfigureAwait(false)).ToString().Contains("\r\n") ? "\r\n" : "\n";
        var method = StepMethod(name, expanded, flow, newline);
        var replaced = Replace(run, Call(phase, name, flow, statements));
        var solution = Document.Project.Solution;
        Solution changed;
        if (target.Document.Id == Document.Id)
        {
            changed = solution.WithDocumentSyntaxRoot(Document.Id, Root.ReplaceNodes(new[] { Container, target.Declaration },
                (original, _) => original == Container ? replaced : target.Declaration.AddMembers(method)));
        }
        else
        {
            var stepRoot = (await target.Document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false))!;
            changed = solution.WithDocumentSyntaxRoot(Document.Id, Root.ReplaceNode(Container, replaced))
                .WithDocumentSyntaxRoot(target.Document.Id, stepRoot.ReplaceNode(target.Declaration, target.Declaration.AddMembers(method)));
        }
        var stepDocument = changed.GetDocument(target.Document.Id)!;
        stepDocument = await Simplifier.ReduceAsync(stepDocument, Simplifier.Annotation, cancellationToken: cancellationToken).ConfigureAwait(false);
        changed = stepDocument.Project.Solution;
        return await IntroducesErrorsAsync(changed, target.Document, cancellationToken).ConfigureAwait(false) ? null : changed;
    }

    /// <summary>Whether the edit adds a compiler error to a file it touched. Only those files are bound,
    /// not the whole compilation.</summary>
    private async Task<bool> IntroducesErrorsAsync(Solution changed, Document stepDocument, CancellationToken cancellationToken)
    {
        foreach (var before in stepDocument.Id == Document.Id ? new[] { Document } : new[] { Document, stepDocument })
        {
            var after = changed.GetDocument(before.Id);
            var oldModel = await before.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
            var newModel = after is null ? null : await after.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
            if (oldModel is null || newModel is null
                || IntroducesErrors(oldModel.GetDiagnostics(cancellationToken: cancellationToken), newModel.GetDiagnostics(cancellationToken: cancellationToken)))
                return true;
        }
        return false;
    }

    /// <summary>Errors compared as a multiset of id and message, so moved code keeps the errors it had.</summary>
    private static bool IntroducesErrors(IEnumerable<Diagnostic> before, IEnumerable<Diagnostic> after)
    {
        static IEnumerable<IGrouping<(string, string), Diagnostic>> Errors(IEnumerable<Diagnostic> diagnostics)
            => diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
                .GroupBy(d => (d.Id, d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)));
        var old = Errors(before).ToDictionary(g => g.Key, g => g.Count());
        return Errors(after).Any(g => !old.TryGetValue(g.Key, out var count) || g.Count() > count);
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
        return new DataFlow(inputs, [.. inputs.Select(i => InputType(i, statements))],
            output, output is null ? null : OutputType(output, statements), isAsync);
    }

    /// <summary>
    /// A parameter's type. A <c>var</c> local of reference type is declared nullable whatever it holds, so it
    /// takes its flow state where the moved code first reads it: not null there, no <c>?</c>. A type the
    /// scenario wrote out is kept as written.
    /// </summary>
    private ITypeSymbol InputType(ISymbol input, List<StatementSyntax> statements)
    {
        var type = TypeOf(input);
        if (input is not ILocalSymbol local || !IsImplicitlyNullable(local))
            return type;
        var read = statements.SelectMany(s => s.DescendantNodes()).OfType<IdentifierNameSyntax>()
            .FirstOrDefault(n => n.Identifier.ValueText == local.Name
                && SymbolEqualityComparer.Default.Equals(Model.GetSymbolInfo(n).Symbol, local));
        return read is not null && Model.GetTypeInfo(read).Nullability.FlowState == NullableFlowState.NotNull
            ? type.WithNullableAnnotation(NullableAnnotation.NotAnnotated)
            : type;
    }

    /// <summary>
    /// The step's result type. A <c>var</c> local of reference type returns its initializer's flow state,
    /// as long as nothing in the moved code assigns it again; a type the scenario wrote out is kept as written.
    /// </summary>
    private ITypeSymbol OutputType(ILocalSymbol output, List<StatementSyntax> statements)
    {
        if (!IsImplicitlyNullable(output))
            return output.Type;
        var index = statements.FindIndex(s => s is LocalDeclarationStatementSyntax local
            && local.Declaration.Variables.Any(v => v.Identifier.ValueText == output.Name));
        if (index < 0
            || ((LocalDeclarationStatementSyntax)statements[index]).Declaration.Variables
                .First(v => v.Identifier.ValueText == output.Name).Initializer is not { } initializer
            || Model.GetTypeInfo(initializer.Value).Nullability.FlowState != NullableFlowState.NotNull)
            return output.Type;
        if (index < statements.Count - 1)
        {
            var later = Model.AnalyzeDataFlow(statements[index + 1], statements[statements.Count - 1]);
            if (later is not { Succeeded: true } || later.WrittenInside.Contains(output, SymbolEqualityComparer.Default))
                return output.Type;
        }
        return output.Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
    }

    /// <summary>A local whose <c>?</c> comes from being declared <c>var</c>, not from what the scenario wrote.</summary>
    private static bool IsImplicitlyNullable(ILocalSymbol local)
        => local.Type.NullableAnnotation == NullableAnnotation.Annotated && !local.Type.IsValueType
            && local.DeclaringSyntaxReferences.Select(r => r.GetSyntax()).FirstOrDefault() switch
            {
                VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax declaration } => declaration.Type.IsVar,
                SingleVariableDesignationSyntax designation => designation.Parent switch
                {
                    DeclarationExpressionSyntax expression => expression.Type.IsVar,
                    DeclarationPatternSyntax pattern => pattern.Type.IsVar,
                    VarPatternSyntax or ParenthesizedVariableDesignationSyntax => true,
                    _ => false,
                },
                _ => false,
            };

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

        var returnType = SyntaxFactory.ParseTypeName(flow.Output is null ? task : task + "<" + flow.OutputType!.ToDisplayString(TypeFormat) + ">");
        var modifiers = SyntaxFactory.TokenList(SyntaxFactory.Token(SyntaxKind.PublicKeyword));
        if (flow.IsAsync)
            modifiers = modifiers.Add(SyntaxFactory.Token(SyntaxKind.AsyncKeyword));
        return SyntaxFactory.MethodDeclaration(returnType.WithAdditionalAnnotations(Simplifier.Annotation),
                SyntaxFactory.Identifier(name).WithAdditionalAnnotations(RenameAnnotation.Create()))
            .WithModifiers(modifiers)
            .WithParameterList(SyntaxFactory.ParameterList(SyntaxFactory.SeparatedList(flow.Inputs.Select((input, i) =>
                SyntaxFactory.Parameter(Identifier(input.Name)).WithType(TypeSyntaxFor(flow.InputTypes[i]))))))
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

    private sealed class DataFlow(IReadOnlyList<ISymbol> inputs, IReadOnlyList<ITypeSymbol> inputTypes,
        ILocalSymbol? output, ITypeSymbol? outputType, bool isAsync)
    {
        internal IReadOnlyList<ISymbol> Inputs { get; } = inputs;

        /// <summary>Each input's parameter type, in the order of <see cref="Inputs"/>.</summary>
        internal IReadOnlyList<ITypeSymbol> InputTypes { get; } = inputTypes;
        internal ILocalSymbol? Output { get; } = output;

        /// <summary>The step's result type, when there is an output.</summary>
        internal ITypeSymbol? OutputType { get; } = outputType;
        internal bool IsAsync { get; } = isAsync;
    }
}
