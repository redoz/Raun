using Microsoft.CodeAnalysis;

namespace Raun.CodeFixes;

/// <summary>A code action can run long after it was offered. It acts on the workspace's current
/// document, and only while that is still the text it was offered for.</summary>
internal static class SavedActionDocument
{
    /// <summary>The current version of <paramref name="original"/>, or null when its text has changed since.</summary>
    internal static async Task<Document?> CurrentAsync(Document original, CancellationToken cancellationToken)
    {
        var document = original.Project.Solution.Workspace.CurrentSolution.GetDocument(original.Id) ?? original;
        return (await original.GetTextAsync(cancellationToken).ConfigureAwait(false)).ContentEquals(
                await document.GetTextAsync(cancellationToken).ConfigureAwait(false))
            ? document : null;
    }
}
