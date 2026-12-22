using System.Buffers.Binary;
using System.Security.Cryptography;
using RainWorldCompanion.LiveProtocol;

namespace RainWorldCompanion.Core.Telemetry;

public sealed class PatchCounts
{
    private readonly Dictionary<int, int> _sent = new();

    public IEnumerable<byte[]> Observe(ModPatchReport report, Guid seed)
    {
        if (seed == Guid.Empty || report.PackRevision <= 0) yield break;
        foreach (var patch in report.Patches)
        {
            if (patch.State != "active" || patch.Definition is not { Number: > 0, Revision: > 0 } definition)
                continue;
            int number = definition.Number;
            if (_sent.GetValueOrDefault(number) == definition.Revision) continue;
            if (_sent.Count >= ModPatchReport.MaximumPatches && !_sent.ContainsKey(number)) continue;
            _sent[number] = definition.Revision;
            yield return Encode(number, definition.Revision, seed);
        }
    }

    private static byte[] Encode(int number, int revision, Guid seed)
    {
        var bytes = new byte[24];
        BinaryPrimitives.WriteInt32BigEndian(bytes, number);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(4), revision);
        // Only revisions of the same patch share a token. The local seed never leaves the app.
        var token = HMACSHA256.HashData(seed.ToByteArray(), bytes.AsSpan(0, 4));
        token.AsSpan(0, 16).CopyTo(bytes.AsSpan(8));
        return bytes;
    }
}
