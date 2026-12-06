using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Raun.Coverage.Projects;

internal static partial class SolutionLocator
{
    private static readonly EnumerationOptions Readable = new() { IgnoreInaccessible = true, AttributesToSkip = 0 };

    /// <summary>
    /// The directory to look for a test application's solution from: where it was started, unless that solution
    /// is not the one it was built from. With several clones or worktrees, <c>dotnet run --project</c> started in
    /// one of them can run the tests of another, and the sources of the first say nothing about those.
    /// </summary>
    public static string SourceDirectory(string invocationDirectory, string? applicationPath)
    {
        if (string.IsNullOrEmpty(applicationPath)) { return invocationDirectory; }
        var output = Path.GetDirectoryName(Path.GetFullPath(applicationPath))!;
        if (Resolve(invocationDirectory) is { } invoked && Projects(new FileInfo(invoked)).Any(IsAbove)) { return invocationDirectory; }
        string? built;
        try { built = Resolve(output); }
        catch (InvalidOperationException) { return invocationDirectory; }
        // Output need not be below its project (UseArtifactsOutput), so a project of the same name will do here.
        // Without either, the output only happens to be in some solution's directory.
        return built is not null && Projects(new FileInfo(built)).Any(project => IsAbove(project)
            || string.Equals(Path.GetFileNameWithoutExtension(project), Path.GetFileNameWithoutExtension(applicationPath), StringComparison.OrdinalIgnoreCase))
            ? output : invocationDirectory;

        bool IsAbove(string project) => output.StartsWith(Path.GetDirectoryName(project) + Path.DirectorySeparatorChar,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    public static string? Resolve(string directory)
    {
        for (var current = new DirectoryInfo(directory); current is not null; current = current.Parent)
        {
            var solutions = current.EnumerateFiles("*", Readable).Where(f => f.Extension is ".sln" or ".slnx")
                .OrderByDescending(file => file.Extension == ".slnx").ThenBy(file => file.Name, StringComparer.Ordinal).ToArray();
            if (solutions.Length == 0) { continue; }
            if (solutions.Length > 1)
            {
                var projects = Projects(solutions[0]);
                if (!solutions.Skip(1).All(solution => projects.SetEquals(Projects(solution))))
                {
                    throw new InvalidOperationException("Several solutions are applicable; classified coverage cannot select one unambiguously.");
                }
            }
            return solutions[0].FullName;
        }
        return null;
    }

    internal static HashSet<string> Projects(FileInfo solution)
    {
        IEnumerable<string> paths;
        if (solution.Extension == ".slnx")
        {
            using var reader = XmlReader.Create(solution.FullName, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            paths = XDocument.Load(reader).Descendants("Project").Select(node => (string?)node.Attribute("Path") ?? "").ToArray();
        }
        else
        {
            paths = ProjectEntry().Matches(File.ReadAllText(solution.FullName)).Select(match => match.Groups[1].Value)
                .Where(path => path.EndsWith("proj", StringComparison.OrdinalIgnoreCase)).ToArray();
        }
        return paths.Select(path => Path.GetFullPath(Path.Combine(solution.DirectoryName!, path.Replace('\\', Path.DirectorySeparatorChar))))
            .ToHashSet(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    }

    [GeneratedRegex("^Project\\([^)]*\\) = \"[^\"]*\", \"([^\"]+)\"", RegexOptions.Multiline)]
    private static partial Regex ProjectEntry();
}
