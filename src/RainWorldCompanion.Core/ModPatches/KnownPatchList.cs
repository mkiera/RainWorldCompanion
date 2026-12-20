using System.Text.Json;
using RainWorldCompanion.Core.System;
using RainWorldCompanion.LiveProtocol;
using RWCompanion.Patches.RainMeadow;

namespace RainWorldCompanion.Core.ModPatches;

public static class KnownPatchList
{
    private static string Cache => Path.Combine(PatchPackInstallation.Folder, "definitions.json");

    public static PatchDefinition[] Read()
    {
        try
        {
            if (new FileInfo(Cache) is { Exists: true, Length: <= 1048576 }
                && JsonSerializer.Deserialize<PatchDefinition[]>(File.ReadAllBytes(Cache)) is { Length: <= ModPatchReport.MaximumPatches } saved
                && saved.All(p => p?.IsValid() == true))
                return saved;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        return [LanTimeoutDefinition.Create()];
    }

    public static PatchDefinition[] Update(PatchDefinition[] known, LiveSnapshot snapshot)
    {
        if (snapshot.ModPatches is not { Problem.Length: 0 } report) return known;
        var refreshed = new HashSet<string>(snapshot.ActiveMods.Select(m => m.Id), StringComparer.OrdinalIgnoreCase);
        var definitions = report.Patches.Select(p => p.Definition).ToArray();
        refreshed.UnionWith(definitions.Select(d => d.ModId));
        var next = definitions.Concat(known.Where(d => !refreshed.Contains(d.ModId)))
            .DistinctBy(d => d.Id).Take(ModPatchReport.MaximumPatches).ToArray();
        var json = JsonSerializer.Serialize(next);
        if (json == JsonSerializer.Serialize(known)) return known;
        try
        {
            Directory.CreateDirectory(PatchPackInstallation.Folder);
            DurableFile.ReplaceText(Cache, json);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return next;
    }
}
