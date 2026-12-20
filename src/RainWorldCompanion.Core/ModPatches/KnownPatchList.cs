using System.Security.Cryptography;
using RainWorldCompanion.LiveProtocol;

namespace RainWorldCompanion.Core.ModPatches;

public sealed record PatchPackMetadata(int Revision, PatchDefinition[] Definitions, bool Withdrawn);

public static class KnownPatchList
{
    public static IReadOnlyDictionary<string, PatchPackMetadata?> ReadPacks() =>
        ReadPacks(PatchPackInstallation.Folder, PatchPackInstallation.Key(), PatchPackInstallation.Open);

    internal static IReadOnlyDictionary<string, PatchPackMetadata?> ReadPacks(string directory, RSAParameters? key,
        Func<string, PatchPackStore?> open)
    {
        var packs = new Dictionary<string, PatchPackMetadata?>(StringComparer.OrdinalIgnoreCase);
        PatchCatalog catalog;
        try
        {
            if (key == null || PatchPackUpdater.SavedCatalog(directory) is not { } data) return packs;
            catalog = PatchCatalog.Verify(data, key.Value);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return packs;
        }

        foreach (var entry in catalog.Entries)
        {
            // A paused mod can have no local pack and still need its resume control.
            packs[entry.ModId] = null;
            try
            {
                if (open(entry.ModId)?.Peek() is { } pack)
                    packs[entry.ModId] = new PatchPackMetadata(pack.Revision, pack.Definitions, pack.Withdrawn);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { }
        }
        return packs;
    }
}
