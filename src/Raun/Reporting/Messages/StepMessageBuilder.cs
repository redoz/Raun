using System.Collections;
using System.Text;

namespace Raun;

/// <summary>Materializes resource-aware message parts without retaining source values.</summary>
public sealed class StepMessageBuilder
{
    private readonly MessageFormattingContext _context;
    private readonly List<StepMessagePart> _parts = [];

    public StepMessageBuilder(MessageFormattingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
    }

    public StepMessageBuilder AppendLiteral(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length > 0)
        {
            _parts.Add(new(value));
        }
        return this;
    }

    public StepMessageBuilder AppendFormatted<T>(T value, int alignment = 0, string? format = null)
        => AppendFormatted(typeof(T), value, alignment, format);

    public StepMessageBuilder AppendFormatted(ReadOnlySpan<char> value, int alignment = 0, string? format = null)
        => AppendPlainText(value.ToString(), alignment);

    internal StepMessageBuilder AppendPlainText(string value, int alignment)
        => AppendPart(new(value), alignment);

    internal StepMessageBuilder AppendFormatted(Type declaredType, object? value, int alignment, string? format)
    {
        var part = Format(declaredType, value, format);
        if (part.Resource.HasValue)
        {
            part = part with { Snapshot = _context.Resolver.Snapshots.Capture(value) };
        }
        return AppendPart(part, alignment);
    }

    private StepMessageBuilder AppendPart(StepMessagePart part, int alignment)
    {
        var text = alignment < 0 ? part.Text.PadRight(-alignment) : part.Text.PadLeft(alignment);
        _parts.Add(part with { Text = text });
        return this;
    }

    public StepMessage Build() => new(_parts);

    private StepMessagePart Format(Type declaredType, object? value, string? format, int depth = 0)
    {
        if (value is null)
        {
            return new(string.Empty);
        }

        ResourceIdentity? identity;
        try
        {
            identity = _context.Resolver.TryResolve(declaredType, value, out var resolved) ? resolved : null;
        }
        catch (Exception)
        {
            // User key selectors must never fail a scenario or trigger a second ToString attempt.
            return new(declaredType.Name);
        }

        try
        {
            if (identity is { } resource)
            {
                if (!resource.Kind.IsValid || resource.Key.Value is null)
                {
                    // Default public identity/key structs cannot form usable report references.
                    return new(declaredType.Name);
                }
                var label = _context.Labels.Resolve(_context.Resolver, resource, declaredType, value);
                if (string.IsNullOrEmpty(format))
                {
                    return new(label, resource) { Label = label };
                }
                if (string.Equals(format, "id", StringComparison.Ordinal))
                {
                    return new(resource.Key.ToString(), resource) { Label = label };
                }
                if (string.Equals(format, "data", StringComparison.Ordinal))
                {
                    if (value is ResourceIdentity)
                    {
                        return new(label, resource) { Label = label };
                    }
                    var snapshots = _context.Resolver.Snapshots;
                    var data = snapshots.IsRestricted ? snapshots.Preview(value) ?? "data unavailable" : ResourcePresentation.Data(value);
                    var truncated = data.Length > 16_384;
                    data = Prefix(data, 16_384);
                    var inline = data.Replace("\r\n", " ", StringComparison.Ordinal)
                        .Replace('\r', ' ').Replace('\n', ' ');
                    if (inline.Length > 160 || truncated)
                    {
                        inline = Prefix(inline, 159) + "…";
                    }
                    return new(inline, resource, data, truncated) { Label = label };
                }
            }

            var text = Ordinary(value, format, depth);
            return new(text, identity);
        }
        catch (Exception)
        {
            // Formatting is evidence only. Keep an already-resolved reference without retrying.
            return new(identity.HasValue ? "data unavailable" : declaredType.Name, identity);
        }
    }

    private string Ordinary(object value, string? format, int depth)
    {
        if (_context.FormatProvider?.GetFormat(typeof(ICustomFormatter)) is ICustomFormatter custom)
        {
            var result = custom.Format(format, value, _context.FormatProvider);
            if (result is not null)
            {
                return result;
            }
        }

        if (value is IEnumerable values && IsStoredCollection(value))
        {
            return Elements(values, format, depth);
        }

        return value is IFormattable formattable
            ? formattable.ToString(format, _context.FormatProvider) ?? string.Empty
            : value.ToString() ?? string.Empty;
    }

    private const int MaxElements = 10;
    private const int MaxElementsLength = 160;
    private const int MaxDepth = 2;

    /// <summary>
    /// Whether a collection holds its elements, so that reading them for a title runs none of the
    /// suite's code: an array, a .NET collection, or what a collection expression creates. A LINQ query
    /// or an iterator may be endless, slow, or meant to be read once. A type of the suite's own keeps
    /// its <c>ToString</c>.
    /// </summary>
    private static bool IsStoredCollection(object value)
    {
        var type = value.GetType();
        return value is Array
            || type.Namespace?.StartsWith("System.Collections", StringComparison.Ordinal) == true
            || type.Name.StartsWith("<>z__ReadOnly", StringComparison.Ordinal);
    }

    /// <summary>The first elements, each written as it would be on its own: <c>[anna, bo, …]</c>.</summary>
    private string Elements(IEnumerable values, string? format, int depth)
    {
        if (depth == MaxDepth)
        {
            return "[…]";
        }

        var text = new StringBuilder("[");
        var count = 0;
        foreach (var element in values is IDictionary entries ? Entries(entries, format, depth) : Items(values, format, depth))
        {
            text.Append(count == 0 ? "" : ", ");
            if (count++ == MaxElements || text.Length + element.Length > MaxElementsLength)
            {
                text.Append('…');
                break;
            }

            text.Append(element);
        }

        return text.Append(']').ToString();
    }

    private IEnumerable<string> Items(IEnumerable values, string? format, int depth)
    {
        // The declared element type, because that is what a resource is recognised by.
        var elementType = values.GetType().GetElementType()
            ?? Array.Find(values.GetType().GetInterfaces(), i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))?.GetGenericArguments()[0];
        foreach (var value in values)
        {
            yield return Element(elementType, value, format, depth);
        }
    }

    private IEnumerable<string> Entries(IDictionary entries, string? format, int depth)
    {
        foreach (DictionaryEntry entry in entries)
        {
            yield return $"{Element(null, entry.Key, format, depth)}: {Element(null, entry.Value, format, depth)}";
        }
    }

    private string Element(Type? declaredType, object? value, string? format, int depth)
        => value is null ? "null" : Format(declaredType ?? value.GetType(), value, format, depth + 1).Text;

    private static string Prefix(string value, int limit)
    {
        if (value.Length <= limit)
        {
            return value;
        }
        if (limit > 0 && char.IsHighSurrogate(value[limit - 1]) && char.IsLowSurrogate(value[limit]))
        {
            limit--;
        }
        return value[..limit];
    }
}
