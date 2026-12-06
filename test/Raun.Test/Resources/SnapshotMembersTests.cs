using System.Text.Json;
using System.Text.Json.Serialization;
using Raun.Model;
using Raun.Reporting.Html;
using Xunit;

namespace Raun.Test.Resources;

public sealed class SnapshotMembersTests
{
    private const string Secret = "123-45-6789";

    private static ResourceIdentityResolver PersonIdOnly()
    {
        var resolver = new ResourceIdentityResolver();
        resolver.SnapshotMembers<Person>(nameof(Person.Id));
        return resolver;
    }

    private static async Task<string?> Snapshot<T>(ResourceIdentityResolver resolver, T value) where T : notnull
    {
        var context = new ScenarioContext("step", "step", null, resolver, null, CancellationToken.None);
        resolver.Identify<T>(_ => "key");
        await context.Resources.Read(value);
        return Assert.Single(context.Resources.Effects).DataSnapshot;
    }

    [Fact]
    public async Task Only_the_named_members_of_a_type_are_captured()
    {
        using var snapshot = JsonDocument.Parse((await Snapshot(PersonIdOnly(), new Person("7", Secret)))!);
        Assert.Equal(["$id", "Id"], snapshot.RootElement.EnumerateObject().Select(property => property.Name));
    }

    [Fact]
    public async Task The_rule_follows_the_value_into_other_objects_and_declared_types()
    {
        // A separate instance in each place: a repeated one is written once and referenced after that.
        static Employee Person() => new("7", Secret, "manager");
        var snapshot = await Snapshot(PersonIdOnly(), new Order("o1", Person(), Person(), [Person()], new() { ["owner"] = Person() }));
        Assert.NotNull(snapshot);
        Assert.Contains("o1", snapshot, StringComparison.Ordinal);
        Assert.Equal(5, snapshot.Split("\"Id\":\"7\"").Length);
        Assert.DoesNotContain(Secret, snapshot, StringComparison.Ordinal);
        Assert.DoesNotContain("manager", snapshot, StringComparison.Ordinal);
    }

    [Fact]
    public async Task No_members_means_no_snapshot_and_object_covers_every_type()
    {
        var person = new ResourceIdentityResolver();
        person.SnapshotMembers<Person>();
        Assert.Null(await Snapshot(person, new Person("7", Secret)));
        var everything = new ResourceIdentityResolver();
        everything.SnapshotMembers<object>();
        Assert.Null(await Snapshot(everything, new Order("o1", null, null, [], [])));
    }

    [Fact]
    public async Task A_restricted_type_that_cannot_be_filtered_is_not_captured()
    {
        var resolver = new ResourceIdentityResolver();
        resolver.SnapshotMembers<Converted>(nameof(Converted.Id));
        Assert.Null(await Snapshot(resolver, new Holder(new Converted("7"))));
    }

    [Fact]
    public async Task Extension_data_is_a_member_like_any_other()
    {
        var resolver = new ResourceIdentityResolver();
        resolver.SnapshotMembers<Extended>(nameof(Extended.Id));
        var snapshot = await Snapshot(resolver, new Extended { Id = "7", Rest = { ["Ssn"] = Secret } });
        Assert.Contains("\"Id\":\"7\"", snapshot, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, snapshot, StringComparison.Ordinal);
    }

    [Fact]
    public void The_data_format_prints_the_filtered_snapshot()
    {
        var resolver = PersonIdOnly();
        resolver.Identify<Person>(person => person.Id);
        resolver.Identify<Order>(order => order.Id);
        var person = new Person("7", Secret);
        var message = StepMessage.Create(new MessageFormattingContext(resolver), $"{person:data} {new Order("o1", person, null, [], []):data}");
        Assert.StartsWith("{\"Id\":\"7\"} {\"Id\":\"o1\",", message.Text, StringComparison.Ordinal);
        Assert.All(message.Parts, part => Assert.DoesNotContain(Secret, part.Text + part.Data + part.Snapshot, StringComparison.Ordinal));
    }

    [Fact]
    public void A_name_that_is_not_a_member_is_rejected()
        => Assert.Throws<ArgumentException>(() => new ResourceIdentityResolver().SnapshotMembers<Person>("Idd"));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_run_switch_leaves_snapshots_out_of_the_report(bool include)
    {
        var context = new ScenarioContext("step", "step", null, CancellationToken.None);
        context.Resources.Identify<Person>(person => person.Id);
        var person = new Person("7", Secret);
        await context.Resources.Read(person);
        context.Log($"Saw {person:id}");
        var node = new ScenarioNode
        {
            Index = 0, StepId = "step", Phase = "When", OperationName = "read", DisplayNameTemplate = "read", DependsOn = [],
            Invoke = (_, _) => Task.FromResult<object?>(null),
        };
        var definition = new ScenarioDefinition { ScenarioId = "sc", DisplayName = "sc", MethodName = "N.T", Namespace = "", TypeName = "N", Nodes = [node] };
        var path = Path.Combine(Path.GetTempPath(), "raun-snapshots-" + Guid.NewGuid().ToString("N") + ".html");
        try
        {
            var sink = new HtmlReportSink(path, TimeProvider.System) { IncludeSnapshots = include };
            await sink.PublishAsync(new Raun.Reporting.ScenarioStarted(definition));
            await sink.PublishAsync(new Raun.Reporting.StepFinished(definition, new StepResult
            {
                Node = node, Status = StepStatus.Passed, StartedAt = DateTimeOffset.UnixEpoch, Effects = context.Resources.Effects, LogEntries = context.LogEntries,
            }));
            await sink.PublishAsync(new Raun.Reporting.RunFinished());
            var html = await File.ReadAllTextAsync(path);
            Assert.Equal(include, html.Contains(Secret, StringComparison.Ordinal));
            Assert.Contains("Saw 7", html, StringComparison.Ordinal);
        }
        finally { File.Delete(path); }
    }

    public interface IPerson { string Id { get; } string Ssn { get; } }
    public record Person(string Id, string Ssn) : IPerson;
    public sealed record Employee(string Id, string Ssn, string Role) : Person(Id, Ssn);
    public sealed record Order(string Id, Person? Buyer, IPerson? Approver, IReadOnlyList<object> People, Dictionary<string, IPerson> Roles);
    public sealed record Holder(Converted Value);

    [JsonConverter(typeof(Converter))]
    public sealed record Converted(string Id);

    public sealed class Converter : JsonConverter<Converted>
    {
        public override Converted Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => throw new NotSupportedException();
        public override void Write(Utf8JsonWriter writer, Converted value, JsonSerializerOptions options) => writer.WriteStringValue(Secret);
    }

    public sealed class Extended
    {
        public required string Id { get; init; }
        [JsonExtensionData] public Dictionary<string, object> Rest { get; init; } = [];
    }
}
