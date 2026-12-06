using System.Reflection.Metadata;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;

namespace Raun.Coverage.Runtime;

internal static class DynamicAnalysisMap
{
    // BlobReader bounds-checks all reads. No pointer outlives the pinned resource.
    internal static unsafe List<StatementMethod> Read(Stream stream, Guid module, string assembly, Dictionary<string, string> sources)
    {
        if (stream.Length > 64 * 1024 * 1024) { throw new BadImageFormatException("DAMD resource exceeds the 64 MiB capture limit."); }
        var data = new byte[checked((int)stream.Length)];
        stream.ReadExactly(data);
        fixed (byte* start = data)
        {
            var reader = new BlobReader(start, data.Length);
            if (reader.ReadUInt32() != 0x444D4144 || reader.ReadUInt16() != 0x0200)
            {
                throw new BadImageFormatException("Unsupported DynamicAnalysisData format (expected DAMD 0.2).");
            }
            int documents = reader.ReadInt32(), methods = reader.ReadInt32(), guids = reader.ReadInt32(), blobs = reader.ReadInt32();
            int Width(int size) => size <= ushort.MaxValue ? 2 : 4;
            int Index(int size) => Width(size) == 2 ? reader.ReadUInt16() : reader.ReadInt32();
            if (documents < 0 || methods < 0 || guids < 0 || blobs < 0 ||
                (long)documents * (2 * Width(blobs) + Width(guids)) + (long)methods * Width(blobs) + guids + blobs != reader.RemainingBytes)
            {
                throw new BadImageFormatException("Invalid DAMD table sizes.");
            }
            var heap = new BlobReader(start + data.Length - blobs, blobs);
            var paths = new string[documents];
            for (int i = 0; i < documents; i++)
            {
                var name = Blob(heap, Index(blobs));
                var separator = (char)name.ReadByte();
                var parts = new List<string>();
                while (name.RemainingBytes > 0)
                {
                    var part = Blob(heap, name.ReadCompressedInteger());
                    parts.Add(part.ReadUTF8(part.Length));
                }
                var path = string.Join(separator == '\0' ? "" : separator.ToString(), parts);
                paths[i] = path;
                var algorithm = Index(guids);
                var hash = Blob(heap, Index(blobs));
                if (algorithm > 0 && algorithm <= guids / 16 && !sources.ContainsKey(path))
                {
                    var guid = new Guid(data.AsSpan(data.Length - blobs - guids + (algorithm - 1) * 16, 16));
                    AddVerifiedSource(path, guid, hash.ReadBytes(hash.Length), sources);
                }
            }
            var result = new List<StatementMethod>();
            for (int method = 1; method <= methods; method++)
            {
                var spans = Blob(heap, Index(blobs));
                if (spans.Length != 0) { result.Add(new(module, method, assembly, ReadSpans(spans, paths))); }
            }
            return result;
        }
    }

    private static unsafe BlobReader Blob(BlobReader heap, int index)
    {
        heap.Offset = index;
        int length = heap.ReadCompressedInteger();
        if (length > heap.RemainingBytes) { throw new BadImageFormatException("Truncated DAMD blob."); }
        return new BlobReader(heap.CurrentPointer, length);
    }

    private static List<StatementSpan> ReadSpans(BlobReader reader, string[] paths)
    {
        int document = reader.ReadCompressedInteger(), line = 0, column = 0;
        var result = new List<StatementSpan>();
        while (reader.RemainingBytes > 0)
        {
            int lines = reader.ReadCompressedInteger();
            int columns = lines == 0 ? reader.ReadCompressedInteger() : reader.ReadCompressedSignedInteger();
            if (lines == 0 && columns == 0) { document = reader.ReadCompressedInteger(); continue; }
            line = checked(line + (result.Count == 0 ? reader.ReadCompressedInteger() : reader.ReadCompressedSignedInteger()));
            column = checked(column + (result.Count == 0 ? reader.ReadCompressedInteger() : reader.ReadCompressedSignedInteger()));
            int endColumn = checked(column + columns);
            if (document <= 0 || document > paths.Length || line < 0 || column < 0 || endColumn < 0)
            {
                throw new BadImageFormatException("Invalid DAMD source position.");
            }
            result.Add(new(paths[document - 1], line, column, checked(line + lines), endColumn));
        }
        return result;
    }

    [SuppressMessage("Security", "CA5350:Do Not Use Weak Cryptographic Algorithms", Justification = "Matches existing compiler SHA-1 document checksums for source display, not authentication.")]
    private static void AddVerifiedSource(string path, Guid algorithm, byte[] hash, Dictionary<string, string> sources)
    {
        bool sha256 = algorithm == new Guid("8829d00f-11b8-4213-878b-770e8597ac16");
        bool sha1 = algorithm == new Guid("ff1816ec-aa5e-4d10-87f7-6f4963833460");
        if (!(sha256 || sha1) || !File.Exists(path)) { return; }
        try
        {
            using var source = File.OpenRead(path);
            if (source.Length > 4 * 1024 * 1024) { return; }
            var bytes = new byte[checked((int)source.Length)];
            source.ReadExactly(bytes);
            var computed = sha256 ? SHA256.HashData(bytes) : SHA1.HashData(bytes);
            if (!computed.AsSpan().SequenceEqual(hash)) { return; }
            using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, true);
            sources.Add(path, reader.ReadToEnd());
        }
        catch (IOException) { /* Source may disappear after compilation; positions still apply. */ }
        catch (UnauthorizedAccessException) { /* Source unavailable in the test host. */ }
    }
}
