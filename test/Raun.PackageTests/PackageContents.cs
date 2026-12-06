using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace Raun.PackageTests;

/// <summary>
/// Checks on what the packages contain, as opposed to whether one consumer happens to build. Both
/// rules guard a failure a consumer on the .NET 10 SDK meets and a build on the repository's own
/// SDK cannot: an analyzer the older compiler refuses to load, and a dependency the older target
/// framework should not be asked for.
/// </summary>
public static partial class PackageContents
{
    /// <summary>
    /// Every analyzer under <c>analyzers/dotnet/roslynX.Y</c> must reference Microsoft.CodeAnalysis
    /// X.Y or lower. NuGet picks the folder by name alone; a compiler older than the assembly's real
    /// reference then skips it with warning CS9057 and generates nothing. Returns what it checked.
    /// </summary>
    public static IReadOnlyList<string> VerifyAnalyzersMatchTheirRoslynFolder(string feed)
    {
        var checkedAssemblies = new List<string>();
        foreach (var package in Directory.EnumerateFiles(feed, "*.nupkg"))
        {
            using var archive = ZipFile.OpenRead(package);
            foreach (var entry in archive.Entries)
            {
                var match = RoslynFolder().Match(entry.FullName);
                if (!match.Success)
                {
                    continue;
                }

                var declared = new Version(
                    int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture),
                    int.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture));
                foreach (var (name, version) in RoslynReferences(entry))
                {
                    var referenced = new Version(version.Major, version.Minor);
                    Assert.True(
                        referenced <= declared,
                        $"{Path.GetFileName(package)}: {entry.FullName} references {name} {version}, but its folder "
                        + $"promises a compiler with Roslyn {declared} can load it. Such a compiler skips the analyzer (CS9057).");
                    checkedAssemblies.Add($"{entry.FullName} references {name} {referenced} (folder {declared})");
                }
            }
        }

        Assert.NotEmpty(checkedAssemblies);
        return checkedAssemblies;
    }

    /// <summary>
    /// A package's <c>net10.0</c> dependency group must not demand a Microsoft.Extensions.* or
    /// System.* package newer than 10.x: a consumer on .NET 10 that pins its transitive packages
    /// fails restore with NU1109. Returns what it checked.
    /// </summary>
    public static IReadOnlyList<string> VerifyNet10DependenciesStayOn10(string feed)
    {
        var checkedDependencies = new List<string>();
        foreach (var package in Directory.EnumerateFiles(feed, "*.nupkg"))
        {
            using var archive = ZipFile.OpenRead(package);
            using var stream = archive.Entries.Single(e => e.FullName.EndsWith(".nuspec", StringComparison.Ordinal)).Open();
            var groups = XDocument.Load(stream).Descendants().Where(e => e.Name.LocalName == "group");
            foreach (var group in groups.Where(g => (string?)g.Attribute("targetFramework") == "net10.0"))
            {
                foreach (var dependency in group.Elements().Where(e => e.Name.LocalName == "dependency"))
                {
                    var id = (string)dependency.Attribute("id")!;
                    if (!id.StartsWith("Microsoft.Extensions.", StringComparison.Ordinal)
                        && !id.StartsWith("System.", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var range = (string)dependency.Attribute("version")!;
                    var major = int.Parse(LeadingMajor().Match(range).Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                    Assert.True(
                        major <= 10,
                        $"{Path.GetFileName(package)}: the net10.0 group depends on {id} {range}. "
                        + "A .NET 10 consumer pinning transitive packages at 10.x fails restore (NU1109).");
                    checkedDependencies.Add($"{Path.GetFileName(package)}: {id} {range}");
                }
            }
        }

        Assert.NotEmpty(checkedDependencies);
        return checkedDependencies;
    }

    /// <summary>
    /// A Raun package depends on another Raun package at exactly its own version (<c>[x]</c>). They
    /// are built and tested as a set, and the members they call on each other may change in any
    /// release, so an open range would let a consumer mix versions that restore and compile and then
    /// fail at run time. Returns what it checked.
    /// </summary>
    public static IReadOnlyList<string> VerifyRaunDependenciesAreExact(string feed)
    {
        var checkedDependencies = new List<string>();
        foreach (var package in Directory.EnumerateFiles(feed, "*.nupkg"))
        {
            using var archive = ZipFile.OpenRead(package);
            using var stream = archive.Entries.Single(e => e.FullName.EndsWith(".nuspec", StringComparison.Ordinal)).Open();
            var nuspec = XDocument.Load(stream);
            var metadata = nuspec.Descendants().Single(e => e.Name.LocalName == "metadata");
            var own = metadata.Elements().Single(e => e.Name.LocalName == "version").Value;
            foreach (var dependency in nuspec.Descendants().Where(e => e.Name.LocalName == "dependency"))
            {
                var id = (string)dependency.Attribute("id")!;
                if (id != "Raun" && !id.StartsWith("Raun.", StringComparison.Ordinal))
                {
                    continue;
                }

                var range = (string)dependency.Attribute("version")!;
                Assert.True(
                    range == "[" + own + "]",
                    $"{Path.GetFileName(package)} depends on {id} {range}; it must be exactly [{own}].");
                checkedDependencies.Add($"{Path.GetFileName(package)}: {id} {range}");
            }
        }

        Assert.NotEmpty(checkedDependencies);
        return checkedDependencies;
    }

    /// <summary>
    /// The Raun package carries the editor code fixes, <c>Raun.CodeFixes.dll</c>, in the same
    /// analyzer folder as the generator, and nothing the IDE supplies itself. The IDE loads the fixes
    /// from there; the compiler loads only the generator and the analyzers. Bundling
    /// Microsoft.CodeAnalysis or System.Composition, or a runtime or generator assembly that
    /// references the fixes, would put Roslyn Workspaces into a compiler or test-host load.
    /// Returns what it checked.
    /// </summary>
    public static IReadOnlyList<string> VerifyEditorFixesShipBesideTheGenerator(string feed)
    {
        var package = Assert.Single(Directory.EnumerateFiles(feed, "*.nupkg"), file => RaunPackage().IsMatch(Path.GetFileName(file)));
        using var archive = ZipFile.OpenRead(package);
        var fixes = Assert.Single(archive.Entries, e => e.FullName.EndsWith("/Raun.CodeFixes.dll", StringComparison.Ordinal));
        var generator = Assert.Single(archive.Entries, e => e.FullName.EndsWith("/Raun.Generator.dll", StringComparison.Ordinal));
        Assert.True(
            RoslynFolder().IsMatch(fixes.FullName) && Path.GetDirectoryName(fixes.FullName) == Path.GetDirectoryName(generator.FullName),
            $"{fixes.FullName} must sit beside {generator.FullName}, in an analyzers/dotnet/roslynX.Y folder.");
        var checkedItems = new List<string> { $"{fixes.FullName} sits beside {generator.FullName}" };

        var bundled = archive.Entries
            .Where(e => e.Name.StartsWith("Microsoft.CodeAnalysis", StringComparison.Ordinal)
                || e.Name.StartsWith("System.Composition", StringComparison.Ordinal))
            .Select(e => e.FullName)
            .ToList();
        Assert.True(bundled.Count == 0, $"{Path.GetFileName(package)} bundles what the IDE supplies: {string.Join(", ", bundled)}");

        var loadedOutsideTheEditor = archive.Entries
            .Where(e => e.FullName.StartsWith("lib/", StringComparison.Ordinal) && e.FullName.EndsWith(".dll", StringComparison.Ordinal))
            .Append(generator);
        foreach (var entry in loadedOutsideTheEditor)
        {
            var editorOnly = References(entry)
                .Where(name => name == "Raun.CodeFixes"
                    || name.Contains("Workspaces", StringComparison.Ordinal)
                    || name.StartsWith("System.Composition", StringComparison.Ordinal))
                .ToList();
            Assert.True(editorOnly.Count == 0, $"{entry.FullName} references editor-only {string.Join(", ", editorOnly)}");
            checkedItems.Add($"{entry.FullName} references no editor assembly");
        }

        using var stream = archive.Entries.Single(e => e.FullName.EndsWith(".nuspec", StringComparison.Ordinal)).Open();
        var dependencies = XDocument.Load(stream).Descendants()
            .Where(e => e.Name.LocalName == "dependency")
            .Select(e => (string)e.Attribute("id")!)
            .Where(id => id == "Raun.CodeFixes" || id.Contains("CodeAnalysis", StringComparison.Ordinal))
            .ToList();
        Assert.True(dependencies.Count == 0, $"{Path.GetFileName(package)} depends on {string.Join(", ", dependencies)}");
        checkedItems.Add($"{Path.GetFileName(package)} depends on no Roslyn package");
        return checkedItems;
    }

    private static List<string> References(ZipArchiveEntry entry)
    {
        using var buffer = new MemoryStream();
        using (var stream = entry.Open())
        {
            stream.CopyTo(buffer);
        }

        buffer.Position = 0;
        using var pe = new PEReader(buffer);
        var metadata = pe.GetMetadataReader();
        return metadata.AssemblyReferences
            .Select(handle => metadata.GetString(metadata.GetAssemblyReference(handle).Name))
            .ToList();
    }

    private static List<(string Name, Version Version)> RoslynReferences(ZipArchiveEntry entry)
    {
        using var buffer = new MemoryStream();
        using (var stream = entry.Open())
        {
            stream.CopyTo(buffer);
        }

        buffer.Position = 0;
        using var pe = new PEReader(buffer);
        var metadata = pe.GetMetadataReader();
        return metadata.AssemblyReferences
            .Select(handle => metadata.GetAssemblyReference(handle))
            .Select(reference => (Name: metadata.GetString(reference.Name), reference.Version))
            .Where(reference => reference.Name.StartsWith("Microsoft.CodeAnalysis", StringComparison.Ordinal))
            .ToList();
    }

    [GeneratedRegex(@"^analyzers/dotnet/roslyn(\d+)\.(\d+)/.*\.dll$", RegexOptions.None, 1000)]
    private static partial Regex RoslynFolder();

    [GeneratedRegex(@"^Raun\.\d.*\.nupkg$", RegexOptions.None, 1000)]
    private static partial Regex RaunPackage();

    [GeneratedRegex(@"(\d+)\.", RegexOptions.None, 1000)]
    private static partial Regex LeadingMajor();
}
