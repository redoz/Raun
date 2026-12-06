using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace Raun.Generator.Syntax;

/// <summary>
/// Builds the <see cref="TypeSyntax"/> for a symbol the way
/// <see cref="SymbolDisplayFormat.FullyQualifiedFormat"/> would print it — <c>global::</c>-rooted,
/// special types as keywords, keyword identifiers escaped — without ever going through text.
/// </summary>
/// <remarks>
/// <see cref="From"/> drops a reference type's own nullable annotation. The generated file is
/// <c>#nullable enable</c>, and reading a step's result as <c>string?</c> would let maybe-null state
/// flow into code the consumer compiles, which can warn — and warn as an error — in a build the
/// consumer never changed. An annotation INSIDE the type is part of what type it is: a
/// <c>List&lt;string?&gt;</c> is not a <c>List&lt;string&gt;</c> to the compiler, which warns when
/// one is passed for the other. Nullable VALUE types (<c>System.Nullable&lt;T&gt;</c>) are always
/// <c>T?</c>.
/// </remarks>
internal static class TypeSyntaxFactory
{
    /// <summary>The C# keyword for each special type that has one, as <c>UseSpecialTypes</c> prints it.</summary>
    private static readonly Dictionary<SpecialType, SyntaxKind> Keywords = new()
    {
        [SpecialType.System_Object] = SyntaxKind.ObjectKeyword,
        [SpecialType.System_Void] = SyntaxKind.VoidKeyword,
        [SpecialType.System_Boolean] = SyntaxKind.BoolKeyword,
        [SpecialType.System_Char] = SyntaxKind.CharKeyword,
        [SpecialType.System_SByte] = SyntaxKind.SByteKeyword,
        [SpecialType.System_Byte] = SyntaxKind.ByteKeyword,
        [SpecialType.System_Int16] = SyntaxKind.ShortKeyword,
        [SpecialType.System_UInt16] = SyntaxKind.UShortKeyword,
        [SpecialType.System_Int32] = SyntaxKind.IntKeyword,
        [SpecialType.System_UInt32] = SyntaxKind.UIntKeyword,
        [SpecialType.System_Int64] = SyntaxKind.LongKeyword,
        [SpecialType.System_UInt64] = SyntaxKind.ULongKeyword,
        [SpecialType.System_Decimal] = SyntaxKind.DecimalKeyword,
        [SpecialType.System_Single] = SyntaxKind.FloatKeyword,
        [SpecialType.System_Double] = SyntaxKind.DoubleKeyword,
        [SpecialType.System_String] = SyntaxKind.StringKeyword,
    };

