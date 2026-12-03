using System.Threading;
using System.Threading.Tasks;

namespace Payload_Dumper_C_.Core;

/// <summary>
/// Test-only compiler placeholder for the one member that
/// <c>ZipPayloadLazyReader</c> references in <c>RandomAccessReaders.cs</c>. The real
/// implementation lives in <c>src/PayloadDumper/Core/PayloadProcessing.cs</c> and pulls
/// the protobuf manifest pipeline; it is not exercised by this slice, so the linked
/// reader file only needs the member to resolve at compile time. This type holds no
/// production behavior and must never be called from a test.
/// </summary>
internal static class PayloadProcessing
{
    internal static Task<(string TempPath, long PayloadSize)> ExtractPayloadFromLocalZipAsync(
        string zipPath,
        Action<string>? log,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        throw new NotSupportedException(
            "Test shim: the ZIP extraction path is not covered by the R3P2P slice.");
    }
}
