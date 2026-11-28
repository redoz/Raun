------------------------------- MODULE ScenarioAdmission -------------------------------
(***************************************************************************)
(* Which scenarios may run at the same time. RunLoop.LaunchAsync admits     *)
(* scenarios in registration order while a slot is free. ContentionGate    *)
(* takes all of a scenario's [Uses<T>] or none of them. A refused scenario *)
(* stays pending and is tried again each time a running scenario finishes. *)
(*                                                                         *)
(*   src/Raun/Running/RunLoop.cs        LaunchAsync                        *)
(*   src/Raun/Scheduling/ContentionGate.cs  Acquire, Release, Reduce,       *)
(*                                          Admits                         *)
(*                                                                         *)
(* The loop is one async flow: it sees a scenario finish only when         *)
(* Task.WhenAny returns, and it releases that scenario's uses itself. So   *)
(* each try of a pending scenario is one action, and a scenario finishing  *)
(* is one action that the loop picks up later.                             *)
(***************************************************************************)
EXTENDS Naturals, Sequences, FiniteSets

CONSTANTS
    Scenarios,     \* scenario ids, in registration order: 1..N
    Resources,     \* contended-resource token types
    Capacities,    \* the capacities a resource may have: 0 = [SharedResource], 1 = [ExclusiveResource], N = [PooledResource(N)]
    MaxParallel    \* the largest MaxParallelScenarios to check

Modes == {"Shared", "Exclusive"}

VARIABLES
    uses,          \* uses[s]: the ContendedResourceUse pairs the scenario declares, duplicates allowed
    capacity,      \* capacity[r], read once from the token type's attribute
    maxPar,        \* maxParallelScenarios for this run
    pending,       \* the pending list, in order
    i,             \* the inner loop's index into pending
    running,       \* scenarios launched and not yet released
    finished,      \* running scenarios whose task has completed
    held,          \* the gate's slots: held[r] = [holders, exclusive]
    pc,            \* "launch" (inner loop), "wait" (Task.WhenAny), "exited"
    overtaken      \* scenarios launched while an earlier pending scenario was refused (for the writer-preference question)

vars == <<uses, capacity, maxPar, pending, i, running, finished, held, pc, overtaken>>

SeqOf(set) == CHOOSE q \in [1..Cardinality(set) -> set] : \A a, b \in 1..Cardinality(set) : a < b => q[a] < q[b]

Init ==
    /\ uses \in [Scenarios -> SUBSET (Resources \X Modes)]
    /\ capacity \in [Resources -> Capacities]
    /\ maxPar \in 1..MaxParallel
    /\ pending = SeqOf(Scenarios)
    /\ i = 1
    /\ running = {}
    /\ finished = {}
    /\ held = [r \in Resources |-> [holders |-> 0, exclusive |-> FALSE]]
    /\ pc = "launch"
    /\ overtaken = {}

\* ContentionGate.Reduce: one use per type, Exclusive wins over Shared.
Reduced(s) == [r \in {u[1] : u \in uses[s]} |-> IF <<r, "Exclusive">> \in uses[s] THEN "Exclusive" ELSE "Shared"]

\* ContentionGate.Admits
Admits(r, mode) ==
    /\ ~held[r].exclusive
    /\ IF mode = "Exclusive" THEN held[r].holders = 0
       ELSE capacity[r] = 0 \/ held[r].holders < capacity[r]

Take(s) ==
    LET red == Reduced(s) IN
    [r \in Resources |->
        IF r \notin DOMAIN red THEN held[r]
        ELSE IF red[r] = "Exclusive" THEN [held[r] EXCEPT !.exclusive = TRUE]
        ELSE [held[r] EXCEPT !.holders = @ + 1]]

Give(s) ==
    LET red == Reduced(s) IN
    [r \in Resources |->
        IF r \notin DOMAIN red THEN held[r]
        ELSE IF red[r] = "Exclusive" THEN [held[r] EXCEPT !.exclusive = FALSE]
        ELSE [held[r] EXCEPT !.holders = @ - 1]]

RemoveAt(q, k) == SubSeq(q, 1, k - 1) \o SubSeq(q, k + 1, Len(q))

----------------------------------------------------------------------------
\* The inner loop: while (i < pending.Count && running.Count < maxParallelScenarios)

\* gate.Acquire refused: i++
Refused ==
    /\ pc = "launch"
    /\ i <= Len(pending) /\ Cardinality(running) < maxPar
    /\ LET s == pending[i] IN \E r \in DOMAIN Reduced(s) : ~Admits(r, Reduced(s)[r])
    /\ i' = i + 1
    /\ UNCHANGED <<uses, capacity, maxPar, pending, running, finished, held, pc, overtaken>>

\* gate.Acquire took every use: pending.RemoveAt(i), RunOneAsync
Launched ==
    /\ pc = "launch"
    /\ i <= Len(pending) /\ Cardinality(running) < maxPar
    /\ LET s == pending[i] IN
       /\ \A r \in DOMAIN Reduced(s) : Admits(r, Reduced(s)[r])
       /\ held' = Take(s)
       /\ running' = running \cup {s}
       /\ pending' = RemoveAt(pending, i)
       /\ overtaken' = IF i > 1 THEN overtaken \cup {s} ELSE overtaken
    /\ UNCHANGED <<uses, capacity, maxPar, i, finished, pc>>

\* The inner loop ends; if (running.Count == 0) break;
LoopEnds ==
    /\ pc = "launch"
    /\ ~(i <= Len(pending) /\ Cardinality(running) < maxPar)
    /\ pc' = IF running = {} THEN "exited" ELSE "wait"
    /\ UNCHANGED <<uses, capacity, maxPar, pending, i, running, finished, held, overtaken>>

\* A running scenario's task completes, on its own flow.
Finishes(s) ==
    /\ s \in running \ finished
    /\ finished' = finished \cup {s}
    /\ UNCHANGED <<uses, capacity, maxPar, pending, i, running, held, pc, overtaken>>

\* await Task.WhenAny(running.Keys); running.Remove; gate.Release(done.Uses); then the outer loop
Released ==
    /\ pc = "wait"
    /\ \E s \in finished :
       /\ held' = Give(s)
       /\ running' = running \ {s}
       /\ finished' = finished \ {s}
    /\ i' = 1
    /\ pc' = IF pending = <<>> /\ running' = {} THEN "exited" ELSE "launch"
    /\ UNCHANGED <<uses, capacity, maxPar, pending, overtaken>>

Done == pc = "exited" /\ UNCHANGED vars

Next ==
    \/ Refused \/ Launched \/ LoopEnds \/ Released \/ Done
    \/ \E s \in Scenarios : Finishes(s)

Spec == Init /\ [][Next]_vars /\ WF_vars(Refused \/ Launched \/ LoopEnds \/ Released) /\ \A s \in Scenarios : WF_vars(Finishes(s))

----------------------------------------------------------------------------
\* The rules.

UsersOf(r, mode) == {s \in running : r \in DOMAIN Reduced(s) /\ Reduced(s)[r] = mode}

\* An exclusive use is the only use of its resource while it runs.
ExclusiveRunsAlone ==
    \A r \in Resources : UsersOf(r, "Exclusive") # {} =>
        Cardinality(UsersOf(r, "Exclusive")) = 1 /\ UsersOf(r, "Shared") = {}

\* A resource with a capacity never has more shared users than that.
CapacityHolds ==
    \A r \in Resources : capacity[r] > 0 => Cardinality(UsersOf(r, "Shared")) <= capacity[r]

\* The gate's slots are exactly the uses of the scenarios running.
GateMatchesRunning ==
    \A r \in Resources :
        /\ held[r].exclusive = (UsersOf(r, "Exclusive") # {})
        /\ held[r].holders = Cardinality(UsersOf(r, "Shared"))

\* No more scenarios run than MaxParallelScenarios allows.
ParallelismHolds == Cardinality(running) <= maxPar

\* The loop ends only when every scenario has run.
EndsOnlyWhenAllRan == pc = "exited" => pending = <<>> /\ running = {}

\* Every scenario runs, and the run ends.
EveryScenarioRuns == <>(pc = "exited")

\* A question, not a rule: can a scenario start before an earlier one that the gate refused?
NoOneOvertakes == overtaken = {}

=============================================================================
