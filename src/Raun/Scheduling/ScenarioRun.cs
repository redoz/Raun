using System.Diagnostics;
using Raun.Model;

namespace Raun.Scheduling;

public sealed partial class ScenarioScheduler
{
    /// <summary>
    /// One run of one scenario: its state and the loop that moves it. Step bodies run beside the loop
    /// (<see cref="RunNodeAsync"/>) and hand back an outcome, which the loop applies.
    /// </summary>
    private sealed class ScenarioRun
    {
        private readonly ScenarioScheduler _scheduler;
        private readonly ScenarioDefinition _definition;
        private readonly IServiceProvider? _services;
        private readonly CancellationToken _hostToken;
        private readonly IReadOnlyList<ScenarioNode> _nodes;
        private readonly int _teardownIndex = -1;

        /// <summary>The nodes a filter left out.</summary>
        private readonly bool[] _excluded;

        // What is known of each node, by index.
        private readonly StepStatus[] _status; // defaults to Pending
        private readonly StepResult?[] _results;
        private readonly object?[] _outputs;
        private readonly RunningStep?[] _runningSteps;
        private readonly StepMessage?[] _titles;
        private readonly DateTimeOffset[] _launchedAt;

        /// <summary>The arm each passed condition node selected, decided once when it passed; -1 = no arm.</summary>
        private readonly int[] _selectedArm;

        private readonly HashSet<int> _pending;
        private readonly Dictionary<Task<NodeOutcome>, int> _running = [];

        private readonly StepInputs _inputs;
        private readonly MessageFormattingContext _formatting;
        private readonly TeardownLog _teardownLog;
        private readonly ResourceLedger _ledger;
        private readonly Timeline _timeline;

        /// <summary>Log offsets are measured from here: known up front in simulated mode, learned from
        /// the first step to start in real mode, so no extra clock read shifts any StartedAt.</summary>
        private readonly ScenarioStart _scenarioStart = new();

        private readonly SerializedObserver? _observer;

        /// <summary>Tells the run that the host is about to be terminated. Asked directly, not through
        /// the serialized observer: the host goes down because something does not return, and that
        /// something may hold the observer's turn.</summary>
        private readonly Func<string, Task>? _beforeTermination;

        /// <summary>The scenario-wide timeout from <c>[Scenario(Timeout = …)]</c>. Its token asks running
        /// steps to stop, and the independent watchdog bounds draining before teardown and
        /// scope/resource release. An uncooperative body terminates the host after cancellation grace,
        /// never becoming orphaned. Real time even in simulated mode, exactly like a per-step timeout: a
        /// simulated run advances its clock from step bodies and returns promptly, so a wall-clock timer
        /// cannot misfire on it.</summary>
        private readonly TimeSpan? _timeout;

        private bool _timedOut;

        /// <summary>Whether a step people can see has failed for the scenario deadline. One has to: every
        /// other step left is skipped, and a run of passes and skips is a green run.</summary>
        private bool _deadlineAnswered;

        public ScenarioRun(
            ScenarioScheduler scheduler,
            ScenarioDefinition definition,
            IServiceProvider? services,
            IStepObserver? observer,
            IReadOnlySet<int>? targets,
            CancellationToken hostToken)
        {
            _scheduler = scheduler;
            _definition = definition;
            _services = services;
            _hostToken = hostToken;
            _nodes = definition.Nodes;
            var count = _nodes.Count;

            _excluded = new bool[count];
            _status = new StepStatus[count];
            _results = new StepResult?[count];
            _outputs = new object?[count];
            _runningSteps = new RunningStep?[count];
            _titles = new StepMessage?[count];
            _launchedAt = new DateTimeOffset[count];
            _selectedArm = new int[count];
            _inputs = new StepInputs(_outputs, _status);
            _formatting = ScenarioContext.CreateMessageFormattingContext(services, resourceMappings: definition.ResourceMappings).WithLabelMemory(_nodes);
            _observer = observer is null ? null : new SerializedObserver(observer);
            _beforeTermination = observer is IHostTerminationObserver last
                ? reason => last.OnHostTerminatingAsync(reason, Unannounced())
                : null;
            _timeout = definition.Timeout is { } timeout && timeout > TimeSpan.Zero ? timeout : null;

            // The teardown node is not part of the DAG: it runs after every other node is terminal, so
            // it is never pending.
            _pending = [.. Enumerable.Range(0, count)];
            for (var i = 0; i < count; i++)
            {
                if (_nodes[i].IsTeardown)
                {
                    _teardownIndex = i;
                    _pending.Remove(i);
                }
            }

            if (targets is not null)
            {
                LeaveOutAllBut(ScenarioGraph.Closure(_nodes, targets));
            }

            _teardownLog = new TeardownLog(runs: _teardownIndex >= 0);
            _ledger = new ResourceLedger(_nodes);
            _timeline = new Timeline(scheduler._timeProvider, scheduler._simulatedTime, count);
            if (_timeline.Simulated)
            {
                _scenarioStart.Of(_timeline.Base);
            }
        }