    /// <summary>The fully-qualified syntax for <paramref name="type"/>.</summary>
    /// <exception cref="NotSupportedException">The type has no representable form here (pointers,
    /// function pointers); the generator reports it as RAUN000 rather than emitting nonsense.</exception>
    public static TypeSyntax From(ITypeSymbol type)
        => type switch
        {
            IArrayTypeSymbol array => FromArray(array),
            IDynamicTypeSymbol => IdentifierName("dynamic"),
            ITypeParameterSymbol parameter => IdentifierName(Name(parameter.Name)),
            INamedTypeSymbol named => FromNamed(named),
            _ => throw new NotSupportedException(
                "cannot build syntax for " + type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)
                    + " (" + type.Kind + ")"),
        };

    /// <summary><see cref="From"/> with the type's own nullable annotation, for a value that is declared
    /// with it: a captured argument, or a type inside another.</summary>
    public static TypeSyntax FromAnnotated(ITypeSymbol type)
        => IsAnnotated(type) ? NullableType(From(type)) : From(type);

    private static bool IsAnnotated(ITypeSymbol type)
        => type is { IsReferenceType: true, NullableAnnotation: NullableAnnotation.Annotated };

    /// <summary><paramref name="name"/>, a simple name written for <paramref name="type"/>, qualified
    /// with what contains the type. The name keeps its type arguments as written, so <c>List&lt;&gt;</c>
    /// stays open.</summary>
    public static NameSyntax Qualify(INamedTypeSymbol type, SimpleNameSyntax name)
        => type.ContainingType is { } container
            ? QualifiedName(QualifiedFor(container), name)
            : Rooted(type.ContainingNamespace, name);

    /// <summary>
    /// <c>a.b.c</c> for a namespace symbol — the unrooted form a using directive takes, built from the
    /// symbol chain with the same identifier escaping as a type name (<c>@class.@event</c>).
    /// </summary>
    /// <exception cref="NotSupportedException">The global namespace, which has no name to import.</exception>
    public static NameSyntax NamespaceName(INamespaceSymbol @namespace)
    {
        var parts = NamespaceParts(@namespace);
        if (parts.Count == 0)
        {
            throw new NotSupportedException("the global namespace has no name to build");
        }

        NameSyntax name = IdentifierName(Name(parts[0]));
        for (var i = 1; i < parts.Count; i++)
        {
            name = QualifiedName(name, IdentifierName(Name(parts[i])));
        }

        return name;
    }

    /// <summary><c>global::a.b.c</c> for a namespace symbol — the rooted form an expression needs, so
    /// the name means the same thing wherever the expression is re-hosted.</summary>
    /// <exception cref="NotSupportedException">The global namespace, which cannot be named in an expression.</exception>
    public static NameSyntax GlobalNamespaceName(INamespaceSymbol @namespace)
    {
        var parts = NamespaceParts(@namespace);
        if (parts.Count == 0)
        {
            throw new NotSupportedException("the global namespace has no name to build");
        }

        NameSyntax name = AliasQualifiedName(GlobalAlias, IdentifierName(Name(parts[0])));
        for (var i = 1; i < parts.Count; i++)
        {
            name = QualifiedName(name, IdentifierName(Name(parts[i])));
        }

        return name;
    }

    private static TypeSyntax FromNamed(INamedTypeSymbol named)
    {
        if (Keywords.TryGetValue(named.SpecialType, out var keyword))
        {
            return PredefinedType(Token(keyword));
        }

        // int? / Patient? — Nullable<T> is spelled with the suffix, never by name.
        if (named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
            && named.TypeArguments.Length == 1)
        {
            return NullableType(From(named.TypeArguments[0]));
        }

        if (named.IsTupleType)
        {
            return FromTuple(named);
        }

        return QualifiedFor(named);
    }

    /// <summary>(A, B) / (A first, B second) — element names only when the source spelled them.</summary>
    private static TupleTypeSyntax FromTuple(INamedTypeSymbol tuple)
    {
        var elements = tuple.TupleElements.Select(element =>
        {
            var declared = TupleElement(FromAnnotated(element.Type));
            return element.IsExplicitlyNamedTupleElement
                ? declared.WithIdentifier(Name(element.Name))
                : declared;
        });

        return TupleType(SeparatedList(elements));
    }

    /// <summary>T[], T[][], T[,]. The ranks of nested arrays read outermost first on one element type,
    /// so <c>T[][,]</c> is an array of <c>T[,]</c>. An annotated inner array is an element type of its
    /// own: in <c>T[,]?[]</c> the outer rank comes last.</summary>
    private static ArrayTypeSyntax FromArray(IArrayTypeSymbol array)
    {
        var ranks = new List<ArrayRankSpecifierSyntax> { RankOf(array) };
        var element = array.ElementType;
        while (element is IArrayTypeSymbol nested && !IsAnnotated(nested))
        {
            ranks.Add(RankOf(nested));
            element = nested.ElementType;
        }

        return ArrayType(FromAnnotated(element)).WithRankSpecifiers(List(ranks));
    }

    private static ArrayRankSpecifierSyntax RankOf(IArrayTypeSymbol array)
        => ArrayRankSpecifier(SeparatedList<ExpressionSyntax>(
            Enumerable.Repeat((ExpressionSyntax)OmittedArraySizeExpression(), array.Rank)));

    /// <summary>global::Ns.Outer&lt;T&gt;.Inner — containing types, then the namespace chain.</summary>
    private static NameSyntax QualifiedFor(INamedTypeSymbol named) => Qualify(named, SimpleFor(named));

    private static SimpleNameSyntax SimpleFor(INamedTypeSymbol named)
        => named.TypeArguments.Length == 0
            ? IdentifierName(Name(named.Name))
            : GenericName(Name(named.Name))
                .WithTypeArgumentList(TypeArgumentList(SeparatedList(named.TypeArguments.Select(
                    argument => named.IsUnboundGenericType ? OmittedTypeArgument() : FromAnnotated(argument)))));

    /// <summary>Prefixes <paramref name="simple"/> with <c>global::</c> and the namespace chain.</summary>
    private static NameSyntax Rooted(INamespaceSymbol? containing, SimpleNameSyntax simple)
    {
        var namespaces = NamespaceParts(containing);
        if (namespaces.Count == 0)
        {
            return AliasQualifiedName(GlobalAlias, simple);
        }

        NameSyntax left = AliasQualifiedName(GlobalAlias, IdentifierName(Name(namespaces[0])));
        for (var i = 1; i < namespaces.Count; i++)
        {
            left = QualifiedName(left, IdentifierName(Name(namespaces[i])));
        }

        return QualifiedName(left, simple);
    }

    /// <summary>The namespace's names, outermost first; empty for the global namespace.</summary>
    private static List<string> NamespaceParts(INamespaceSymbol? containing)
    {
        var namespaces = new List<string>();
        for (var ns = containing; ns is { IsGlobalNamespace: false }; ns = ns.ContainingNamespace)
        {
            namespaces.Insert(0, ns.Name);
        }

        return namespaces;
    }

    private static IdentifierNameSyntax GlobalAlias => IdentifierName(Token(SyntaxKind.GlobalKeyword));

    /// <summary>An identifier token, verbatim (<c>@class</c>) when the name is a reserved keyword.</summary>
    private static SyntaxToken Name(string name)
        => SyntaxFacts.GetKeywordKind(name) == SyntaxKind.None
            ? Identifier(name)
            : VerbatimIdentifier(TriviaList(), name, name, TriviaList());
}
