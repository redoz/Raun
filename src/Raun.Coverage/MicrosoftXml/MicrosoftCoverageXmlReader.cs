using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.Text;

namespace Raun.Coverage.MicrosoftXml;

internal static class MicrosoftCoverageXmlReader
{
    private const string UseXml = " Raun reads Microsoft coverage XML: add --coverage-output-format xml.";

    public static CoverageObservations Read(Stream stream)
    {
        if (!StartsAsXml(stream)) { throw new InvalidDataException("The coverage file is not XML; it is probably the binary .coverage format." + UseXml); }
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        var document = XDocument.Load(reader);
        if (document.Root?.Name != "results")
        {
            throw new InvalidDataException("The coverage file is XML of another format, such as Cobertura." + UseXml);
        }
        if (document.Root.Element("modules") is not { } modules) { throw new InvalidDataException(NothingMeasured(AppContext.BaseDirectory)); }
        var result = new List<CoverageModule>();
        var diagnostics = new List<string>();
        foreach (var module in modules.Elements("module"))
        {
            // A document without a checksum cannot be matched to a source file. That costs its own ranges, not the report.
            var sources = (module.Element("source_files")?.Elements("source_file") ?? [])
                .ToDictionary(source => Required(source, "id"), source =>
                    (string?)source.Attribute("checksum") is { Length: > 0 } checksum && (string?)source.Attribute("checksum_type") is { Length: > 0 } type
                        ? new CoverageSource(Required(source, "path"), type, checksum) : null, StringComparer.Ordinal);
            var unverifiable = sources.Values.Count(source => source is null);
            if (unverifiable > 0) { diagnostics.Add($"{Required(module, "name")}: {unverifiable} source documents have no checksum; what was measured in them is left out"); }
            var ranges = new List<CoverageRange>();
            foreach (var range in module.Element("functions")?.Descendants("range") ?? [])
            {
                if (!sources.TryGetValue(Required(range, "source_id"), out var source))
                {
                    throw new InvalidDataException("Coverage range refers to an unknown source document.");
                }
                if (source is null) { continue; }
                var start = new LinePosition(Number(range, "start_line") - 1, Number(range, "start_column") - 1);
                var end = new LinePosition(Number(range, "end_line") - 1, Number(range, "end_column") - 1);
                var hit = Required(range, "covered") switch
                {
                    "yes" => CoverageHit.Yes, "no" => CoverageHit.No, "partial" => CoverageHit.Partial,
                    _ => throw new InvalidDataException("Unknown coverage range state."),
                };
                ranges.Add(new CoverageRange(source, start, end, hit));
            }
            // Retain the module name so analysis can explain which output couldn't
            // be verified without discarding unrelated modules from the report.
            result.Add(new CoverageModule((string?)module.Attribute("id") ?? "", Required(module, "name"), ranges));
        }
        return new CoverageObservations(result) { Diagnostics = diagnostics };
    }

    // The collector's native profiler cannot be loaded from a path of 260 characters or more, and the collector then
    // writes an empty file without a word. Its longest file is about 70 characters below the output directory.
    internal static string NothingMeasured(string outputDirectory) => "The collector measured nothing."
        + (OperatingSystem.IsWindows() && outputDirectory.Length >= 185
            ? $" The path of the test output is probably too long for it ({outputDirectory.Length} characters): {outputDirectory}. Move the code to a shorter path."
            : " Check that the coverage settings include the assemblies you want to measure.");

    // The collector writes a binary file unless it is told otherwise, and an XML parser's complaint about one
    // says nothing about what to do.
    private static bool StartsAsXml(Stream stream)
    {
        var start = stream.Position;
        using var reader = new StreamReader(stream, leaveOpen: true);
        int next;
        do { next = reader.Read(); } while (next >= 0 && char.IsWhiteSpace((char)next));
        stream.Position = start;
        return next == '<';
    }

    private static int Number(XElement element, string name)
        => int.TryParse(Required(element, name), NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0
            ? number : throw new InvalidDataException("Invalid coverage source position.");

    private static string Required(XElement element, string name)
    {
        var attribute = element.Attribute(name);
        if (attribute is null)
        {
            throw new InvalidDataException("Missing coverage attribute: " + name);
        }
        return attribute.Value;
    }
}