        private int Capacity => _scheduler._maxParallelism > 0 ? _scheduler._maxParallelism : int.MaxValue;

        private TimeProvider Clock => _scheduler._timeProvider;

        // A filtered run keeps the targets' predecessor closure and drops the rest before scheduling
        // starts. Dropped nodes never enter the DAG loop, so nothing can depend on them (the closure
        // contains every predecessor of every kept node) and no observer ever hears of them.
        private void LeaveOutAllBut(HashSet<int> included)
        {
            for (var i = 0; i < _nodes.Count; i++)
            {
                if (i == _teardownIndex || included.Contains(i))
                {
                    continue;
                }

                _excluded[i] = true;
                _pending.Remove(i);
                _status[i] = StepStatus.Skipped;
                _results[i] = new StepResult
                {
                    Node = _nodes[i],
                    Status = StepStatus.Skipped,
                    StartedAt = Clock.GetUtcNow(),
                    SkipReason = NotSelectedSkipReason,
                    SkipCause = SkipCause.NotSelected,
                };
            }
        }

        public async Task<IReadOnlyList<StepResult>> RunAsync()
        {
            using var timeoutCts = new CancellationTokenSource();
            using var watchdog = new CancellationWatchdog(
                _scheduler._cancellationGracePeriod, _hostToken, _scheduler.DeadlineClock?.Timestamp, _beforeTermination, _scheduler.DeadlineClock?.WatchdogLooked);
            var scenarioWatch = watchdog.Watch(timeoutCts, _timeout, $"scenario '{_definition.DisplayName}'", isScenario: true);
            using var hostRegistration = _hostToken.Register(() => scenarioWatch.RequestCancellation());
            if (_hostToken.IsCancellationRequested) scenarioWatch.RequestCancellation();
            var supervision = new Supervision(watchdog, scenarioWatch, timeoutCts.Token);

            // A fault of the scheduler itself, as opposed to a step's: kept, like an observer's, and thrown
            // once the scenario has ended. Thrown where it happens it would leave with steps still
            // running, starts without their finish and every registered cleanup unrun.
            var faults = new List<Exception>();
            try
            {
                await ScheduleAsync(supervision).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // whatever it was is thrown again, after the scenario
            catch (Exception ex)
#pragma warning restore CA1031
            {
                faults.Add(ex);
                await AbandonAsync(ex, scenarioWatch).ConfigureAwait(false);
            }

            await scenarioWatch.CompleteAsync().ConfigureAwait(false);
            watchdog.Dispose(); // teardown has its own deadlines

            if (_teardownIndex >= 0)
            {
                try
                {
                    await RunTeardownAsync(_teardownIndex).ConfigureAwait(false);
                }
#pragma warning disable CA1031 // joins the fault that came before it
                catch (Exception ex) when (faults.Count > 0)
#pragma warning restore CA1031
                {
                    faults.Add(ex);
                }
            }

            if (_observer is not null)
            {
                faults.AddRange(_observer.Failures);
            }

            if (faults.Count == 1)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(faults[0]);
            }

            if (faults.Count > 1)
            {
                throw new AggregateException("The scenario did not run to its end cleanly.", faults);
            }

            return [.. _results.Select((result, i) => _excluded[i] ? Describe(result!) : result!)];

            // A step the filter left out may name values that selected predecessors have produced by now.
            StepResult Describe(StepResult excluded) => excluded with
            {
                TitleMessage = StepNotes.FormatTitle(excluded.Node, _formatting, _inputs),
                NoteMessages = StepNotes.FormatMessages(excluded.Node, _formatting, _inputs),
            };
        }

        /// <summary>What watches the scenario's deadline and stops its steps.</summary>
        private readonly record struct Supervision(CancellationWatchdog Watchdog, CancellationWatchdog.Operation Scenario, CancellationToken Token);

        // Steps whose arguments are still being prepared: begun, and not announced yet. Read by the
        // watchdog as the host goes down, so the report can name the one that hangs there.
        private List<StepContext> Unannounced()
        {
            var steps = new List<StepContext>();
            for (var i = 0; i < _nodes.Count; i++)
            {
                if (_runningSteps[i] is { } step && _results[i] is null && _observer?.IsOpen(i) == false)
                {
                    steps.Add(new StepContext { Node = _nodes[i], DisplayName = step.Context.StepDisplayName, Running = () => step });
                }
            }

            return steps;
        }

