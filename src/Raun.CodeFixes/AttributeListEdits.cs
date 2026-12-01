using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Raun.CodeFixes;

/// <summary>Adds an attribute list on its own line after a declaration's existing ones, keeping its comments above.</summary>
internal static class AttributeListEdits
{
    internal static MemberDeclarationSyntax Add(MemberDeclarationSyntax member, AttributeListSyntax list)
    {
        if (member.AttributeLists.Count == 0)
            return member.WithoutLeadingTrivia().WithAttributeLists(SyntaxFactory.SingletonList(list
                .WithLeadingTrivia(member.GetLeadingTrivia())
                .WithTrailingTrivia(EndOfLine(member))));
        var last = member.AttributeLists.Last();
        var indentation = last.GetLeadingTrivia().Reverse()
            .TakeWhile(trivia => trivia.IsKind(SyntaxKind.WhitespaceTrivia)).Reverse();
        // A comment trailing the last list belongs to that list; the new one ends its line bare.
        var trailing = last.GetTrailingTrivia().Any(trivia => trivia.IsKind(SyntaxKind.EndOfLineTrivia))
            ? SyntaxFactory.TriviaList(EndOfLine(member))
            : last.GetTrailingTrivia();
        return member.WithAttributeLists(member.AttributeLists.Add(list
            .WithLeadingTrivia(indentation).WithTrailingTrivia(trailing)));
    }

    // Match the file's line endings; the formatter only fills in elastic trivia with its own default.
    private static SyntaxTrivia EndOfLine(SyntaxNode node)
    {
        var existing = node.SyntaxTree.GetRoot().DescendantTrivia().FirstOrDefault(trivia => trivia.IsKind(SyntaxKind.EndOfLineTrivia));
        return existing.IsKind(SyntaxKind.EndOfLineTrivia) ? existing : SyntaxFactory.ElasticCarriageReturnLineFeed;
    }
}
