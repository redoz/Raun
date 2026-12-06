-------------------------------- MODULE ScenarioTeardown --------------------------------
(***************************************************************************)
(* Who owns the scenario until its body stops. SchedulerCancellation       *)
(* decides why the running step stopped; this module adds what happens     *)
(* around it: the scheduling loop, a second step that depends on the       *)
(* first, a cleanup the body may register while it runs, and the end of    *)
(* RunAsync, where teardown runs and the scenario lets go of its scope.    *)
(*                                                                         *)
(*   src/Raun/Scheduling/ScenarioRun.cs                                    *)
(*     RunAsync after ScheduleAsync: scenarioWatch.CompleteAsync,          *)
(*       watchdog.Dispose, RunTeardownAsync                                *)
(*     ScheduleAsync: the pass's cancelled and timedOut readings, the      *)
(*       skips of step 1, its launch, and Task.WhenAny over running steps  *)
(*   src/Raun/Scheduling/TeardownRunner.cs  RunAsync                       *)
(*                                                                         *)
(* Step 0 is the step of SchedulerCancellation. Step 1 either depends on  *)
(* it or runs beside it.                                                   *)
(***************************************************************************)
EXTENDS SchedulerCancellation

VARIABLES
    loop,          \* ScheduleAsync: "readCancelled" | "readTimedOut" | "skips" | "launch" | "wait" | "done"
    cancelledRead, \* var cancelled = scenarioToken.IsCancellationRequested, this pass
    timedOutRead,  \* timedOut |= scenarioWatch.TimedOut, kept across passes
    dependent,     \* step 1 depends on step 0; otherwise both are ready at once
    next,          \* step 1: "pending" | "running" | "done" | "reported"
    nextCanceled,  \* step 1's operationWatch.CancellationStarted when it stopped
    nextResult,    \* step 1's result
    phase,         \* RunAsync: "scheduling" | "completing" | "disposed" | "teardown" | "returned"
    registered,    \* the step 0 body called ctx.OnTeardown(Cleanup.Required, ...)
    snapshot,      \* the cleanups TeardownRunner took from the teardown log
    cleanedUp      \* the cleanup ran

tvars == <<dependent, loop, cancelledRead, timedOutRead, next, nextCanceled, nextResult, phase, registered, snapshot, cleanedUp>>
allVars == <<vars, tvars>>

TInit ==
    /\ Init
    /\ dependent \in BOOLEAN
    /\ loop = "readCancelled"
    /\ cancelledRead = FALSE
    /\ timedOutRead = FALSE
    /\ next = "pending"
    /\ nextCanceled = FALSE
    /\ nextResult = "none"
    /\ phase = "scheduling"
    /\ registered = FALSE
    /\ snapshot = FALSE
    /\ cleanedUp = FALSE

Running0 == body # "reported"
Running1 == next \in {"running", "done"}

----------------------------------------------------------------------------
\* SchedulerCancellation's actions, narrowed where this code narrows them.

\* The watchdog supervises until RunAsync disposes it.
Watching == phase \in {"scheduling", "completing"} /\ PassStarts

\* Supervise looks at the scenario only while it is not Completed; scenarioWatch.CompleteAsync
\* completes it after ScheduleAsync.
ExpiringScenario ==
    \/ phase = "scheduling" /\ ExpireScenario
    \/ phase # "scheduling" /\ wd = "expireScenario" /\ wd' = "expireStep"
       /\ UNCHANGED <<hostFlag, hostCallback, scen, step, scenPassed, stepPassed, order, snap, body, returned, outcome, outCanceled, outTimedOut, reported>>

\* RequestCancellation on a completed scenario does nothing.
HostCallback ==
    \/ phase = "scheduling" /\ HostCallbackRuns
    \/ phase # "scheduling" /\ hostCallback = "pending" /\ wd = "idle" /\ hostCallback' = "ran"
       /\ UNCHANGED <<hostFlag, scen, step, scenPassed, stepPassed, order, wd, snap, body, returned, outcome, outCanceled, outTimedOut, reported>>

\* ApplyFinishedAsync runs when Task.WhenAny hands the loop the finished step.
Applied0 == loop = "wait" /\ Apply /\ loop' = "readCancelled"

Base ==
    \/ (HostCancels \/ HostCallback \/ StepDeadlinePasses \/ ScenarioDeadlinePasses \/ BothDeadlinesPass
        \/ Watching \/ TimeOutSteps \/ ExpiringScenario \/ ExpireStep
        \/ BodyReturns \/ BodyThrowsOnCancel \/ CompleteMarks \/ CompleteFinishes \/ Classify)
       /\ UNCHANGED tvars
    \/ Applied0 /\ UNCHANGED <<dependent, cancelledRead, timedOutRead, next, nextCanceled, nextResult, phase, registered, snapshot, cleanedUp>>

----------------------------------------------------------------------------
\* The step 0 body registers a required cleanup while it runs, before or after it was asked to stop.

Registers ==
    /\ body = "running" /\ ~registered
    /\ registered' = TRUE
    /\ UNCHANGED vars
    /\ UNCHANGED <<dependent, loop, cancelledRead, timedOutRead, next, nextCanceled, nextResult, phase, snapshot, cleanedUp>>

----------------------------------------------------------------------------
\* ScheduleAsync, one pass: while (pending.Count > 0 || running.Count > 0)

LoopUnchanged == UNCHANGED vars

ReadsCancelled ==
    /\ phase = "scheduling" /\ loop = "readCancelled"
    /\ IF next = "pending" \/ Running0 \/ Running1
       THEN /\ cancelledRead' = scen.started /\ loop' = "readTimedOut"
       ELSE /\ loop' = "done" /\ UNCHANGED cancelledRead
    /\ LoopUnchanged
    /\ UNCHANGED <<dependent, timedOutRead, next, nextCanceled, nextResult, phase, registered, snapshot, cleanedUp>>

\* timedOut |= scenarioWatch.TimedOut; read after: a timeout is marked before it cancels
ReadsTimedOut ==
    /\ loop = "readTimedOut"
    /\ timedOutRead' = (timedOutRead \/ scen.timedOut)
    /\ loop' = "skips"
    /\ LoopUnchanged
    /\ UNCHANGED <<dependent, cancelledRead, next, nextCanceled, nextResult, phase, registered, snapshot, cleanedUp>>

\* A failed or skipped dependency skips step 1, whatever stopped the scenario.
DependencySkips == dependent /\ reported \notin {"none", "Passed"}

\* 1. Resolve skips. Cancelled: skip once nothing is running. A scenario deadline that step 0 did not
\* fail for (deadlineAnswered is false) skips nothing yet: a failed dependency still skips step 1 as
\* such, and otherwise AnswerForTheDeadlineAsync fails it as the step that would have run next.
\* Otherwise a failed or skipped dependency skips it.
Skips ==
    /\ loop = "skips"
    /\ loop' = "launch"
    /\ IF next = "pending" /\ cancelledRead /\ ~Running0
       THEN /\ next' = "reported"
            /\ nextResult' = IF ~timedOutRead THEN "SkippedCanceled"
                             ELSE IF reported = "ScenarioTimeout" THEN "SkippedTimedOut"
                             ELSE IF DependencySkips THEN "SkippedDependency"
                             ELSE "ScenarioTimeout"
       ELSE IF next = "pending" /\ ~cancelledRead /\ DependencySkips
       THEN next' = "reported" /\ nextResult' = "SkippedDependency"
       ELSE UNCHANGED <<next, nextResult>>
    /\ LoopUnchanged
    /\ UNCHANGED <<dependent, cancelledRead, timedOutRead, nextCanceled, phase, registered, snapshot, cleanedUp>>

\* 2. Launch: if (!cancelled), step 1 starts once it is ready.
Launches ==
    /\ loop = "launch"
    /\ loop' = "wait"
    /\ next' = IF ~cancelledRead /\ next = "pending" /\ (~dependent \/ reported = "Passed") THEN "running" ELSE next
    /\ LoopUnchanged
    /\ UNCHANGED <<dependent, cancelledRead, timedOutRead, nextCanceled, nextResult, phase, registered, snapshot, cleanedUp>>

\* 3. Nothing running: go round again. Something running: Task.WhenAny waits for it.
NothingToWaitFor ==
    /\ loop = "wait" /\ ~Running0 /\ ~Running1
    /\ loop' = "readCancelled"
    /\ LoopUnchanged
    /\ UNCHANGED <<dependent, cancelledRead, timedOutRead, next, nextCanceled, nextResult, phase, registered, snapshot, cleanedUp>>

\* Step 1's RunNodeAsync. Registered with the watchdog after the scenario started cancelling, it is
\* cancelled at once, and its body sees a cancelled token.
NextRuns ==
    /\ next = "running"
    /\ next' = "done"
    /\ nextCanceled' = scen.started
    /\ nextResult' = IF scen.started THEN "SkippedCanceled" ELSE "Passed"
    /\ LoopUnchanged
    /\ UNCHANGED <<dependent, loop, cancelledRead, timedOutRead, phase, registered, snapshot, cleanedUp>>

NextApplied ==
    /\ loop = "wait" /\ next = "done"
    /\ next' = "reported"
    /\ nextResult' = IF scen.timedOut /\ nextCanceled THEN "ScenarioTimeout" ELSE nextResult
    /\ loop' = "readCancelled"
    /\ LoopUnchanged
    /\ UNCHANGED <<dependent, cancelledRead, timedOutRead, nextCanceled, phase, registered, snapshot, cleanedUp>>

----------------------------------------------------------------------------
\* RunAsync after ScheduleAsync.

\* await scenarioWatch.CompleteAsync()
ScenarioCompletes ==
    /\ phase = "scheduling" /\ loop = "done"
    /\ phase' = "completing"
    /\ LoopUnchanged
    /\ UNCHANGED <<dependent, loop, cancelledRead, timedOutRead, next, nextCanceled, nextResult, registered, snapshot, cleanedUp>>

\* watchdog.Dispose(): waits until every operation has completed, then stops the thread.
WatchdogDisposed ==
    /\ phase = "completing" /\ wd = "idle" /\ step.completed
    /\ phase' = "disposed"
    /\ LoopUnchanged
    /\ UNCHANGED <<dependent, loop, cancelledRead, timedOutRead, next, nextCanceled, nextResult, registered, snapshot, cleanedUp>>

\* TeardownRunner.RunAsync: the cleanups are taken from the teardown log here (TakeNew).
TeardownStarts ==
    /\ phase = "disposed"
    /\ phase' = "teardown"
    /\ snapshot' = registered
    /\ LoopUnchanged
    /\ UNCHANGED <<dependent, loop, cancelledRead, timedOutRead, next, nextCanceled, nextResult, registered, cleanedUp>>

\* TeardownRunner runs each cleanup with a fresh token; then RunAsync returns and the scope goes.
TeardownEnds ==
    /\ phase = "teardown"
    /\ phase' = "returned"
    /\ cleanedUp' = snapshot
    /\ LoopUnchanged
    /\ UNCHANGED <<dependent, loop, cancelledRead, timedOutRead, next, nextCanceled, nextResult, registered, snapshot>>

TDone == phase = "returned" /\ UNCHANGED allVars

TNext ==
    \/ Base \/ Registers
    \/ ReadsCancelled \/ ReadsTimedOut \/ Skips \/ Launches \/ NothingToWaitFor \/ NextRuns \/ NextApplied
    \/ ScenarioCompletes \/ WatchdogDisposed \/ TeardownStarts \/ TeardownEnds \/ TDone

TSpec == TInit /\ [][TNext]_allVars

----------------------------------------------------------------------------
\* The rules.

\* Teardown starts only after every step body has stopped and its result is recorded.
TeardownWaitsForBodies ==
    phase \in {"teardown", "returned"} => body = "reported" /\ next \in {"pending", "reported"}

\* RunAsync returns, and the scope goes, only after every cleanup the body registered has run.
EveryCleanupRuns == phase = "returned" => (registered => cleanedUp)

\* When RunAsync returns, every step has a result.
EveryStepHasAResult == phase = "returned" => reported # "none" /\ next = "reported"

\* A step skipped because the scenario stopped names the right cause.
SkipNamesTheCause ==
    /\ nextResult = "SkippedTimedOut" => scen.timedOut
    /\ nextResult = "SkippedCanceled" /\ next = "reported" => ~scen.timedOut

\* A deadline that kept a step from running leaves a failed step behind, so the run is not green.
DeadlineFailsAStep ==
    phase = "returned" /\ nextResult = "SkippedTimedOut" => "ScenarioTimeout" \in {reported, nextResult}

=============================================================================