        private async Task ScheduleAsync(Supervision supervision)
        {
            while (_pending.Count > 0 || _running.Count > 0)
            {
                // One reading of cancellation for the whole pass. It comes from another thread; read
                // again further down, it could say "cancelled" to the launch below after saying "not
                // cancelled" to the skips above, leaving a ready step neither skipped nor launched.
                // A step launched in the pass cancellation lands in is cancelled before its body runs.
                var cancelled = supervision.Token.IsCancellationRequested;
                _timedOut |= supervision.Scenario.TimedOut; // read after: a timeout is marked before it cancels

                // 1. Resolve what will not run.
                var progressed = await ResolveAsync(cancelled).ConfigureAwait(false);

                // 2. Launch what can, bounded by capacity.
                if (!cancelled)
                {
                    progressed |= await LaunchAsync(supervision).ConfigureAwait(false);
                }

                // 3. Wait for a running step, or guard against a stuck schedule.
                if (_running.Count == 0)
                {
                    if (_pending.Count == 0)
                    {
                        break;
                    }

                    if (!progressed)
                    {
                        throw new InvalidOperationException(
                            "Scenario scheduler stalled with unresolved steps; this indicates a graph defect.");
                    }

                    continue;
                }

                // The scenario deadline has one owner, the watchdog: when it passes, the watchdog cancels
                // the scenario token and every step still running, and each of those returns here marked
                // as cancelled. A step that finished before that moment is not marked, and keeps its result.
                await ApplyNextFinishedAsync(supervision.Scenario).ConfigureAwait(false);
            }
        }

        private async Task ApplyNextFinishedAsync(CancellationWatchdog.Operation scenarioWatch)
        {
            var finished = await Task.WhenAny(_running.Keys).ConfigureAwait(false);
            _running.Remove(finished, out var node);
            await ApplyFinishedAsync(finished, node, scenarioWatch).ConfigureAwait(false);
        }

        /// <summary>Gives a result to every pending node that can have one without running. Returns
        /// whether there was any.</summary>
        private async Task<bool> ResolveAsync(bool cancelled)
        {
            if (cancelled && _running.Count > 0)
            {
                return false; // capture cancelled-step evidence once, after in-flight producers have drained
            }

            // The deadline passed and no step has failed for it. What is already decided (the arm not
            // taken, the dependents of a failure, a merge) is still resolved, so that what is left is
            // what would have run.
            var deadlineOpen = cancelled && _timedOut && !_deadlineAnswered;
            var progressed = false;
            foreach (var i in _pending.ToArray())
            {
                if (cancelled && !deadlineOpen)
                {
                    await (_timedOut
                        ? ApplyTerminalAsync(i, StepStatus.Skipped, TimedOutSkipReason, SkipCause.ScenarioTimedOut)
                        : ApplyTerminalAsync(i, StepStatus.Skipped, CanceledSkipReason, SkipCause.Canceled)).ConfigureAwait(false);
                    progressed = true;
                    continue;
                }

                var readiness = ReadinessOf(i);
                switch (readiness.Verdict)
                {
                    case Readiness.Skip:
                        await ApplyTerminalAsync(i, StepStatus.Skipped, readiness.Reason, SkipCause.Dependency).ConfigureAwait(false);
                        break;
                    case Readiness.NotTaken:
                        await ApplyTerminalAsync(i, StepStatus.NotTaken, readiness.Reason).ConfigureAwait(false);
                        break;
                    case Readiness.Merged:
                        await ApplyMergeAsync(i, readiness.Source).ConfigureAwait(false);
                        break;
                    case Readiness.Wait:
                    case Readiness.Ready:
                        continue;
                    default:
                        throw new UnreachableException($"Unhandled readiness {readiness.Verdict}.");
                }

                progressed = true;
            }

            if (deadlineOpen && !progressed && _pending.Count > 0)
            {
                await AnswerForTheDeadlineAsync().ConfigureAwait(false);
                progressed = true;
            }

            return progressed;
        }

        private NodeReadiness ReadinessOf(int i) => NodeReadiness.Of(_nodes[i], _nodes, _status, _selectedArm);

