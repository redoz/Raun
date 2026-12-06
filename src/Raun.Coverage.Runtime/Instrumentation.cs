using System.Diagnostics.CodeAnalysis;
using Raun.Coverage.Runtime;

namespace Microsoft.CodeAnalysis.Runtime;

// Roslyn checks the ref slot on entry and uses the returned array for this invocation.
// Publishing it into the slot would silently mix every subsequent caller's statements.
[ExcludeFromCodeCoverage]
public static class Instrumentation
{
    public static bool[] CreatePayload(Guid mvid, int methodToken, int fileIndex, ref bool[] payload, int payloadLength)
        => StatementCapture.Select(mvid, methodToken, payloadLength);

    public static bool[] CreatePayload(Guid mvid, int methodToken, int[] fileIndices, ref bool[] payload, int payloadLength)
        => StatementCapture.Select(mvid, methodToken, payloadLength);
}
