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
                // Offered on the checks that need no edited compilation; applying it checks that it compiles.
                if (!region.CanMove(run, phase))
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
        // A saved action must not move different code after intervening edits.
        var current = await SavedActionDocument.CurrentAsync(original, cancellationToken).ConfigureAwait(false);
        if (current is null)
            return original.Project.Solution.Workspace.CurrentSolution;
        return await MoveAsync(current, span, phase, isRun, cancellationToken).ConfigureAwait(false) ?? current.Project.Solution;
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