        /// <summary>Starts every ready node there is room for. Returns whether there was any.</summary>
        private async Task<bool> LaunchAsync(Supervision supervision)
        {
            var progressed = false;
            foreach (var i in _pending.ToArray())
            {
                if (_running.Count >= Capacity)
                {
                    break;
                }

                if (ReadinessOf(i).Verdict != Readiness.Ready)
                {
                    continue;
                }

                var node = _nodes[i];
                _pending.Remove(i);
                _status[i] = StepStatus.Running;
                var title = node.PrepareArguments is null
                    ? StepNotes.FormatTitle(node, _formatting, _inputs)
                    : StepMessage.FromText(node.DisplayNameTemplate);
                _titles[i] = title;
                if (node.PrepareArguments is null)
                {
                    await AnnounceAsync(node, title.Text, live: true).ConfigureAwait(false);
                }

                _timeline.Start(i, Before(node));
                if (_timeout is not null)
                {
                    _launchedAt[i] = Clock.GetUtcNow(); // only read the clock when a timeout can need it
                }

                // Every launched operation drains before watchdog disposal, including exceptional exits.
#pragma warning disable CA2025 // The watchdog also retains ownership in Dispose until registered operations finish.
                _running[RunNodeAsync(node, title, supervision)] = i;
#pragma warning restore CA2025
                progressed = true;
            }

            return progressed;
        }

        private static IEnumerable<int> Before(ScenarioNode node) => node.DependsOn.Concat(node.WaitsFor);

        /// <summary>Tells the observer that a node starts. <paramref name="live"/>: it really runs, so a
        /// report written before it ends can read what it recorded so far.</summary>
        private Task AnnounceAsync(ScenarioNode node, string displayName, bool live = false)
            => _observer is null
                ? Task.CompletedTask
                : _observer.OnStepStartingAsync(new StepContext
                {
                    Node = node,
                    DisplayName = displayName,
                    Running = live ? () => _runningSteps[node.Index] : null,
                });

        /// <summary>Records a node's final result and tells the observer.</summary>
        private Task FinishAsync(StepResult result)
        {
            _results[result.Node.Index] = result;
            return _observer is null ? Task.CompletedTask : _observer.OnStepFinishedAsync(result);
        }

        // Ends a scenario the scheduler can no longer schedule: what is running is asked to stop and
        // waited for, and every node left without a result is skipped, so each start an observer was
        // given has its finish before teardown.
        private async Task AbandonAsync(Exception fault, CancellationWatchdog.Operation scenarioWatch)
        {
            scenarioWatch.RequestCancellation();
            while (_running.Count > 0)
            {
                try
                {
                    await ApplyNextFinishedAsync(scenarioWatch).ConfigureAwait(false);
                }
#pragma warning disable CA1031 // the step is skipped below, and the first fault is the one reported
                catch (Exception)
#pragma warning restore CA1031
                {
                }
            }

            for (var i = 0; i < _nodes.Count; i++)
            {
                if (i == _teardownIndex || _results[i] is not null)
                {
                    continue;
                }

                _pending.Remove(i);
                _status[i] = StepStatus.Skipped;
                var node = _nodes[i];
                var result = new StepResult
                {
                    Node = node,
                    TitleMessage = _titles[i] ?? StepMessage.FromText(node.DisplayNameTemplate),
                    Status = StepStatus.Skipped,
                    StartedAt = null, // the clock may be what failed
                    SkipReason = $"{SchedulerFaultSkipReason}: {fault.Message}",
                    SkipCause = SkipCause.SchedulerFault,
                };
                _results[i] = result;
                if (_observer?.IsOpen(i) == false)
                {
                    await AnnounceAsync(node, result.DisplayName).ConfigureAwait(false);
                }

                await FinishAsync(result).ConfigureAwait(false);
            }
        }

        // Teardown is not a node of the graph: it runs here, after the scheduling loop, and its
        // cleanups are run by TeardownRunner. This is only the scheduler's side of it: where it
        // stands on the timeline, and telling the observer.
        private async Task RunTeardownAsync(int i)
        {
            var node = _nodes[i];
            var title = StepNotes.FormatTitle(node, _formatting, _inputs);

            // Success is a property of the SCENARIO, not of the step that registered a cleanup: a
            // failed run should leave the whole world intact, not a half-torn-down mix of it. Steps a
            // filter left out did not fail — they were never asked to run — so they do not count.
            var succeeded = ScenarioOutcome.Of(_results.Where((r, n) => r is not null && n != i)!).Succeeded;

            // On the simulated timeline teardown starts when the step that ends last has ended.
            var startedAt = _timeline.Instant(i, Enumerable.Range(0, _nodes.Count).Where(n => n != i));
            await AnnounceAsync(node, title.Text, live: true).ConfigureAwait(false);

            var result = await new TeardownRunner(Clock, _scheduler._cancellationGracePeriod, _scheduler._cleanupTimeout, _scheduler.DeadlineClock)
                .RunAsync(new TeardownRunner.Request(
                    _definition, node, title, _teardownLog, succeeded, startedAt, _timeline.Simulated, _services,
                    _formatting, _inputs, _scenarioStart, _beforeTermination, context => _runningSteps[i] = new RunningStep(context, startedAt)))
                .ConfigureAwait(false);
            _status[i] = result.Status;
            await FinishAsync(result).ConfigureAwait(false);
        }

