using RainWorldCompanion.LiveProtocol;

namespace RWCompanion.Mod;

internal sealed class PatchPackSource(string modId)
{
    private PatchPackStore? _store;
    internal int Revision { get; private set; }

    internal byte[]? Load()
    {
        var store = PatchPackInstallation.Open(modId);
        if (store?.Load() is { } pack)
        {
            _store = store;
            Revision = pack.Revision;
            return pack.AssemblyBytes;
        }
        if (modId != "henpemaz_rainmeadow") return null;
        // Only Meadow has a baseline bundled with the hook. Never probe the mods folder for loose patch DLLs.
        using var stream = typeof(PatchPackSource).Assembly.GetManifestResourceStream("Patches.bundled.dll")
            ?? throw new InvalidDataException("The bundled patch assembly is missing.");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        Revision = 2;
        return buffer.ToArray();
    }

    internal bool IsTrial => _store?.TrialRevision == Revision;
    internal void Confirm() => _store?.Confirm(Revision);
    internal void Reject() => _store?.Reject(Revision);
}
