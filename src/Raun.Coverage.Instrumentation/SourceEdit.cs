using Microsoft.CodeAnalysis.Text;

namespace Raun.Coverage.Instrumentation;

/// <summary>Which edit wins when two overlap. See <see cref="EditMerger"/>.</summary>
internal enum EditKind
{
    /// <summary>Replaces a statement or method body with an equivalent form that has more statements.</summary>
    Restructure,

    /// <summary>Replaces a condition or statement with the same text plus operator probes.</summary>
    Operators,

    /// <summary>Inserts text before and after a statement and leaves the statement itself alone.</summary>
    Wrap,
}

/// <summary>A member of the file's generated probe class, emitted only when an applied edit calls it.</summary>
internal sealed record ProbeMember(string Name, string Code);

/// <summary>Changes to one file that are applied together or not at all.</summary>
internal sealed record SourceEdit(EditKind Kind, IReadOnlyList<TextChange> Changes, IReadOnlyList<ProbeMember> Members)
{
    public TextSpan Span => TextSpan.FromBounds(Changes[0].Span.Start, Changes[^1].Span.End);
}

/// <summary>One kind of rewrite. It proposes edits and never sees the other rewrites' edits.</summary>
internal interface IBranchRewrite
{
    IEnumerable<SourceEdit> Edits(SourceFile file);
}