        // Records a step task that ran to completion: its status, its output, and its result.
        private async Task ApplyFinishedAsync(Task<NodeOutcome> task, int i, CancellationWatchdog.Operation scenarioWatch)
        {
            var outcome = await task.ConfigureAwait(false); // RunNodeAsync never throws
            using var activity = outcome.Activity;
            if (scenarioWatch.TimedOut && outcome.Canceled && !outcome.StepTimedOut)
            {
                _timedOut = true;
                if (_nodes[i].IsSynthetic)
                {
                    // Reporters hide plumbing, so it cannot answer for the deadline: it is pending
                    // again, for the steps behind it to be judged as if it had not started.
                    _status[i] = StepStatus.Pending;
                    _pending.Add(i);
                    activity?.SetTag(RaunTelemetry.Attributes.TestCaseResultStatus, "skipped");
                    return;
                }

                await ApplyTimedOutAsync(i, outcome).ConfigureAwait(false);
                return;
            }

            var result = outcome.Result;
            _status[i] = result.Status;
            if (result.Status == StepStatus.Passed)
            {
                _outputs[i] = outcome.Output;
                if (_nodes[i].SelectArm is { } select && SelectArm(i, select) is { } selectionFailure)
                {
                    _status[i] = StepStatus.Failed;
                    result = result with { TitleMessage = _titles[i]!, Status = StepStatus.Failed, Exception = selectionFailure };
                }
            }

            _timeline.End(i, result.Duration);
            RecordOutcome(activity, result);
            await FinishAsync(result).ConfigureAwait(false);
        }

        // The branch decision is part of the condition step: a when-clause that throws fails the step
        // that holds it, never the scheduler, and its arms cascade as for any failed dependency.
        private InvalidOperationException? SelectArm(int i, Func<IStepInputs, int> select)
        {
            var node = _nodes[i];
            try
            {
                var arm = select(_inputs);
                if (arm < Guard.NoArm || arm >= node.Arms.Count)
                {
                    throw new InvalidOperationException(
                        $"'{node.OperationName}' chose arm {arm}, but it has {node.Arms.Count} arm(s) "
                        + $"(and {Guard.NoArm} for matching none).");
                }

                _selectedArm[i] = arm;
                return null;
            }
            catch (Exception ex)
            {
                return new InvalidOperationException($"Choosing a branch after '{node.OperationName}' threw.", ex);
            }
        }

        // Reports a step the scenario timeout cut short. Failed, not skipped: the scenario ran out of
        // time while this step held it, and a run that times out has to come back red.
        private Task ApplyTimedOutAsync(int i, NodeOutcome outcome)
        {
            var title = _titles[i]!;
            _status[i] = StepStatus.Failed;
            _deadlineAnswered = true;

            var startedAt = _timeline.Simulated ? _timeline.StartOf(i) : _launchedAt[i];
            var duration = _timeline.Simulated ? TimeSpan.Zero : Clock.GetUtcNow() - startedAt;
            _timeline.End(i, duration);

            var result = new StepResult
            {
                Node = _nodes[i],
                TitleMessage = title,
                Status = StepStatus.Failed,
                StartedAt = startedAt,
                Duration = duration,
                TimedOut = true,
                Exception = new TimeoutException(
                    $"Scenario '{_definition.DisplayName}' exceeded its timeout of {_timeout} while running step '{title.Text}'.", outcome.Thrown),
            }.WithOutputOf(_runningSteps[i]!.Context);

            RecordOutcome(outcome.Activity, result);
            return FinishAsync(result);
        }

        // The scenario deadline passed with nothing running. The step that would have run next
        // fails for it. With only plumbing left every step ran, and the scenario made it in time.
        private async Task AnswerForTheDeadlineAsync()
        {
            _deadlineAnswered = true;
            foreach (var i in _pending.Where(i => !_nodes[i].IsSynthetic).Order())
            {
                var waitsForAnother = ScenarioGraph.Closure(_nodes, [i])
                    .Any(before => before != i && !_nodes[before].IsSynthetic && _pending.Contains(before));
                if (!waitsForAnother)
                {
                    await ApplyTerminalAsync(i, StepStatus.Failed, reason: null).ConfigureAwait(false);
                    return;
                }
            }
        }

