using System.Collections.Immutable;
using System.Composition;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.Text;

namespace Raun.CodeFixes;

/// <summary>Moves plain code out of a scenario body into a new step on one of the scenario's phases.</summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(MoveIntoStepCodeFixProvider)), Shared]
public sealed class MoveIntoStepCodeFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds => ["RAUN002"];

    // Each move adds a method and picks a fresh name; batching would collide on both.
    public override FixAllProvider? GetFixAllProvider() => null;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var region = await StepExtraction.ReadAsync(context.Document, context.Span, context.CancellationToken).ConfigureAwait(false);
        if (region is null)
            return;
        foreach (var run in region.Runs)
        {
            foreach (var phase in region.Phases)
            {
                if (await MoveAsync(context.Document, context.Span, phase, run.IsRun, context.CancellationToken).ConfigureAwait(false) is null)
                    continue;
                var title = run.IsRun
                    ? $"Move {run.Count} statements into a new {phase} step"
                    : $"Move into a new {phase} step";
                context.RegisterCodeFix(CodeAction.Create(title,
                    token => ApplyAsync(context.Document, context.Span, phase, run.IsRun, token),
                    $"Raun.MoveIntoStep:{phase}{(run.IsRun ? ":run" : "")}"), context.Diagnostics);
            }
        }
    }

    private static async Task<Solution> ApplyAsync(Document original, TextSpan span, string phase, bool isRun,
        CancellationToken cancellationToken)
    {
        var solution = original.Project.Solution.Workspace.CurrentSolution;
        var current = solution.GetDocument(original.Id);
        // A saved action must not move different code after intervening edits.
        if (current is null || !(await original.GetTextAsync(cancellationToken).ConfigureAwait(false)).ContentEquals(
                await current.GetTextAsync(cancellationToken).ConfigureAwait(false)))
            return solution;
        return await MoveAsync(current, span, phase, isRun, cancellationToken).ConfigureAwait(false) ?? solution;
    }

    private static async Task<Solution?> MoveAsync(Document document, TextSpan span, string phase, bool isRun,
        CancellationToken cancellationToken)
    {
        var region = await StepExtraction.ReadAsync(document, span, cancellationToken).ConfigureAwait(false);
        var run = region?.Runs.FirstOrDefault(r => r.IsRun == isRun);
        if (region is null || run is null || !region.Phases.Contains(phase))
            return null;
        return await region.MoveAsync(run, phase, cancellationToken).ConfigureAwait(false);
    }
}
