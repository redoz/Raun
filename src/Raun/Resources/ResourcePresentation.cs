using System.ComponentModel;
using System.Reflection;

namespace Raun;

internal static class ResourcePresentation
{
    internal static string Name(Type type)
        => type.GetCustomAttribute<DisplayNameAttribute>(inherit: true)?.DisplayName is { Length: > 0 } name
            ? name : type.Name;

    internal static string Display(ResourceIdentity resource) => $"{resource.Kind.DisplayName}:{resource.Key}";

    internal static string Data(object value)
    {
        var text = value.ToString() ?? string.Empty;
        var type = value.GetType();
        foreach (var name in new[] { type.Name, Name(type) })
        {
            if (text.StartsWith(name + " {", StringComparison.Ordinal))
            {
                return text[(name.Length + 1)..];
            }
        }
        return text;
    }
}