        // Ends a node that never ran. Without a reason it is the step that fails for the deadline.
        private async Task ApplyTerminalAsync(int i, StepStatus terminal, string? reason, SkipCause? cause = null)
        {
            _pending.Remove(i);
            _status[i] = terminal;
            var node = _nodes[i];
            var title = StepNotes.FormatTitle(node, _formatting, _inputs);
            var name = title.Text;

            // A not-taken branch never started, so no observer sees it start — that is what lets a
            // reporter leave the node in its discovered state instead of stranding it "in progress".
            if (terminal != StepStatus.NotTaken && _observer?.IsOpen(i) == false)
            {
                await AnnounceAsync(node, name).ConfigureAwait(false);
            }

            var result = new StepResult
            {
                Node = node,
                TitleMessage = title,
                Status = terminal,
                StartedAt = _timeline.Instant(i, Before(node)),
                SkipReason = reason,
                SkipCause = cause,
                TimedOut = terminal == StepStatus.Failed,
                Exception = terminal == StepStatus.Failed
                    ? new TimeoutException($"Scenario '{_definition.DisplayName}' exceeded its timeout of {_timeout} before step '{name}' started.")
                    : null,
                NoteMessages = StepNotes.FormatMessages(node, _formatting, _inputs),
            };

            // A step that never ran gets no span of its own — a span for no work is noise in a trace
            // viewer — but the scenario span (ambient here when the run loop started one) records it.
            if (Activity.Current is { IsAllDataRequested: true } scenarioActivity)
            {
                scenarioActivity.AddEvent(new ActivityEvent(
                    RaunTelemetry.Events.StepSkipped,
                    tags: new ActivityTagsCollection
                    {
                        ["step"] = name,
                        [RaunTelemetry.Attributes.Step] = node.StepId,
                        ["status"] = terminal.ToString(),
                        ["reason"] = reason ?? result.Exception?.Message,
                    }));
            }

            await FinishAsync(result).ConfigureAwait(false);
        }

        // Passes a merge with the value of the arm that ran. It is resolved, not run: no start is announced.
        private Task ApplyMergeAsync(int i, int source)
        {
            var node = _nodes[i];
            _pending.Remove(i);
            _outputs[i] = _outputs[source];
            _status[i] = StepStatus.Passed;
            return FinishAsync(new StepResult
            {
                Node = node,
                TitleMessage = StepNotes.FormatTitle(node, _formatting, _inputs),
                Status = StepStatus.Passed,
                StartedAt = _timeline.Instant(i, node.MergeSources),
            });
        }

        private async Task<NodeOutcome> RunNodeAsync(ScenarioNode node, StepMessage titleMessage, Supervision supervision)
        {
            IStepInputs inputs = _inputs;

            // In simulated mode each step runs on its own clock seeded at base + start offset, so the
            // step's timing AND its resource-effect timestamps share one consistent timeline. Duration is
            // whatever the body advanced that clock. In real mode the step clock is the injected provider
            // and duration comes from the stopwatch.
            var simClock = _timeline.Simulated ? new SimulatedClock(_timeline.StartOf(node.Index)) : null;
            var stepTimeProvider = simClock ?? Clock;
            var startedAt = simClock is not null ? _timeline.StartOf(node.Index) : Clock.GetUtcNow();
            var stopwatch = Stopwatch.StartNew();
            TimeSpan Elapsed() => simClock?.Advanced ?? stopwatch.Elapsed;
            using var stepCts = new CancellationTokenSource();
            using var operationWatch = supervision.Watchdog.WatchBeforeItsTimeoutStarts(
                stepCts, node.Timeout, $"step '{node.DisplayNameTemplate}' in scenario '{_definition.DisplayName}'");
            var displayName = titleMessage.Text;
            var context = new ScenarioContext(
                node.StepId, displayName, _services, _formatting.ForStep(node.Index), stepTimeProvider, stepCts.Token);

            _runningSteps[node.Index] = new RunningStep(context, startedAt);

            void FormatterFailed(Exception ex)
                => context.Log($"A title or note formatter threw {ex.GetType().Name}: {ex.Message}");

            foreach (var note in StepNotes.FormatMessages(node, _formatting, inputs, FormatterFailed))
            {
                context.AddNote(note);
            }

            context.AttachArgumentTitleObserver(title => _titles[node.Index] = title);
            context.AttachScenario(_definition.Info);
            context.AttachTeardown(_teardownLog, node.Index);
            context.AttachLedger(_ledger, node.Index);
            context.AttachScenarioStart(_scenarioStart.Of(startedAt));

            // The step's span: a child of whatever is ambient (the scenario span when the run loop started
            // one), and Activity.Current for the body, so outgoing HTTP carries its traceparent. Null when
            // nothing listens. Real time, not the simulated clock — a trace viewer wants wall time.
            // Stopped by ApplyFinishedAsync, which knows how the step ended.
            var activity = StartStepActivity(_definition, node, displayName);
            context.AttachActivity(activity);

            // Leave the scheduler's loop before anything the scenario wrote runs. An async method runs on
            // its caller until its first incomplete await, so without this a step that blocks or computes
            // before awaiting (or never awaits) would hold the loop: its siblings could not start beside
            // it, and the loop could not see the scenario deadline pass.
            await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);

