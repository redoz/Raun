using Microsoft.CodeAnalysis;
using Raun.Generator;

namespace Raun.CodeFixes;

internal static class ResourceActionChoices
{
    private static readonly string[] Builtins = ["CreatedAttribute", "ReadAttribute", "UpdatedAttribute", "DeletedAttribute"];

    internal static IEnumerable<ResourceActionInfo> Get(Compilation compilation, ISymbol within, bool deriving)
    {
        var builtins = Builtins
            .Select(name => compilation.GetTypeByMetadataName("Raun." + name)).OfType<INamedTypeSymbol>();
        var domainAssemblies = compilation.SourceModule.ReferencedAssemblySymbols
            .Where(assembly => assembly.Name != "Raun" && assembly.Modules
                .Any(module => module.ReferencedAssemblySymbols.Any(reference => reference.Name == "Raun")));
        var candidates = builtins.Concat(Types(compilation.Assembly.GlobalNamespace))
            .Concat(domainAssemblies.SelectMany(assembly => Types(assembly.GlobalNamespace)));
        foreach (var type in candidates)
        {
            if ((!deriving || !type.IsSealed) && compilation.IsSymbolAccessibleWithin(type, within)
                && ResourceCodeModel.TryGetAction(compilation, type, out var action))
                yield return action!;
        }
    }

    private static IEnumerable<INamedTypeSymbol> Types(INamespaceOrTypeSymbol container)
    {
        foreach (var member in container.GetMembers())
        {
            if (member is INamedTypeSymbol type)
            {
                yield return type;
                foreach (var nested in Types(type))
                    yield return nested;
            }
            else if (member is INamespaceSymbol space)
                foreach (var child in Types(space))
                    yield return child;
        }
    }
}
