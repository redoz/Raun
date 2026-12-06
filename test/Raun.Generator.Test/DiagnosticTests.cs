using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Raun.Generator.Test;

/// <summary>Every RAUN rule, as a build reports it: code outside the lowerable subset is flagged,
/// valid code stays clean. Read through <see cref="GeneratorHarness.DiagnoseAsync"/>, so a test states
/// the rule, not which component reports it.</summary>
public class DiagnosticTests
{
    private static async Task<ImmutableArray<Diagnostic>> Analyze(string scenario) =>
        await GeneratorHarness.DiagnoseAsync(SampleSources.Dsl + scenario);

    private static void AssertHas(ImmutableArray<Diagnostic> diagnostics, string id) =>
        Assert.Contains(diagnostics, d => d.Id == id);

    /// <summary>For tests asserting a diagnostic is absent — requires the source to actually compile.</summary>
    private static Task<ImmutableArray<Diagnostic>> AnalyzeCompilable(string source) =>
        GeneratorHarness.DiagnoseAsync(source, requireCompilable: true);


    [Fact]
    public void The_analyzer_owns_only_the_rules_that_are_not_about_lowering_a_scenario_body()
    {
        // Everything about what a [Scenario] body may contain is the parser's, reported by the
        // generator; a second walker judging the same body is how the two used to drift apart.
        var analyzer = new Raun.Generator.Analysis.ScenarioAnalyzer();

        Assert.Equal(
            ["RAUN000", "RAUN008", "RAUN009", "RAUN014", "RAUN015", "RAUN016", "RAUN022", "RAUN024", "RAUN027", "RAUN028", "RAUN029", "RAUN030", "RAUN031", "RAUN032", "RAUN033", "RAUN036", "RAUN037"],
            analyzer.SupportedDiagnostics.Select(d => d.Id).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Valid_scenarios_produce_no_diagnostics()
    {
        Assert.Empty(await AnalyzeCompilable(SampleSources.Dsl + SampleSources.LinearScenario));
        Assert.Empty(await AnalyzeCompilable(SampleSources.Dsl + SampleSources.TupleScenario));
        Assert.Empty(await AnalyzeCompilable(SampleSources.Dsl + SampleSources.ArrayScenario));
        Assert.Empty(await AnalyzeCompilable(SampleSources.Dsl + SampleSources.LinqScenario));
    }

    [Fact]
    public async Task RAUN001_non_async_task_scenario()
    {
        var diagnostics = await Analyze(
            """
            public sealed class S : AppointmentSuite { [Scenario] public void Bad() { } }
            """);

        AssertHas(diagnostics, "RAUN001");
    }

    [Fact]
    public async Task RAUN002_statement_without_await()
    {
        var diagnostics = await Analyze(
            """
            public sealed class S : AppointmentSuite { [Scenario] public async Task Bad() { var x = 5; } }
            """);

        AssertHas(diagnostics, "RAUN002");
    }

    [Theory]
    [InlineData("Ranges.Range(1, 2).Select(i => Given.AvailableSlot()).ToArray()")]
    [InlineData("Enumerable.Range(1, 2).AsOne().Select(i => Given.AvailableSlot()).ToArray()")]
    [InlineData("Enumerable.Range(1, -2).Select(i => Given.AvailableSlot()).ToArray()")]
    public async Task RAUN002_a_LINQ_group_is_only_System_Linqs_own_range(string group)
    {
        // The steps are laid out from what Enumerable.Range, Select and ToArray do. A method that only
        // shares a name does something else, and a negative count throws.
        var diagnostics = await Analyze(
            $$"""
            public static class Ranges
            {
                public static System.Collections.Generic.IEnumerable<int> Range(int start, int count) => new[] { start };
                public static System.Collections.Generic.IEnumerable<int> AsOne(this System.Collections.Generic.IEnumerable<int> source) => source.Take(1);
            }
            public sealed class S : AppointmentSuite { [Scenario] public async Task Bad() { await {{group}}; } }
            """);

        AssertHas(diagnostics, "RAUN002");
    }

    [Fact]
    public async Task RAUN003_loops_are_still_rejected()
    {
        var diagnostics = await Analyze(
            """
            public sealed class S : AppointmentSuite
            {
                [Scenario] public async Task Bad()
                {
                    foreach (var i in new[] { 1, 2 }) { await Given.AvailableSlot(); }
                }
            }
            """);

        AssertHas(diagnostics, "RAUN003");
    }

    [Fact]
    public async Task RAUN003_while_switch_and_try_are_still_rejected()
    {
        AssertHas(await Analyze(
            """
            public sealed class S : AppointmentSuite
            {
                [Scenario] public async Task Bad()
                {
                    while (true) { await Given.AvailableSlot(); }
                }
            }
            """), "RAUN003");

        AssertHas(await Analyze(
            """
            public sealed class S : AppointmentSuite
            {
                [Scenario] public async Task Bad()
                {
                    try { await Given.AvailableSlot(); } catch { }
                }
            }
            """), "RAUN003");
    }

    [Fact]
    public async Task RAUN003_message_points_at_putting_the_loop_inside_a_step()
    {
        var diagnostics = await Analyze(
            """
            public sealed class S : AppointmentSuite
            {
                [Scenario] public async Task Bad()
                {
                    for (var i = 0; i < 2; i++) { await Given.AvailableSlot(); }
                }
            }
            """);

        var loop = Assert.Single(diagnostics, d => d.Id == "RAUN003");
        Assert.Contains(
            "inside a step",
            loop.GetMessage(System.Globalization.CultureInfo.InvariantCulture),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task RAUN003_no_longer_fires_on_a_supported_if()
    {
        var diagnostics = await AnalyzeCompilable(
            SampleSources.ConditionalDsl + SampleSources.IfElseScenario);

        Assert.DoesNotContain(diagnostics, d => d.Id == "RAUN003");
    }


    [Fact]
    public async Task Supported_conditional_scenarios_produce_no_diagnostics()
    {
        Assert.Empty(await AnalyzeCompilable(
            SampleSources.ConditionalDsl + SampleSources.IfElseScenario));
        Assert.Empty(await AnalyzeCompilable(
            SampleSources.ConditionalDsl + SampleSources.BareIfScenario));
        Assert.Empty(await AnalyzeCompilable(
            SampleSources.ConditionalDsl + SampleSources.NestedIfScenario));
        Assert.Empty(await AnalyzeCompilable(
            SampleSources.ConditionalDsl + SampleSources.OperatorTrueScenario));
        Assert.Empty(await AnalyzeCompilable(
            SampleSources.ConditionalDsl + SampleSources.ConditionalOverwriteScenario));
    }

    [Fact]
    public async Task RAUN011_bare_expression_condition()
    {
        var source = SampleSources.ConditionalDsl +
            """

            public sealed class S : CondSuite
            {
                [Scenario] public async Task Bad()
                {
                    var patient = await Given.PatientExists("Jane");
                    if (patient.Name.Length > 3)
                        await When.Notify(patient);
                }
            }
            """;

        AssertHas(await GeneratorHarness.DiagnoseAsync(source), "RAUN011");
    }

    [Fact]
    public async Task RAUN011_awaited_non_dsl_condition()
    {
        var source = SampleSources.ConditionalDsl +
            """

            public sealed class S : CondSuite
            {
                [Scenario] public async Task Bad()
                {
                    var patient = await Given.PatientExists("Jane");
                    if (await Task.FromResult(true))
                        await When.Notify(patient);
                }
            }
            """;

        AssertHas(await GeneratorHarness.DiagnoseAsync(source), "RAUN011");
    }

    [Fact]
    public async Task RAUN011_condition_result_is_not_usable_as_a_condition()
    {
        // Patient has no conversion to bool and no operator true, so it cannot drive an `if`.
        var source = SampleSources.ConditionalDsl +
            """

            public sealed class S : CondSuite
            {
                [Scenario] public async Task Bad()
                {
                    var patient = await Given.PatientExists("Jane");
                    if (await Given.PatientExists("Bob"))
                        await When.Notify(patient);
                }
            }
            """;

        AssertHas(await GeneratorHarness.DiagnoseAsync(source), "RAUN011");
    }

    [Fact]
    public async Task A_local_assigned_in_one_arm_and_read_only_there_lowers()
    {
        // Retired RAUN012 refused this; the definition map lowers it (the local is branch-local), and
        // every shape it used to catch is now RAUN002 at a non-step initializer, or a C# error.
        var source = SampleSources.ConditionalDsl +
            """

            public sealed class S : CondSuite
            {
                [Scenario("arm only")] public async Task Ok()
                {
                    var patient = await Given.PatientExists("Jane");
                    Appointment appointment;
                    if (await Given.IsPriority())
                    {
                        appointment = await When.CreateUrgent(patient);
                        await Then.AppointmentExists(appointment);
                    }
                }
            }
            """;

        Assert.Empty(await AnalyzeCompilable(source));
        GeneratorHarness.Run(source).AssertCompiles();
    }

    [Fact]
    public async Task Reassignment_within_one_arm_lowers()
    {
        // Two definitions inside the SAME arm are fine — the definition map keeps the last one.
        var source = SampleSources.ConditionalDsl +
            """

            public sealed class S : CondSuite
            {
                [Scenario("double assign")] public async Task Ok()
                {
                    var patient = await Given.PatientExists("Jane");
                    var appointment = await When.CreateStandard(patient);
                    if (await Given.IsPriority())
                    {
                        appointment = await When.CreateUrgent(patient);
                        appointment = await When.CreateUrgent(patient);
                    }

                    await Then.AppointmentExists(appointment);
                }
            }
            """;

        Assert.Empty(await AnalyzeCompilable(source));
    }

    [Fact]
    public async Task RAUN004_non_dsl_await()
    {
        var diagnostics = await Analyze(
            """
            public sealed class S : AppointmentSuite
            {
                [Scenario] public async Task Bad() { await Task.Delay(1); }
            }
            """);

        AssertHas(diagnostics, "RAUN004");
    }

    [Fact]
    public async Task RAUN005_invalid_dsl_return_type()
    {
        // A DSL member that returns a non-task type.
        var source =
            """
            using System.Threading.Tasks;
            using Raun;
            namespace Bad;
            public sealed partial class BadGiven : Given<NoWorld>
            {
                public int NotATask() => 1;
            }

            public abstract class BadSuite : Scenarios<NoWorld>
            {
                public BadGiven Given => Steps<BadGiven>();
            }
            public sealed class S : BadSuite
            {
                [Scenario] public async Task Bad() { await Given.NotATask(); }
            }
            """;

        AssertHas(await GeneratorHarness.DiagnoseAsync(source), "RAUN005");
    }

    [Fact]
    public async Task RAUN006_non_dsl_tuple_element()
    {
        var diagnostics = await Analyze(
            """
            public sealed class S : AppointmentSuite
            {
                [Scenario] public async Task Bad()
                {
                    var (a, b) = await (Given.AvailableSlot(), Task.FromResult(1));
                }
            }
            """);

        AssertHas(diagnostics, "RAUN006");
    }

    [Fact]
    public async Task RAUN033_parameter_requires_cases()
    {
        var diagnostics = await Analyze(
            """
            public sealed class S : AppointmentSuite
            {
                [Scenario] public async Task Bad(string name)
                {
                    var patient = await Given.PatientExists(name);
                }
            }
            """);

        AssertHas(diagnostics, "RAUN033");
    }

    [Fact]
    public async Task RAUN033_missing_cases_is_reported_before_compound_argument_lowering()
    {
        // Missing rows own the diagnostic even when a parameter occurs inside an expression.
        var diagnostics = await Analyze(
            """
            public sealed class S : AppointmentSuite
            {
                [Scenario] public async Task Bad(string name)
                {
                    var patient = await Given.PatientExists(name + "!");
                }
            }
            """);

        AssertHas(diagnostics, "RAUN033");
    }

    [Fact]
    public async Task RAUN008_unbound_display_name_placeholder()
    {
        var source =
            """
            using System.Threading.Tasks;
            using Raun;
            namespace Bad;
            public sealed partial class BadGiven : Given<NoWorld>
            {
                [StepName("greet {missing}")]
                public Task Foo() => Task.CompletedTask;
            }

            public abstract class BadSuite : Scenarios<NoWorld>
            {
                public BadGiven Given => Steps<BadGiven>();
            }
            """;

        AssertHas(await GeneratorHarness.DiagnoseAsync(source), "RAUN008");
    }


    [Fact]
    public async Task RAUN009_unannotated_resource_parameter()
    {
        // A resource-typed parameter with no [Read]/[Updated]/[Deleted] role — there is no default.
        var source =
            """
            using System.Threading.Tasks;
            using Raun;
            namespace Bad;
            public sealed record User(string Email) : IResource<User>
            {
                public static ResourceKey KeyFor(User instance) => instance.Email;
            }
            public sealed partial class BadWhen : When<NoWorld>
            {
                [StepName("suspending the user")]
                public async Task Suspend(User user) { await Task.Yield(); }
            }

            public abstract class BadSuite : Scenarios<NoWorld>
            {
                public BadWhen When => Steps<BadWhen>();
            }
            """;

        AssertHas(await GeneratorHarness.DiagnoseAsync(source), "RAUN009");
    }

    [Fact]
    public async Task RAUN009_unannotated_resource_return()
    {
        // A resource-typed return with no return role — there is no default.
        var source =
            """
            using System.Threading.Tasks;
            using Raun;
            namespace Bad;
            public sealed record User(string Email) : IResource<User>
            {
                public static ResourceKey KeyFor(User instance) => instance.Email;
            }
            public sealed partial class BadGiven : Given<NoWorld>
            {
                [StepName("a user exists")]
                public async Task<User> AUser()
                {
                    await Task.Yield();
                    return new User("jane@acme.com");
                }
            }

            public abstract class BadSuite : Scenarios<NoWorld>
            {
                public BadGiven Given => Steps<BadGiven>();
            }
            """;

        AssertHas(await GeneratorHarness.DiagnoseAsync(source), "RAUN009");
    }

    [Theory]
    [InlineData("User[]")]
    [InlineData("System.Collections.Generic.IReadOnlyList<User>")]
    [InlineData("System.Collections.Generic.IEnumerable<User>")]
    [InlineData("System.Collections.Generic.List<User>")]
    public async Task RAUN009_unannotated_resource_collection(string collection)
    {
        // A collection of resources needs its access declared like a single one. The runtime tracks
        // every element of any IEnumerable<T>, so the analyzer must see more than arrays.
        var source =
            $$"""
            using System.Threading.Tasks;
            using Raun;
            namespace Bad;
            public sealed record User(string Email) : IResource<User>
            {
                public static ResourceKey KeyFor(User instance) => instance.Email;
            }
            public sealed partial class BadWhen : When<NoWorld>
            {
                [StepName("suspending the users")]
                public async Task Suspend({{collection}} users) { await Task.Yield(); }

                [StepName("the users")]
                public async Task<{{collection}}> Users() { await Task.Yield(); return default!; }
            }

            public abstract class BadSuite : Scenarios<NoWorld>
            {
                public BadWhen When => Steps<BadWhen>();
            }
            """;

        var diagnostics = await GeneratorHarness.DiagnoseAsync(source);
        Assert.Equal(2, diagnostics.Count(d => d.Id == "RAUN009"));
    }

    [Theory]
    [InlineData("System.Collections.Generic.IReadOnlyList<User>")]
    [InlineData("System.Collections.Generic.List<User>")]
    public async Task RAUN009_clean_when_a_resource_collection_declares_access(string collection)
    {
        var source =
            $$"""
            using System.Threading.Tasks;
            using Raun;
            namespace Good;
            public sealed record User(string Email) : IResource<User>
            {
                public static ResourceKey KeyFor(User instance) => instance.Email;
            }
            public sealed partial class GoodWhen : When<NoWorld>
            {
                [StepName("suspending the users")]
                public async Task Suspend([Updated] {{collection}} users) { await Task.Yield(); }

                [StepName("the users")]
                [return: Read]
                public async Task<{{collection}}> Users() { await Task.Yield(); return default!; }
            }

            public abstract class GoodSuite : Scenarios<NoWorld>
            {
                public GoodWhen When => Steps<GoodWhen>();
            }
            """;

        Assert.DoesNotContain(await GeneratorHarness.DiagnoseAsync(source), d => d.Id.StartsWith("RAUN", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RAUN009_clean_when_roles_are_declared()
    {
        // Every resource param/return in the resource DSL carries a role attribute.
        var diagnostics = await AnalyzeCompilable(
            SampleSources.ResourceDsl + SampleSources.ResourceScenario);

        Assert.DoesNotContain(diagnostics, d => d.Id == "RAUN009");
    }

    [Fact]
    public async Task RAUN009_does_not_fire_on_non_resource_types()
    {
        // Plain records carry no resource interface, so role-free params/returns are fine.
        var diagnostics = await AnalyzeCompilable(SampleSources.Dsl + SampleSources.LinearScenario);

        Assert.DoesNotContain(diagnostics, d => d.Id == "RAUN009");
    }


    private const string LineageDsl =
        """
        using System.Threading.Tasks;
        using Raun;
        namespace Bad;
        public sealed record User(string Email) : IResource<User> { public static ResourceKey KeyFor(User i) => i.Email; }
        public sealed record Account(string Id) : IResource<Account> { public static ResourceKey KeyFor(Account i) => i.Id; }

        """;

    [Fact]
    public async Task Links_reject_unknown_roles()
    {
        var source = LineageDsl + """
            public sealed class Assigned : CreatedAttribute {
                public sealed class UserAttribute : ResourceLinkAttribute<User, ReadAttribute>;
            }
            public sealed class Actions : When<NoWorld> {
                [return: Assigned] public Task<Account> Assign([Read, Link<Assigned>("Ghost")] User who) => Task.FromResult(new Account("a"));
            }
            """;
        AssertHas(await GeneratorHarness.DiagnoseAsync(source, requireCompilable: true), "RAUN032");
    }

    [Fact]
    public async Task Links_require_an_existing_source_application()
    {
        var source = LineageDsl + """
            public sealed class Assigned : UpdatedAttribute { public sealed class UserAttribute : ResourceLinkAttribute<User, ReadAttribute>; }
            public sealed class Actions : When<NoWorld> {
                public Task Assign([Read, Link<Assigned>("User", Source = Subject.Return)] User who) => Task.CompletedTask;
            }
            """;
        AssertHas(await GeneratorHarness.DiagnoseAsync(source, requireCompilable: true), "RAUN032");
    }

    [Fact]
    public async Task Links_cannot_bind_the_source_parameter_as_its_own_target()
    {
        var source = LineageDsl + """
            public sealed class Assigned : UpdatedAttribute { public sealed class UserAttribute : ResourceLinkAttribute<User, ReadAttribute>; }
            public sealed class Actions : When<NoWorld> {
                public Task Assign([Assigned, Link<Assigned>("User")] User who) => Task.CompletedTask;
            }
            """;
        AssertHas(await GeneratorHarness.DiagnoseAsync(source, requireCompilable: true), "RAUN032");
    }

    [Fact]
    public async Task Valid_links_bind_parameter_or_return_owners()
    {
        var source = LineageDsl + """
            public sealed class Assigned : UpdatedAttribute { public sealed class UserAttribute : ResourceLinkAttribute<User, ReadAttribute>; }
            public sealed class Opened : CreatedAttribute { public sealed class UserAttribute : ResourceLinkAttribute<User, ReadAttribute>; }
            public sealed class Actions : When<NoWorld> {
                public Task Assign([Assigned] Account account, [Assigned.User] User who) => Task.CompletedTask;
                [return: Opened] public Task<Account> Open([Opened.User] User who) => Task.FromResult(new Account("a"));
            }
            """;
        Assert.Empty(await GeneratorHarness.DiagnoseAsync(source, requireCompilable: true));
    }

    // A DSL whose steps declare every kind of parameter access on one resource type, so a scenario
    // can put any two of them side by side in a parallel group.
    private const string ConflictDsl =
        """
        using System.Linq;
        using System.Threading.Tasks;
        using Raun;
        namespace Conflicts;
        public sealed record Patient(string Name) : IResource<Patient>
        {
            public static ResourceKey KeyFor(Patient instance) => instance.Name;
        }
        public sealed record Note(string Text) : IResource<Note>
        {
            public static ResourceKey KeyFor(Note instance) => instance.Text;
        }
        public sealed partial class ConflictGiven : Given<NoWorld>
        {
            [StepName("patient {name} exists")]
            [return: Created]
            public async Task<Patient> PatientExists(string name) { await Task.Yield(); return new Patient(name); }
        }

        public sealed class Noted : CreatedAttribute { public sealed class PatientAttribute : ResourceLinkAttribute<Patient, ReadAttribute>; }
        public sealed partial class ConflictWhen : When<NoWorld>
        {
            [StepName("renaming the patient")]
            public async Task Rename([Updated] Patient patient, string name) { await Task.Yield(); }

            [StepName("suspending the patient")]
            public async Task Suspend([Updated] Patient patient) { await Task.Yield(); }

            [StepName("deleting the patient")]
            public async Task Delete([Deleted] Patient patient) { await Task.Yield(); }

            [StepName("attaching a note")]
            [return: Noted]
            public async Task<Note> AttachNote([Noted.Patient] Patient patient, string text) { await Task.Yield(); return new Note(text); }

            [StepName("tagging the patient {tag}")]
            [return: Created]
            public async Task<Note> Tag([Updated] Patient patient, int tag) { await Task.Yield(); return new Note($"tag-{tag}"); }
        }

        public sealed partial class ConflictThen : Then<NoWorld>
        {
            [StepName("the patient can sign in")]
            public Task CanSignIn([Read] Patient patient) => Task.CompletedTask;

            [StepName("the patient has a name")]
            public Task HasName([Read] Patient patient) => Task.CompletedTask;
        }

        public abstract class ConflictSuite : Scenarios<NoWorld>
        {
            public ConflictGiven Given => Steps<ConflictGiven>();
            public ConflictWhen When => Steps<ConflictWhen>();
            public ConflictThen Then => Steps<ConflictThen>();
        }
        """;

    /// <param name="body">Scenario-body statements inserted after the two `Given.PatientExists` steps.</param>
    /// <remarks>Every body is compiled (<c>requireCompilable: true</c>): the conflict DSL's steps all
    /// return plain <c>Task</c> or <c>Task&lt;T&gt;</c>, and <c>ScenarioAwaiters</c> covers both the
    /// all-<c>Task&lt;T&gt;</c> and all-<c>Task</c> parallel forms, so a body that fails to compile is a
    /// test bug rather than an analyzer input.</remarks>
    private static Task<ImmutableArray<Diagnostic>> AnalyzeConflict(string body) =>
        GeneratorHarness.DiagnoseAsync(ConflictDsl +
            $$"""
            public sealed class S : ConflictSuite
            {
                [Scenario("s")]
                public async Task Run()
                {
                    var patient = await Given.PatientExists("Jane");
                    var other = await Given.PatientExists("Bob");
            {{body}}
                }
            }
            """, requireCompilable: true);


    [Fact]
    public async Task RAUN013_two_parallel_mutations_of_one_local()
    {
        var diagnostics = await AnalyzeConflict(
            """
                    await (When.Rename(patient, "J"), When.Suspend(patient));
            """);

        var diagnostic = Assert.Single(diagnostics, d => d.Id == "RAUN013");
        var message = diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture);
        Assert.Contains("Rename", message);
        Assert.Contains("Suspend", message);
        Assert.Contains("'patient'", message);
    }

    [Fact]
    public async Task RAUN013_parallel_mutation_and_read_of_one_local()
    {
        var diagnostics = await AnalyzeConflict(
            """
                    await (When.Suspend(patient), Then.CanSignIn(patient));
            """);

        AssertHas(diagnostics, "RAUN013");
    }

    [Fact]
    public async Task RAUN013_lineage_target_conflicts_with_a_parallel_mutation()
    {
        var diagnostics = await AnalyzeConflict(
            """
                    var notes = await new[] { When.AttachNote(patient, "a"), When.Tag(patient, 1) };
            """);

        // AttachNote's References confers a shared role on `patient`; Tag mutates it.
        AssertHas(diagnostics, "RAUN013");
    }

    [Fact]
    public async Task RAUN013_clean_for_parallel_reads()
    {
        var diagnostics = await AnalyzeConflict(
            """
                    await (Then.CanSignIn(patient), Then.HasName(patient));
            """);

        Assert.DoesNotContain(diagnostics, d => d.Id == "RAUN013");
    }

    [Fact]
    public async Task RAUN013_clean_for_lineage_target_beside_a_read()
    {
        var diagnostics = await AnalyzeConflict(
            """
                    var notes = await new[] { When.AttachNote(patient, "a"), When.AttachNote(patient, "b") };
                    await Then.CanSignIn(patient);
            """);

        Assert.DoesNotContain(diagnostics, d => d.Id == "RAUN013");
    }

    [Fact]
    public async Task RAUN013_clean_for_different_locals()
    {
        var diagnostics = await AnalyzeConflict(
            """
                    await (When.Suspend(patient), When.Suspend(other));
            """);

        Assert.DoesNotContain(diagnostics, d => d.Id == "RAUN013");
    }

    [Fact]
    public async Task RAUN013_clean_for_sequential_mutations()
    {
        var diagnostics = await AnalyzeConflict(
            """
                    await When.Rename(patient, "J");
                    await When.Suspend(patient);
                    await When.Delete(patient);
            """);

        Assert.DoesNotContain(diagnostics, d => d.Id == "RAUN013");
    }

    [Fact]
    public async Task RAUN013_linq_unroll_mutating_an_outer_local()
    {
        var diagnostics = await AnalyzeConflict(
            """
                    var tags = await Enumerable.Range(1, 2).Select(i => When.Tag(patient, i)).ToArray();
            """);

        AssertHas(diagnostics, "RAUN013");
    }

    [Fact]
    public async Task RAUN013_linq_unroll_with_one_element_is_clean()
    {
        var diagnostics = await AnalyzeConflict(
            """
                    var tags = await Enumerable.Range(1, 1).Select(i => When.Tag(patient, i)).ToArray();
            """);

        Assert.DoesNotContain(diagnostics, d => d.Id == "RAUN013");
    }

    [Fact]
    public async Task RAUN013_matches_named_arguments()
    {
        var diagnostics = await AnalyzeConflict(
            """
                    await (When.Rename(name: "J", patient: patient), When.Suspend(patient: patient));
            """);

        AssertHas(diagnostics, "RAUN013");
    }

    [Fact]
    public async Task RAUN013_does_not_fire_on_the_resource_sample_scenarios()
    {
        foreach (var scenario in new[] { SampleSources.ResourceScenario, SampleSources.BookingScenario, SampleSources.LineageScenario })
        {
            var diagnostics = await AnalyzeCompilable(SampleSources.ResourceDsl + scenario);
            Assert.DoesNotContain(diagnostics, d => d.Id == "RAUN013");
        }
    }

    /// <summary>A step body around <paramref name="registration"/>, which sees `ctx` (the step's own
    /// context, copied into a local) and `id` (a plain captured value).</summary>
    private static Task<ImmutableArray<Diagnostic>> AnalyzeCleanup(string registration, bool requireCompilable = false) =>
        GeneratorHarness.DiagnoseAsync(
            $$"""
            using System.Threading.Tasks;
            using Raun;
            namespace Cleanups;
            public static class Db
            {
                public static Task Delete(int id) => Task.CompletedTask;
            }
            public sealed partial class CleanupGiven : Given<NoWorld>
            {
                [StepName("a row exists")]
                public Task<int> RowExists()
                {
                    var ctx = Context;
                    var id = 42;
            {{registration}}
                    return Task.FromResult(id);
                }
            }

            public abstract class CleanupSuite : Scenarios<NoWorld>
            {
                public CleanupGiven Given => Steps<CleanupGiven>();
            }
            """, requireCompilable);


    [Fact]
    public async Task RAUN014_captured_step_context_in_a_parameterless_cleanup()
    {
        var diagnostics = await AnalyzeCleanup(
            """
                        ctx?.OnTeardown(() =>
                        {
                            ctx.Log("deleting");
                            return Db.Delete(id);
                        });
            """);

        var diagnostic = Assert.Single(diagnostics, d => d.Id == "RAUN014");
        Assert.Contains("'ctx'", diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RAUN014_captured_step_context_beside_the_teardown_parameter()
    {
        var diagnostics = await AnalyzeCleanup(
            """
                        ctx?.OnTeardown(teardown =>
                        {
                            ctx.Log("deleting");
                            return Db.Delete(id);
                        });
            """);

        AssertHas(diagnostics, "RAUN014");
    }

    [Fact]
    public async Task RAUN014_flags_the_kind_overload_and_a_captured_context_local()
    {
        var diagnostics = await AnalyzeCleanup(
            """
                        var step = ctx;
                        ctx?.OnTeardown(Cleanup.Required, () =>
                        {
                            step?.AddAttachment("deleted", "row");
                            return Db.Delete(id);
                        });
            """);

        AssertHas(diagnostics, "RAUN014");
    }

    [Fact]
    public async Task RAUN014_clean_when_the_teardown_context_is_used()
    {
        var diagnostics = await AnalyzeCleanup(
            """
                        ctx?.OnTeardown(teardown =>
                        {
                            teardown.Log("deleting");
                            teardown.AddAttachment("deleted", "row");
                            return Db.Delete(id);
                        });
            """, requireCompilable: true);

        Assert.DoesNotContain(diagnostics, d => d.Id == "RAUN014");
    }

    [Fact]
    public async Task RAUN014_clean_for_a_cleanup_that_touches_no_context()
    {
        var diagnostics = await AnalyzeCleanup(
            """
                        ctx?.OnTeardown(() => Db.Delete(id));
                        ctx?.OnTeardown(Cleanup.Required, () => Db.Delete(id));
            """, requireCompilable: true);

        Assert.DoesNotContain(diagnostics, d => d.Id == "RAUN014");
    }

    [Fact]
    public async Task RAUN014_clean_for_the_ambient_context_inside_the_cleanup()
    {
        // ScenarioContext.Current IS the teardown context while cleanups run.
        var diagnostics = await AnalyzeCleanup(
            """
                        ctx?.OnTeardown(() =>
                        {
                            ScenarioContext.Current?.Log("deleting");
                            return Db.Delete(id);
                        });
            """, requireCompilable: true);

        Assert.DoesNotContain(diagnostics, d => d.Id == "RAUN014");
    }

    [Fact]
    public async Task RAUN014_does_not_fire_on_context_use_outside_the_cleanup()
    {
        var diagnostics = await AnalyzeCleanup(
            """
                        ctx?.Log("created");
                        ctx?.OnTeardown(() => Db.Delete(id));
                        ctx?.Log("registered");
            """, requireCompilable: true);

        Assert.DoesNotContain(diagnostics, d => d.Id == "RAUN014");
    }

    [Fact]
    public async Task Contended_resource_samples_flag_only_Audits_inert_assembly_wide_shared_use()
    {
        // UsesDsl's assembly-level [assembly: Uses<Audit>] has no exclusive counterpart anywhere, and
        // (with UsesFreeScenario in play) two scenarios now use it, so RAUN016 is correct to flag Audit
        // as inert. Database and Smtp stay clean: Database gets an exclusive use from its step, and
        // Smtp is used by only one scenario (below RAUN016's two-scenario floor). Analyzed directly via
        // GeneratorHarness.AnalyzeAsync (NOT the Dsl-prepending Analyze() helper): UsesDsl declares its
        // own file-scoped `namespace UsesDemo;`, which cannot follow SampleSources.Dsl's own
        // `namespace Demo;` in the same compilation unit — exactly like every other UsesDsl-based test
        // (GeneratorSnapshotTests.Uses_scenario, UsesLoweringTests) already analyzes it standalone.
        var diagnostics = await AnalyzeCompilable(
            SampleSources.UsesDsl + SampleSources.UsesScenario + SampleSources.UsesFreeScenario);

        var d = Assert.Single(diagnostics);
        Assert.Equal("RAUN016", d.Id);
        Assert.Contains("Audit", d.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RAUN015_contended_resource_without_a_kind()
    {
        var diagnostics = await GeneratorHarness.DiagnoseAsync(
            """
            using Raun;
            public sealed class Db : IContendedResource;
            """);

        var d = Assert.Single(diagnostics, d => d.Id == "RAUN015");
        Assert.Contains("Db", d.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RAUN015_contended_resource_with_two_kinds()
    {
        var diagnostics = await GeneratorHarness.DiagnoseAsync(
            """
            using Raun;
            [ExclusiveResource, SharedResource]
            public sealed class Db : IContendedResource;
            """);

        AssertHas(diagnostics, "RAUN015");
    }

    [Fact]
    public async Task RAUN015_pool_of_nothing()
    {
        var diagnostics = await GeneratorHarness.DiagnoseAsync(
            """
            using Raun;
            [PooledResource(0)]
            public sealed class Smtp : IContendedResource;
            """);

        AssertHas(diagnostics, "RAUN015");
    }

    [Fact]
    public async Task A_type_that_is_not_a_contended_resource_is_left_alone()
    {
        Assert.Empty(await AnalyzeCompilable(
            """
            public sealed class Plain;
            """));
    }

    // RAUN016: a resource is permanently inert when it is [SharedResource], used by two or more
    // scenarios, and no scenario uses it exclusively — a Pooled resource never qualifies, whatever its
    // capacity and scenario count (see ReportInertContendedResources' doc comment for why). Builds a
    // self-contained compilation with one DSL step and one [Scenario] per element of
    // `scenarioUsesClauses`, each carrying that clause's [Uses<Db>] attribute (or none, for an empty
    // string). Independent of SampleSources — RAUN016 doesn't need the shared DSL's other scenarios.
    private static string ContendedResourceScenarios(string resourceDeclaration, params string[] scenarioUsesClauses)
    {
        var scenarios = string.Join("\n\n", scenarioUsesClauses.Select((clause, i) =>
            $$"""
            public sealed class Scenario{{i}} : StepsSuite
            {
                [Scenario("s{{i}}")]
                {{clause}}
                public async Task Run{{i}}()
                {
                    await Given.Step();
                }
            }
            """));

        return $$"""
            using System.Threading.Tasks;
            using Raun;

            {{resourceDeclaration}}

            public sealed class StepsGiven : Given<NoWorld>
            {
                public Task Step() => Task.CompletedTask;
            }

            public abstract class StepsSuite : Scenarios<NoWorld>
            {
                public StepsGiven Given => Steps<StepsGiven>();
            }

            {{scenarios}}
            """;
    }

    private const string SharedDb =
        """
        [SharedResource]
        public sealed class Db : IContendedResource;
        """;

    private const string ExclusiveDb =
        """
        [ExclusiveResource]
        public sealed class Db : IContendedResource;
        """;

    private const string PooledDbCapacityTwo =
        """
        [PooledResource(2)]
        public sealed class Db : IContendedResource;
        """;

    [Fact]
    public async Task RAUN016_shared_resource_used_by_two_scenarios_neither_exclusive()
    {
        var diagnostics = await GeneratorHarness.DiagnoseAsync(
            ContendedResourceScenarios(SharedDb, "[Uses<Db>]", "[Uses<Db>]"));

        var d = Assert.Single(diagnostics, x => x.Id == "RAUN016");
        Assert.Contains("Db", d.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RAUN016_does_not_fire_when_one_use_is_exclusive()
    {
        var diagnostics = await AnalyzeCompilable(
            ContendedResourceScenarios(SharedDb, "[Uses<Db>]", "[Uses<Db>(LockMode.Exclusive)]"));

        Assert.DoesNotContain(diagnostics, d => d.Id == "RAUN016");
    }

    [Fact]
    public async Task RAUN016_does_not_fire_on_a_pooled_resource_at_its_capacity_floor()
    {
        // usingScenarioCount (2) <= capacity (2): the pool is not yet binding, but that is
        // work-in-progress, not permanently inert — one more scenario and it starts serializing
        // access. The ruling (see ReportInertContendedResources' doc comment) is that only a
        // [SharedResource] with no exclusive user is permanently inert; a Pooled resource never
        // qualifies, whatever its capacity and scenario count.
        var diagnostics = await AnalyzeCompilable(
            ContendedResourceScenarios(PooledDbCapacityTwo, "[Uses<Db>]", "[Uses<Db>]"));

        Assert.DoesNotContain(diagnostics, d => d.Id == "RAUN016");
    }

    [Fact]
    public async Task RAUN016_does_not_fire_on_a_pooled_resource_over_its_capacity()
    {
        var diagnostics = await AnalyzeCompilable(
            ContendedResourceScenarios(PooledDbCapacityTwo, "[Uses<Db>]", "[Uses<Db>]", "[Uses<Db>]"));

        Assert.DoesNotContain(diagnostics, d => d.Id == "RAUN016");
    }

    [Fact]
    public async Task RAUN016_does_not_fire_on_a_resource_used_by_only_one_scenario()
    {
        var diagnostics = await AnalyzeCompilable(
            ContendedResourceScenarios(SharedDb, "[Uses<Db>]"));

        Assert.DoesNotContain(diagnostics, d => d.Id == "RAUN016");
    }

    [Fact]
    public async Task RAUN016_does_not_fire_on_an_exclusive_resource_used_by_two_scenarios()
    {
        var diagnostics = await AnalyzeCompilable(
            ContendedResourceScenarios(ExclusiveDb, "[Uses<Db>]", "[Uses<Db>]"));

        Assert.DoesNotContain(diagnostics, d => d.Id == "RAUN016");
    }

    [Fact]
    public async Task RAUN016_fires_only_once_no_matter_how_many_scenarios_use_the_resource()
    {
        var diagnostics = await GeneratorHarness.DiagnoseAsync(
            ContendedResourceScenarios(SharedDb, "[Uses<Db>]", "[Uses<Db>]", "[Uses<Db>]", "[Uses<Db>]", "[Uses<Db>]"));

        Assert.Single(diagnostics, x => x.Id == "RAUN016");
    }

    [Fact]
    public async Task RAUN016_union_includes_an_exclusive_use_declared_on_a_called_dsl_step_method()
    {
        // Scenario0's own [Uses<Db>] is Shared, so it counts toward the two-scenario floor even if the
        // step-site union were dropped — the ONLY exclusive use here sits on the DSL step method
        // Scenario0 calls. If CollectScenarioUses stopped walking invoked-method attributes, Scenario0
        // would reduce to Shared only, anyExclusive would be false, and this would incorrectly report
        // RAUN016 on a suite that is, in fact, protected.
        var diagnostics = await AnalyzeCompilable(
            """
            using System.Threading.Tasks;
            using Raun;

            [SharedResource]
            public sealed class Db : IContendedResource;

            public sealed class StepsGiven : Given<NoWorld>
            {
                [Uses<Db>(LockMode.Exclusive)]
                public Task ExclusiveStep() => Task.CompletedTask;

                public Task PlainStep() => Task.CompletedTask;
            }

            public abstract class StepsSuite : Scenarios<NoWorld>
            {
                public StepsGiven Given => Steps<StepsGiven>();
            }

            public sealed class Scenario0 : StepsSuite
            {
                [Scenario("s0")]
                [Uses<Db>]
                public async Task Run0()
                {
                    await Given.ExclusiveStep();
                }
            }

            public sealed class Scenario1 : StepsSuite
            {
                [Scenario("s1")]
                [Uses<Db>]
                public async Task Run1()
                {
                    await Given.PlainStep();
                }
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Id == "RAUN016");
    }

    [Fact]
    public async Task RAUN016_union_includes_an_exclusive_use_declared_on_a_containing_class()
    {
        // Scenario0's own [Uses<Db>] (on the scenario method) is Shared, so it counts toward the
        // two-scenario floor even if the containing-class site were dropped — the ONLY exclusive use
        // here sits on Scenario0's containing class. If CollectScenarioUses stopped walking containing
        // types, Scenario0 would reduce to Shared only, anyExclusive would be false, and this would
        // incorrectly report RAUN016 on a suite that is, in fact, protected.
        var diagnostics = await AnalyzeCompilable(
            """
            using System.Threading.Tasks;
            using Raun;

            [SharedResource]
            public sealed class Db : IContendedResource;

            public sealed class StepsGiven : Given<NoWorld>
            {
                public Task Step() => Task.CompletedTask;
            }

            public abstract class StepsSuite : Scenarios<NoWorld>
            {
                public StepsGiven Given => Steps<StepsGiven>();
            }

            [Uses<Db>(LockMode.Exclusive)]
            public sealed class Scenario0 : StepsSuite
            {
                [Scenario("s0")]
                [Uses<Db>]
                public async Task Run0()
                {
                    await Given.Step();
                }
            }

            public sealed class Scenario1 : StepsSuite
            {
                [Scenario("s1")]
                [Uses<Db>]
                public async Task Run1()
                {
                    await Given.Step();
                }
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Id == "RAUN016");
    }

    [Theory]
    [InlineData("if (await Given.IsPriority() && await Given.IsRegular())", "it combines conditions with '&&'")]
    [InlineData("if (await Given.IsPriority() || await Given.IsRegular())", "it combines conditions with '||'")]
    [InlineData("var priority = await Given.IsPriority(); if (priority)", "it reads 'priority', a step result held in a local")]
    [InlineData("if (await Given.PatientExists(\"Bob\"))", "'PatientExists' returns 'Task<Patient>', which cannot decide an 'if' by itself")]
    [InlineData("if (await Task.FromResult(true))", "'Task.FromResult' is not a step call")]
    [InlineData("if (!await Given.IsPriority())", "it computes on an awaited value")]
    public async Task RAUN011_says_which_wrong_form_the_condition_is(string condition, string reason)
    {
        var source = SampleSources.ConditionalDsl +
            $$"""

            public sealed class S : CondSuite
            {
                [Scenario] public async Task Bad()
                {
                    var patient = await Given.PatientExists("Jane");
                    {{condition}}
                        await When.Notify(patient);
                }
            }
            """;

        var diagnostic = Assert.Single(await GeneratorHarness.DiagnoseAsync(source), d => d.Id == "RAUN011");
        Assert.Contains(reason, diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\"\", \"auth\"", "key is empty")]
    [InlineData("\"area\", \"\"", "value is empty")]
    [InlineData("\" area\", \"auth\"", "leading or trailing whitespace")]
    [InlineData("\"area\", \"auth \"", "leading or trailing whitespace")]
    [InlineData("\"ar=ea\", \"auth\"", "'='")]
    [InlineData("\"area\", \"a|b\"", "'|'")]
    [InlineData("\"area\", \"a*\"", "'*'")]
    [InlineData("\"area\", \"[x]\"", "'['")]
    [InlineData("\"ar:ea\", \"auth\"", "':'")]
    [InlineData("\"phase\", \"Given\"", "reserved")]
    [InlineData("\"Scenario\", \"x\"", "reserved")]
    public async Task RAUN037_invalid_tag(string arguments, string reason)
    {
        var diagnostics = await GeneratorHarness.DiagnoseAsync(
            "using Raun;\n[Tag(" + arguments + ")]\npublic static class Tagged;\n");

        var d = Assert.Single(diagnostics, d => d.Id == "RAUN037");
        Assert.Contains(reason, d.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RAUN037_is_reported_on_every_tag_site()
    {
        var diagnostics = await GeneratorHarness.DiagnoseAsync(
            """
            using Raun;
            [assembly: Tag("", "assembly")]
            [Tag("", "attribute class")]
            public sealed class AuthAttribute : System.Attribute;
            public static class Tagged
            {
                [Tag("", "method")]
                public static void M() { }
            }
            """);

        Assert.Equal(3, diagnostics.Count(d => d.Id == "RAUN037"));
    }

    [Fact]
    public async Task RAUN037_accepts_a_well_formed_tag()
    {
        var diagnostics = await GeneratorHarness.DiagnoseAsync(
            """
            using Raun;
            [assembly: Tag("suite", "appointments")]
            [Tag("owner", "payments team")]
            [Tag("area", "auth-v2.1")]
            public static class Tagged;
            """);

        Assert.DoesNotContain(diagnostics, d => d.Id == "RAUN037");
    }
}