            // Not at the launch: the wait for a thread is not the step's time.
            operationWatch.StartTimeout();

            // Ambient for the duration of this step. Set inside RunNodeAsync (which each step enters on
            // its own async flow) so it is visible to the step body and to anything it awaits, but never
            // to the scheduler loop or to a sibling step.
            ScenarioContext.SetCurrent(context);

            var returned = false;
            try
            {
                Exception? preparationFailure = null;
                if (node.PrepareArguments is { } prepare)
                {
                    try
                    {
                        supervision.Token.ThrowIfCancellationRequested();
                        inputs = new PreparedInputs(inputs, prepare(inputs));
                        titleMessage = StepNotes.FormatTitle(node, _formatting, inputs, FormatterFailed);
                        _titles[node.Index] = titleMessage;
                        displayName = titleMessage.Text;
                        context.SetDisplayName(displayName);
                        if (activity is not null)
                        {
                            activity.DisplayName = displayName;
                            activity.SetTag(RaunTelemetry.Attributes.TestCaseName, displayName);
                        }
                    }
                    catch (Exception ex)
                    {
                        preparationFailure = ex;
                    }
                }
                if (node.PrepareArguments is not null)
                {
                    await AnnounceAsync(node, displayName, live: true).ConfigureAwait(false);
                }
                if (preparationFailure is not null)
                {
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(preparationFailure);
                }
                object? output;
                try
                {
                    stepCts.Token.ThrowIfCancellationRequested();
                    output = await node.Invoke!(inputs, context).ConfigureAwait(false); // Validate: every kind that runs has one
                    returned = true;
                }
                finally
                {
                    await operationWatch.CompleteAsync().ConfigureAwait(false);
                }
                if (!operationWatch.TimedOut && operationWatch.CancellationStarted && supervision.Token.IsCancellationRequested)
                {
                    throw new OperationCanceledException(supervision.Token);
                }
                if (operationWatch.TimedOut)
                {
                    throw new TimeoutException($"Step '{displayName}' exceeded its timeout of {node.Timeout}.");
                }

                stopwatch.Stop();
                titleMessage = context.ArgumentTitleMessage ?? titleMessage;
                var completedTitle = StepNotes.FormatCompletedTitle(node, titleMessage, output, _formatting, FormatterFailed);
                return new NodeOutcome(
                    new StepResult
                    {
                        Node = node,
                        TitleMessage = completedTitle,
                        Status = StepStatus.Passed,
                        StartedAt = startedAt,
                        Duration = Elapsed(),
                    }.WithOutputOf(context),
                    output, operationWatch.CancellationStarted, operationWatch.TimedOut, Thrown: null, activity);
            }
            catch (OperationCanceledException ex) when (supervision.Token.IsCancellationRequested && !operationWatch.TimedOut)
            {
                stopwatch.Stop();
                return Outcome(StepStatus.Skipped, thrown: returned ? null : ex);
            }
            catch (Exception ex)
            {
                if (operationWatch.TimedOut)
                {
                    ex = new TimeoutException($"Step '{displayName}' exceeded its timeout of {node.Timeout}.", ex);
                }
                stopwatch.Stop();
                return Outcome(StepStatus.Failed, thrown: ex);
            }
            finally
            {
                activity?.SetEndTime(DateTime.UtcNow);
                await operationWatch.CompleteAsync().ConfigureAwait(false);
            }

            NodeOutcome Outcome(StepStatus statusValue, Exception? thrown)
                => new(
                    new StepResult
                    {
                        Node = node,
                        TitleMessage = context.ArgumentTitleMessage ?? titleMessage,
                        Status = statusValue,
                        StartedAt = startedAt,
                        Duration = Elapsed(),
                        Exception = statusValue == StepStatus.Failed ? thrown : null,
                        TimedOut = statusValue == StepStatus.Failed && operationWatch.TimedOut,
                        SkipReason = statusValue == StepStatus.Skipped ? CanceledSkipReason : null,
                        SkipCause = statusValue == StepStatus.Skipped ? SkipCause.Canceled : null,
                    }.WithOutputOf(context),
                    null, operationWatch.CancellationStarted, operationWatch.TimedOut, thrown, activity);
        }

