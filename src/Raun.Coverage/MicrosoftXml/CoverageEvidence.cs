using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis;
using Raun.Coverage.Coverlet;
using Raun.Coverage.Inventory;

namespace Raun.Coverage.MicrosoftXml;

/// <summary>
/// The collected evidence about one project, indexed by source file. Every lookup goes through here, so a
/// path is compared, a module is matched and a source document is verified by the same rule everywhere.
/// Not thread-safe: one analysis uses it from one flow.
/// </summary>
internal sealed class CoverageEvidence(IReadOnlyList<CoverageModule> modules)
{
    /// <summary>Paths are compared as the operating system usually does: ignoring case only on Windows.</summary>
    internal static readonly StringComparer PathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private readonly Dictionary<string, string> _normalized = new(StringComparer.Ordinal);
    private readonly Dictionary<CoverageModule, ModuleIndex> _indexes = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<(SyntaxTree Tree, CoverageSource Source), bool> _verified = [];
    private readonly Dictionary<(SyntaxTree Tree, string Assembly), CoverageRange[]> _merged = [];
    private readonly Dictionary<(SyntaxTree Tree, string Assembly), SourceRangeIndex> _previews = [];

    public SourceRangeIndex PreviewIndex(InventoryBranch branch)
    {
        var key = (branch.Syntax.SyntaxTree, branch.Descriptor.Member.Assembly);
        if (!_previews.TryGetValue(key, out var index))
        {
            index = new SourceRangeIndex(MergedRanges(branch));
            _previews.Add(key, index);
        }
        return index;
    }
    private readonly Dictionary<SyntaxTree, Dictionary<int, int>> _branchNodes = [];

    public IReadOnlyList<CoverageModule> Modules { get; } = modules;

    public bool IsCoverlet { get; } = modules.Any(module => module.IsCoverlet);

    /// <summary>Whether the module is a build of the assembly. Assembly names keep their case on every platform.</summary>
    public static bool IsAssembly(CoverageModule module, string? assembly)
        => string.Equals(Path.GetFileNameWithoutExtension(module.Name), assembly, StringComparison.Ordinal);

