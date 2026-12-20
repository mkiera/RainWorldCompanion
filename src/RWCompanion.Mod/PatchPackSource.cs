using RainWorldCompanion.LiveProtocol;

namespace RWCompanion.Mod;

internal static class PatchPackSource
{
    private static readonly Lazy<PatchPackStore?> Store = new(PatchPackInstallation.Open);
    internal static string[] DisabledIds() => PatchPackInstallation.DisabledIds();

    internal static (int Revision, byte[] AssemblyBytes) Load()
    {
        if (Store.Value?.Load() is { } pack) return (pack.Revision, pack.AssemblyBytes);
        // The bundled baseline is part of the installed hook. Never probe the mods folder for loose patch DLLs.
        using var stream = typeof(PatchPackSource).Assembly.GetManifestResourceStream("Patches.bundled.dll")
            ?? throw new InvalidDataException("The bundled patch assembly is missing.");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return (1, buffer.ToArray());
    }

    internal static bool IsPending(int revision) => Store.Value?.TrialRevision == revision;
    internal static void Confirm(int revision) => Store.Value?.Confirm(revision);
    internal static void Reject(int revision) => Store.Value?.Reject(revision);
}
