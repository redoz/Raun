using System.Collections.Immutable;
using System.Composition;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;

namespace Raun.CodeFixes;

/// <summary>Makes step-class state that is only set while the instance is built immutable (RAUN022).</summary>
/// <remarks>
/// A field becomes readonly and an auto property loses its setter, but only when every write in the
/// solution is the member's initializer or a constructor of its own class acting on the instance under
/// construction (the static constructor for static state). A write in a method, another type, a lambda or
/// local function, or through ref/out anywhere else keeps the member as it is: the state really is
/// mutable, and moving it to the world or a step result is the author's call.
/// </remarks>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(MakeStepStateReadonlyCodeFixProvider)), Shared]
public sealed class MakeStepStateReadonlyCodeFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds => ["RAUN022"];

    // Each member needs its own solution-wide write search; a batch could act on stale results.
    public override FixAllProvider? GetFixAllProvider() => null;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var state = await GetStateAsync(context.Document, context.Span, context.CancellationToken).ConfigureAwait(false);
        if (state is null)
            return;
        var names = string.Join(", ", state.Members.Select(member => $"'{member.Name}'"));
        var title = state.Property is not null ? $"Make {names} get-only" : $"Make {names} readonly";
        context.RegisterCodeFix(CodeAction.Create(title,
            cancellationToken => ApplyAsync(context.Document, context.Span, cancellationToken),
            $"Raun.MakeReadonly:{state.Members[0].GetDocumentationCommentId()}"), context.Diagnostics);
    }

    private static async Task<Solution> ApplyAsync(Document original, TextSpan span, CancellationToken cancellationToken)
    {
        var solution = original.Project.Solution.Workspace.CurrentSolution;
        var document = solution.GetDocument(original.Id) ?? original;
        // A saved action must not act on a different member after intervening edits.
        if (!(await original.GetTextAsync(cancellationToken).ConfigureAwait(false)).ContentEquals(
                await document.GetTextAsync(cancellationToken).ConfigureAwait(false)))
            return document.Project.Solution;
        var state = await GetStateAsync(document, span, cancellationToken).ConfigureAwait(false);
        if (state is null)
            return document.Project.Solution;
        SyntaxNode root = state.Root;
        if (state.Property is { } property)
        {
            var setter = property.AccessorList!.Accessors.Single(accessor => accessor.IsKind(SyntaxKind.SetAccessorDeclaration));
            root = root.ReplaceNode(property.AccessorList, property.AccessorList.WithAccessors(property.AccessorList.Accessors.Remove(setter)));
        }
        else
            root = root.ReplaceNode(state.Field!, AddReadonly(state.Field!));
        var changed = document.WithSyntaxRoot(root).Project.Solution;
        // Every project that mentions the member must compile as well as it did before.
        foreach (var projectId in state.Projects)
        {
            var before = await document.Project.Solution.GetProject(projectId)!.GetCompilationAsync(cancellationToken).ConfigureAwait(false);
            var after = await changed.GetProject(projectId)!.GetCompilationAsync(cancellationToken).ConfigureAwait(false);
            if (before is null || after is null || ResourceEditSafety.IntroducesCompilerErrors(before, after, cancellationToken))
                return document.Project.Solution;
        }
        return changed;
    }

    private static FieldDeclarationSyntax AddReadonly(FieldDeclarationSyntax field)
    {
        var modifiers = field.Modifiers;
        if (modifiers.Count == 0)
            return field.WithoutLeadingTrivia().WithModifiers(SyntaxFactory.TokenList(
                SyntaxFactory.Token(field.GetLeadingTrivia(), SyntaxKind.ReadOnlyKeyword, SyntaxFactory.TriviaList(SyntaxFactory.Space))));
        // Keep the conventional order: accessibility, static and new come first.
        var index = 0;
        while (index < modifiers.Count && modifiers[index].Kind() is SyntaxKind.PublicKeyword or SyntaxKind.PrivateKeyword
                   or SyntaxKind.ProtectedKeyword or SyntaxKind.InternalKeyword or SyntaxKind.StaticKeyword or SyntaxKind.NewKeyword)
            index++;
        var token = SyntaxFactory.Token(SyntaxKind.ReadOnlyKeyword).WithTrailingTrivia(SyntaxFactory.Space);
        return field.WithModifiers(modifiers.Insert(index, token));
    }

    private static async Task<MemberState?> GetStateAsync(Document document, TextSpan span, CancellationToken cancellationToken)
    {
        if (!await ResourceEditSafety.IsEditableAsync(document, cancellationToken).ConfigureAwait(false))
            return null;
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        var model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || model is null)
            return null;
        var node = root.FindNode(span);
        ImmutableArray<ISymbol> members;
        FieldDeclarationSyntax? field = null;
        PropertyDeclarationSyntax? property = null;
        if (node.FirstAncestorOrSelf<VariableDeclaratorSyntax>() is { Parent.Parent: FieldDeclarationSyntax declaration })
        {
            if (declaration.Modifiers.Any(m => m.Kind() is SyntaxKind.VolatileKeyword or SyntaxKind.ReadOnlyKeyword
                    or SyntaxKind.ConstKeyword or SyntaxKind.FixedKeyword))
                return null;
            field = declaration;
            members = [.. declaration.Declaration.Variables.Select(variable => model.GetDeclaredSymbol(variable, cancellationToken)!)];
            if (members.OfType<IFieldSymbol>().Any(symbol => !Immutable(symbol.Type)))
                return null; // A readonly struct field is copied before every mutation; calls would silently change meaning.
            if (members.OfType<IFieldSymbol>().Any(symbol => symbol.IsRequired))
                return null; // A required member must stay settable.
        }
        else if (node is PropertyDeclarationSyntax { AccessorList: { } accessors } declared
                 && declared.Identifier.Span.IntersectsWith(span)
                 && accessors.Accessors.All(accessor => accessor.Body is null && accessor.ExpressionBody is null)
                 && accessors.Accessors.Any(accessor => accessor.IsKind(SyntaxKind.GetAccessorDeclaration))
                 && accessors.Accessors.Any(accessor => accessor.IsKind(SyntaxKind.SetAccessorDeclaration))
                 && model.GetDeclaredSymbol(declared, cancellationToken) is { IsVirtual: false, IsOverride: false, IsAbstract: false,
                     IsRequired: false, ExplicitInterfaceImplementations.Length: 0 } symbol
                 && !ImplementsASetter(symbol))
        {
            property = declared;
            members = [symbol];
        }
        else
            return null;

        if (!ResourceEditSafety.IsStepClass(members[0].ContainingType, model.Compilation))
            return null;

        var projects = new HashSet<ProjectId> { document.Project.Id };
        foreach (var member in members)
        {
            var references = await SymbolFinder.FindReferencesAsync(member, document.Project.Solution, cancellationToken).ConfigureAwait(false);
            foreach (var location in references.SelectMany(reference => reference.Locations))
            {
                projects.Add(location.Document.Project.Id);
                if (!await IsConstructionOrReadAsync(location, member, cancellationToken).ConfigureAwait(false))
                    return null;
            }
        }
        return new MemberState(root, field, property, members, [.. projects]);
    }

    // An interface whose property has a setter needs this one to keep it.
    private static bool ImplementsASetter(IPropertySymbol property)
        => property.ContainingType.AllInterfaces
            .SelectMany(contract => contract.GetMembers(property.Name).OfType<IPropertySymbol>())
            .Any(member => member.SetMethod is not null && SymbolEqualityComparer.Default.Equals(
                property.ContainingType.FindImplementationForInterfaceMember(member), property));

    private static bool Immutable(ITypeSymbol type)
        => type.IsReferenceType || type.TypeKind is TypeKind.Enum or TypeKind.Pointer || type.SpecialType != SpecialType.None || type.IsReadOnly;

    // True when the reference only reads the member, or writes it while its own class is being built.
    private static async Task<bool> IsConstructionOrReadAsync(ReferenceLocation location, ISymbol member, CancellationToken cancellationToken)
    {
        if (location.IsImplicit || location.IsCandidateLocation)
            return false;
        var root = await location.Document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        var model = await location.Document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || model is null)
            return false;
        var name = root.FindNode(location.Location.SourceSpan, getInnermostNodeForTie: true);
        if (name.Ancestors().Any(ancestor => ancestor is CrefSyntax))
            return true;
        var expression = name.Parent is MemberAccessExpressionSyntax access && access.Name == name ? access
            : name.Parent is MemberBindingExpressionSyntax binding ? binding : name;
        var operation = model.GetOperation(expression, cancellationToken);
        if (operation is null)
            return false;
        for (var ancestor = operation.Parent; ancestor is not null; ancestor = ancestor.Parent)
            if (ancestor is INameOfOperation)
                return true;
        if (!IsWrite(operation, expression))
            return true;
        // Construction: a constructor of the member's own class, of matching staticness, acting on itself.
        for (var current = expression.Parent; current is not null; current = current.Parent)
        {
            if (current is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)
                return false;
            if (current is ConstructorDeclarationSyntax constructor)
            {
                return model.GetDeclaredSymbol(constructor, cancellationToken) is { } built
                    && SymbolEqualityComparer.Default.Equals(built.ContainingType, member.ContainingType)
                    && built.IsStatic == member.IsStatic
                    && (member.IsStatic || Receiver(operation) is IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance });
            }
            if (current is MemberDeclarationSyntax)
                return false;
        }
        return false;
    }

    private static IOperation? Receiver(IOperation operation) => operation switch
    {
        IFieldReferenceOperation field => field.Instance,
        IPropertyReferenceOperation property => property.Instance,
        _ => null,
    };

    private static bool IsWrite(IOperation operation, SyntaxNode syntax)
    {
        if (syntax.Parent is RefExpressionSyntax)
            return true;
        var child = operation;
        var parent = operation.Parent;
        while (parent is ITupleOperation)
        {
            child = parent;
            parent = parent.Parent;
        }
        return parent switch
        {
            IAssignmentOperation assignment => assignment.Target == child, // deconstruction included
            IIncrementOrDecrementOperation => true,
            IAddressOfOperation => true,
            IArgumentOperation argument => argument.Parameter?.RefKind is RefKind.Ref or RefKind.Out,
            _ => false,
        };
    }

    private sealed class MemberState(SyntaxNode root, FieldDeclarationSyntax? field, PropertyDeclarationSyntax? property,
        ImmutableArray<ISymbol> members, ImmutableArray<ProjectId> projects)
    {
        internal SyntaxNode Root { get; } = root;
        internal FieldDeclarationSyntax? Field { get; } = field;
        internal PropertyDeclarationSyntax? Property { get; } = property;
        internal ImmutableArray<ISymbol> Members { get; } = members;
        internal ImmutableArray<ProjectId> Projects { get; } = projects;
    }
}
