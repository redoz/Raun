using System.Composition.Hosting;
using Microsoft.CodeAnalysis.CodeFixes;
using Xunit;

namespace Raun.CodeFixes.Test;

/// <summary>
/// The IDE finds code fixes through MEF, not by type. A provider that compiles and passes its tests
/// but lacks its export never shows a lightbulb. Where the package puts the assembly is checked by
/// Raun.PackageTests, against the packed package.
/// </summary>
public sealed class EditorExportTests
{
    [Fact]
    public void Every_code_fix_provider_is_exported_for_the_IDE()
    {
        var assembly = typeof(CreateResourceActionCodeFixProvider).Assembly;
        using var container = new ContainerConfiguration().WithAssembly(assembly).CreateContainer();

        var exported = container.GetExports<CodeFixProvider>().Select(provider => provider.GetType()).ToHashSet();
        var declared = assembly.GetTypes()
            .Where(type => !type.IsAbstract && typeof(CodeFixProvider).IsAssignableFrom(type))
            .ToHashSet();

        Assert.NotEmpty(declared);
        Assert.Equal(declared, exported);
    }
}
