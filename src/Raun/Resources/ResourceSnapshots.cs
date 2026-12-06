using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Raun;

/// <summary>Captures resource values as JSON, limited to the members a host allows per type.</summary>
internal sealed class ResourceSnapshots
{
    private static readonly JsonSerializerOptions Whole = Options(ReferenceHandler.Preserve);

    private readonly Lock _gate = new();
    private volatile Filter? _filter;

    /// <summary>Whether any type is restricted. A value's <c>ToString()</c> is then no safe stand-in for it.</summary>
    internal bool IsRestricted => _filter is not null;

    internal void Restrict(Type type, string[] members)
    {
        // An interface does not report the members it inherits.
        Type[] sources = [type, .. type.GetInterfaces()];
        foreach (var name in members)
        {
            if (!sources.Any(source => source.GetMember(name, MemberTypes.Property | MemberTypes.Field, BindingFlags.Public | BindingFlags.Instance).Length > 0))
            {
                throw new ArgumentException($"'{type.Name}' has no public property or field '{name}'.", nameof(members));
            }
        }

        lock (_gate)
        {
            var rules = new Dictionary<Type, HashSet<string>>(_filter?.Rules ?? []) { [type] = new(members, StringComparer.Ordinal) };
            _filter = new Filter(rules);
        }
    }

    internal string? Capture(object? value) => _filter is { } filter ? Serialize(value, filter, filter.Snapshot) : Serialize(value, null, Whole);

    /// <summary>The allowed data as it reads in a message, without the snapshot's reference ids.</summary>
    internal string? Preview(object value) => _filter is { } filter ? Serialize(value, filter, filter.Preview) : Serialize(value, null, Whole);

    private static string? Serialize(object? value, Filter? filter, JsonSerializerOptions options)
    {
        if (value is null or ResourceIdentity || filter?.Hides(value.GetType()) == true) { return null; }
        try { return JsonSerializer.Serialize(value, value.GetType(), options); }
        catch (Exception)
        {
            // Report evidence must not fail a scenario when a resource cannot be serialized.
            return null;
        }
    }

    private static JsonSerializerOptions Options(ReferenceHandler references) => new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        IncludeFields = true,
        ReferenceHandler = references,
    };

    /// <summary>One immutable set of rules with the serializer contracts built for it.</summary>
    private sealed class Filter
    {
        internal Filter(Dictionary<Type, HashSet<string>> rules)
        {
            Rules = rules;
            var contracts = new DefaultJsonTypeInfoResolver { Modifiers = { Restrict } };
            Snapshot = new(Options(ReferenceHandler.Preserve)) { TypeInfoResolver = contracts };
            Preview = new(Options(ReferenceHandler.IgnoreCycles)) { TypeInfoResolver = contracts };
        }

        internal Dictionary<Type, HashSet<string>> Rules { get; }
        internal JsonSerializerOptions Snapshot { get; }
        internal JsonSerializerOptions Preview { get; }

        /// <summary>Whether a rule allows nothing of this type.</summary>
        internal bool Hides(Type type) => Rules.Any(rule => rule.Value.Count == 0 && rule.Key.IsAssignableFrom(type));

        private bool Allows(Type type, string member)
            => Rules.All(rule => !rule.Key.IsAssignableFrom(type) || rule.Value.Contains(member));

        private void Restrict(JsonTypeInfo contract)
        {
            if (contract.Kind != JsonTypeInfoKind.Object)
            {
                // A converter or a collection decides for itself what it writes, so nothing can be held back.
                if (Rules.Keys.Any(type => type.IsAssignableFrom(contract.Type)))
                {
                    throw new NotSupportedException($"A snapshot of '{contract.Type}' cannot be limited to chosen members.");
                }
                return;
            }

            foreach (var property in contract.Properties)
            {
                var member = (property.AttributeProvider as MemberInfo)?.Name ?? property.Name;
                var condition = property.ShouldSerialize;
                // By the value's own type: the contract may be an interface's or a base class's.
                property.ShouldSerialize = (owner, value) => Allows(owner.GetType(), member) && (condition is null || condition(owner, value));
            }
        }
    }
}