    /// <summary>Collectors write some Windows paths with doubled separators.</summary>
    public static string Unescape(string path) => path.Replace(@"\\", @"\", StringComparison.Ordinal);

    public static string NormalizePath(string path) => Path.GetFullPath(Unescape(path));

    public bool SamePath(string left, string right) => PathComparer.Equals(Normalize(left), Normalize(right));

    /// <summary>
    /// The modules that measured the branch's file, or none when they come from different builds: hits of two
    /// builds cannot be added up.
    /// </summary>
    public CoverageModule[] ModulesFor(InventoryBranch branch)
    {
        var found = Modules.Where(module => IsAssembly(module, branch.Descriptor.Member.Assembly)
            && RangesIn(module, branch.Syntax.SyntaxTree.FilePath).Length > 0).ToArray();
        return found.Select(module => module.Id).Distinct(StringComparer.Ordinal).Count() == 1 ? found : [];
    }

    /// <summary>The ranges measured in the branch's file, or none unless every document matches the source.</summary>
    public CoverageRange[] VerifiedRanges(InventoryBranch branch)
    {
        var ranges = ModulesFor(branch).SelectMany(module => RangesIn(module, branch.Syntax.SyntaxTree.FilePath)).ToArray();
        return ranges.Select(range => range.Source).Distinct().All(source => Verify(branch, source)) ? ranges : [];
    }

    /// <summary>As <see cref="VerifiedRanges"/>, with the observations of one source range joined into one.</summary>
    public CoverageRange[] MergedRanges(InventoryBranch branch)
    {
        var key = (branch.Syntax.SyntaxTree, branch.Descriptor.Member.Assembly);
        if (!_merged.TryGetValue(key, out var merged))
        {
            var countsAvailable = ModulesFor(branch).All(module => module.HasFrequencyCounts);
            merged = VerifiedRanges(branch).GroupBy(range => (range.Source, range.Start, range.End)).Select(group => group.First() with
            {
                ExecutionCount = countsAvailable && group.Count() == 1 ? group.First().ExecutionCount : null,
                Hit = group.Any(range => range.Hit == CoverageHit.Yes) ? CoverageHit.Yes
                    : group.Any(range => range.Hit == CoverageHit.Partial) ? CoverageHit.Partial : CoverageHit.No,
            }).ToArray();
            _merged.Add(key, merged);
        }
        return merged;
    }

    /// <summary>Coverlet's branch counters on one source line (1-based, as Coverlet writes it).</summary>
    public IEnumerable<CoveragePath> PathsAt(CoverageModule module, string path, int line) => Index(module).Paths[(Normalize(path), line)];

    /// <summary>The compiled methods with a sequence point in the file.</summary>
    public IEnumerable<CoverageMethod> MethodsIn(CoverageModule module, string path) => Index(module).Methods[Normalize(path)];

    /// <summary>How many nodes that compile to a branch start on the line (0-based).</summary>
    public int BranchNodesOnLine(SyntaxTree tree, int line)
    {
        if (!_branchNodes.TryGetValue(tree, out var counts))
        {
            counts = tree.GetRoot().DescendantNodes().Where(CoverletBranchEvidence.IsBranchNode)
                .CountBy(node => node.GetLocation().GetLineSpan().StartLinePosition.Line).ToDictionary();
            _branchNodes.Add(tree, counts);
        }
        return counts.GetValueOrDefault(line);
    }

    /// <summary>
    /// Whether the document the collector measured is the source being analysed. A file that is not on disk
    /// (a source generator's output) is verified by the text the compilation holds.
    /// </summary>
    public bool Verify(InventoryBranch branch, CoverageSource source)
    {
        var key = (branch.Syntax.SyntaxTree, source);
        if (!_verified.TryGetValue(key, out var verified))
        {
            verified = Matches(branch.Syntax.SyntaxTree, source);
            _verified.Add(key, verified);
        }
        return verified;
    }

    [SuppressMessage("Security", "CA5350:Do Not Use Weak Cryptographic Algorithms", Justification = "SHA1 is a compiler document checksum, not a security primitive.")]
    public static bool VerifyBytes(CoverageSource source, byte[] bytes)
    {
        var hash = source.ChecksumType.ToUpperInvariant() switch
        {
            "SHA256" => SHA256.HashData(bytes),
            "SHA1" => SHA1.HashData(bytes),
            _ => [],
        };
        return hash.Length > 0 && string.Equals(Convert.ToHexString(hash), source.Checksum, StringComparison.OrdinalIgnoreCase);
    }

    private static bool Matches(SyntaxTree tree, CoverageSource source)
    {
        var text = tree.GetText();
        if (!File.Exists(tree.FilePath)) { return VerifyBytes(source, (text.Encoding ?? Encoding.UTF8).GetBytes(text.ToString())); }
        return string.Equals(File.ReadAllText(tree.FilePath), text.ToString(), StringComparison.Ordinal)
            && VerifyBytes(source, File.ReadAllBytes(tree.FilePath));
    }

    private CoverageRange[] RangesIn(CoverageModule module, string path)
        => Index(module).Ranges.TryGetValue(Normalize(path), out var found) ? found : [];

    private string Normalize(string path)
    {
        if (!_normalized.TryGetValue(path, out var normalized))
        {
            normalized = NormalizePath(path);
            _normalized.Add(path, normalized);
        }
        return normalized;
    }

    private ModuleIndex Index(CoverageModule module)
    {
        if (!_indexes.TryGetValue(module, out var index))
        {
            index = new ModuleIndex(
                module.Ranges.GroupBy(range => Normalize(range.Source.Path), PathComparer).ToDictionary(group => group.Key, group => group.ToArray(), PathComparer),
                module.Paths.ToLookup(path => (Normalize(path.SourcePath), path.Line), PathLineComparer.Instance),
                module.Methods.SelectMany(method => method.Points.Select(point => Normalize(point.Source.Path)).Distinct(PathComparer), (method, path) => (method, path))
                    .ToLookup(item => item.path, item => item.method, PathComparer));
            _indexes.Add(module, index);
        }
        return index;
    }

    private sealed record ModuleIndex(
        Dictionary<string, CoverageRange[]> Ranges, ILookup<(string Path, int Line), CoveragePath> Paths, ILookup<string, CoverageMethod> Methods);
}

/// <summary>Compares a source line by its normalized path and number.</summary>
internal sealed class PathLineComparer : IEqualityComparer<(string Path, int Line)>
{
    public static readonly PathLineComparer Instance = new();

    public bool Equals((string Path, int Line) x, (string Path, int Line) y) => x.Line == y.Line && CoverageEvidence.PathComparer.Equals(x.Path, y.Path);

    public int GetHashCode((string Path, int Line) obj) => HashCode.Combine(CoverageEvidence.PathComparer.GetHashCode(obj.Path), obj.Line);
}