        /// <param name="Result">The result as the step itself ended; the scheduler may still overrule it.</param>
        /// <param name="Output">What a passed step returned.</param>
        /// <param name="Canceled">Whether the step was asked to stop.</param>
        /// <param name="StepTimedOut">Whether that was for its own timeout.</param>
        /// <param name="Thrown">What ended the step, also when it was cancelled; null when it returned.</param>
        /// <param name="Activity">The step's span, ended but not stopped: it is stopped with the final result.</param>
        private readonly record struct NodeOutcome(
            StepResult Result, object? Output, bool Canceled, bool StepTimedOut, Exception? Thrown, Activity? Activity);

        /// <summary>Puts a step's final result on its span, so a trace says what the run says.</summary>
        private static void RecordOutcome(Activity? activity, StepResult result)
        {
            if (activity is null)
            {
                return;
            }

            activity.SetTag(RaunTelemetry.Attributes.TestCaseResultStatus, result.Status switch
            {
                StepStatus.Passed => "pass",
                StepStatus.Failed => "fail",
                _ => "skipped",
            });
            if (result is { Status: StepStatus.Failed, Exception: { } exception })
            {
                activity.SetStatus(ActivityStatusCode.Error, exception.Message);
                activity.AddException(exception);
            }
        }

        // Prepared nodes can yield during starting callbacks. Serialize starts and finishes together,
        // preserving IStepObserver's contract without holding any scenario-global execution lock.
        //
        // An observer reports the scenario; it is not part of it. A callback that throws is kept here and
        // thrown once the scenario has ended, teardown included: thrown where it happens, it would leave
        // through the scheduler's loop with steps still running and every registered cleanup unrun.
        private sealed class SerializedObserver(IStepObserver inner) : IStepObserver
        {
            private readonly Turns _turns = new();
            private readonly System.Collections.Concurrent.ConcurrentQueue<Exception> _failures = new();
            private readonly System.Collections.Concurrent.ConcurrentDictionary<int, bool> _open = new();

            public Task OnStepStartingAsync(StepContext context)
            {
                _open[context.Node.Index] = true;
                return Tell(() => inner.OnStepStartingAsync(context));
            }

            public Task OnStepFinishedAsync(StepResult result)
            {
                _open.TryRemove(result.Node.Index, out _);
                return Tell(() => inner.OnStepFinishedAsync(result));
            }

            /// <summary>Whether the node was given a start that has not had its finish yet.</summary>
            public bool IsOpen(int node) => _open.ContainsKey(node);

            /// <summary>What the observer threw during the scenario, if it did.</summary>
            public IReadOnlyCollection<Exception> Failures => _failures.ToArray();

            private async Task Tell(Func<Task> callback)
            {
                try
                {
                    await _turns.TakeAsync(callback).ConfigureAwait(false);
                }
#pragma warning disable CA1031 // whatever it threw is thrown again, after the scenario
                catch (Exception ex)
#pragma warning restore CA1031
                {
                    _failures.Enqueue(ex);
                }
            }
        }

        private sealed class PreparedInputs(IStepInputs producers, object?[] arguments) : IStepInputs
        {
            public T Get<T>(int producerIndex) => producers.Get<T>(producerIndex);
            public T GetArgument<T>(int argumentIndex, Func<T>? unavailable = null, bool allowUnavailable = false) => (T)arguments[argumentIndex]!;
        }

        /// <summary>
        /// The producer outputs a step's body reads. A slot is readable only once its node has passed;
        /// reading it earlier means the reader does not depend on the producer, which only a generator
        /// bug can arrange, and a null cast would let that pass silently (or surface as a bare
        /// NullReferenceException for a value type). Display-name formatting for a skipped step may
        /// legitimately hit this and is caught by <see cref="StepNotes.FormatTitle"/>.
        /// </summary>
        private sealed class StepInputs(object?[] outputs, StepStatus[] status) : IStepInputs
        {
            public T Get<T>(int producerIndex)
            {
                if (status[producerIndex] != StepStatus.Passed)
                {
                    throw new StepInputUnavailableException(
                        $"Step input {producerIndex} was read before that node produced a value: the reading step does not depend on it.");
                }

                return (T)outputs[producerIndex]!;
            }
        }
    }
}
