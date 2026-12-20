using System.IO;
using System.Linq;

using RainWorldCompanion.Core.ModPatches;
using RainWorldCompanion.LiveProtocol;

namespace RainWorldCompanion.ViewModels;

internal sealed record PatchFiles(PatchDefinition[] Definitions, int Active, int Pending, int Previous,
    bool Pinned, bool Withdrawn, string Problem);

internal sealed class PatchCache
{
    public Dictionary<string, PatchFiles> Files { get; } = new(StringComparer.OrdinalIgnoreCase);

    public static PatchCache Read()
    {
        var cache = new PatchCache();
        foreach (var (modId, pack) in KnownPatchList.ReadPacks())
        {
            try
            {
                if (PatchPackInstallation.Open(modId) is not { } store) continue;
                int active = store.ActiveRevision;
                int pending = store.PendingRevision;
                int expected = pending > 0 ? pending : active;
                bool mismatch = expected > 0 && pack?.Revision != expected;
                cache.Files[modId] = new PatchFiles(pack?.Definitions ?? [], active,
                    pending, store.PreviousRevision, store.Pinned, pack?.Withdrawn == true,
                    mismatch ? $"Companion could not verify patch revision {expected}." : "");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                cache.Files[modId] = new PatchFiles([], 0, 0, 0, false, false,
                    "Could not read this mod’s patch files. " + error.Message);
            }
        }
        return cache;
    }

    public ModPatchReport? Match(ModPatchReport? report) => report is null ? null : new ModPatchReport
    {
        Problem = report.Problem,
        PackRevision = report.PackRevision,
        Patches = report.Patches.Where(status =>
            Files.TryGetValue(status.Definition.ModId, out var files) &&
            files.Definitions.Any(definition => definition.Matches(status.Definition))).ToArray(),
    };
}
