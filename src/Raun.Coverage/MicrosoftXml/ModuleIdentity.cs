using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace Raun.Coverage.MicrosoftXml;

internal static class ModuleIdentity
{
    public static bool Matches(string outputPath, CoverageModule module)
        => Read(outputPath).Id is { } id && string.Equals(id, module.Id, StringComparison.OrdinalIgnoreCase);

    public static (string? Id, string? Problem) Read(string outputPath)
    {
        var path = outputPath;
        try
        {
            using var stream = File.OpenRead(outputPath);
            using var pe = new PEReader(stream);
            foreach (var entry in pe.ReadDebugDirectory().OrderByDescending(entry => entry.Type == DebugDirectoryEntryType.EmbeddedPortablePdb))
            {
                if (entry.Type == DebugDirectoryEntryType.EmbeddedPortablePdb)
                {
                    using var pdb = pe.ReadEmbeddedPortablePdbDebugDirectoryData(entry);
                    return Identity(pdb, path);
                }
                if (entry.Type == DebugDirectoryEntryType.CodeView)
                {
                    var codeView = pe.ReadCodeViewDebugDirectoryData(entry);
                    path = Path.ChangeExtension(outputPath, ".pdb");
                    using var pdbStream = File.OpenRead(path);
                    using var pdb = MetadataReaderProvider.FromPortablePdbStream(pdbStream);
                    var header = pdb.GetMetadataReader().DebugMetadataHeader;
                    if (header is null) { return (null, $"{path}: missing debug metadata header"); }
                    var contentId = new BlobContentId(header.Id);
                    return contentId.Guid == codeView.Guid && contentId.Stamp == entry.Stamp
                        ? Identity(pdb, path) : (null, $"{path}: symbols do not match {outputPath}");
                }
            }
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return (null, $"{path}: file not found");
        }
        catch (BadImageFormatException error) { return (null, $"{path}: invalid metadata: {error.Message}"); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return (null, $"{path}: cannot read file: {error.Message}");
        }
        return (null, $"{path}: no portable PDB information");
    }

    private static (string? Id, string? Problem) Identity(MetadataReaderProvider pdb, string path)
        => pdb.GetMetadataReader().DebugMetadataHeader is { } header
            ? (Convert.ToHexString(header.Id.AsSpan()), null) : (null, $"{path}: missing debug metadata header");
}
