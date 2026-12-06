namespace Raun;

/// <summary>One registered cleanup, tagged with the step that registered it.</summary>
/// <param name="OwningStepIndex">The step whose execution registered this cleanup; the scheduler
/// orders teardown by the reverse topological position of this step.</param>
/// <param name="Sequence">Global registration order, used to break ties within one step.</param>
/// <param name="Kind">Whether the scenario's policy may skip this cleanup.</param>
/// <param name="Cleanup">The work to run, handed the teardown node's <see cref="ScenarioContext"/>.</param>
/// <param name="Depth">How many cleanups stand between a step and this registration: 0 when a step
/// registered it, 1 when a step's cleanup did.</param>
internal readonly record struct TeardownRegistration(
    int OwningStepIndex, int Sequence, Cleanup Kind, Func<ScenarioContext, Task> Cleanup, int Depth = 0);

/// <summary>
/// Scenario-scoped collector for cleanups registered by steps. Owned by the scheduler and shared by
/// every step's <see cref="ScenarioContext"/> — steps register concurrently, so this is the
/// synchronized object while the context itself stays per-step.
/// </summary>
/// <param name="runs">Whether the scenario has a teardown node to run the cleanups. One without
/// (preflight, a definition built by hand) cannot accept a cleanup: it would never run.</param>
internal sealed class TeardownLog(bool runs = true)
{
    /// <summary>The longest chain of cleanups registering cleanups. One that registers itself again
    /// would otherwise keep teardown going forever, each link within its own deadline.</summary>
    internal const int MaxDepth = 16;

    private readonly object _gate = new();
    private readonly List<TeardownRegistration> _entries = [];
    private int _taken;
    private bool _closed;

    /// <summary>Records a cleanup for <paramref name="owningStepIndex"/>.</summary>
    /// <exception cref="InvalidOperationException">The cleanup could never run: the scenario has no
    /// teardown node, its teardown has ended, or cleanups keep registering cleanups.</exception>
    public void Add(int owningStepIndex, Cleanup kind, Func<ScenarioContext, Task> cleanup, int depth = 0)
    {
        ArgumentNullException.ThrowIfNull(cleanup);
        if (!runs)
        {
            throw new InvalidOperationException(
                "A cleanup was registered where no teardown runs, so it would never be called. Preflight has no teardown: "
                + "undo what it set up after RaunTestApplication.RunAsync returns, in the code that called it.");
        }

        if (depth > MaxDepth)
        {
            throw new InvalidOperationException(
                $"Cleanups registered cleanups {MaxDepth} deep. Does one register itself again?");
        }

        lock (_gate)
        {
            if (_closed)
            {
                throw new InvalidOperationException(
                    "A cleanup was registered after the scenario's teardown ended, so it would never be called.");
            }

            _entries.Add(new TeardownRegistration(owningStepIndex, _entries.Count, kind, cleanup, depth));
        }
    }

    /// <summary>Registrations in registration order.</summary>
    public IReadOnlyList<TeardownRegistration> Entries
    {
        get { lock (_gate) { return [.. _entries]; } }
    }

    /// <summary>The registrations made since the last call, in registration order.</summary>
    /// <param name="closeIfNone">When there are none, accept no more: teardown is over.</param>
    public IReadOnlyList<TeardownRegistration> TakeNew(bool closeIfNone)
    {
        lock (_gate)
        {
            var added = _entries.GetRange(_taken, _entries.Count - _taken);
            _taken = _entries.Count;
            _closed |= closeIfNone && added.Count == 0;
            return added;
        }
    }
}
