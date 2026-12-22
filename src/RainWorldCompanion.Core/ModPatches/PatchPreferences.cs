using RainWorldCompanion.Core.System;
using RainWorldCompanion.LiveProtocol;

namespace RainWorldCompanion.Core.ModPatches;

public static class PatchPreferences
{
    public static string[] Read() => PatchPackInstallation.DisabledIds();

    public static void SetDisabled(string id, bool disabled, bool beta = false) =>
        Save(PatchPackInstallation.Folder, id, disabled, beta);

    internal static void Save(string directory, string id, bool disabled, bool beta)
    {
        if (beta)
            SetDisabled(directory, PatchPackInstallation.ReadIds(directory, true), id, !disabled, true);
        SetDisabled(directory, PatchPackInstallation.ReadIds(directory, false), id, disabled);
    }

    internal static void SetDisabled(string directory, string[] current, string id, bool disabled, bool optIn = false)
    {
        if ((optIn || id != "*") && !PatchDefinition.ValidId(id)) throw new ArgumentException("Invalid patch ID.", nameof(id));
        var ids = new HashSet<string>(current, StringComparer.OrdinalIgnoreCase);
        if (!(disabled ? ids.Add(id) : ids.Remove(id))) return;
        if (ids.Count - (ids.Contains("*") ? 1 : 0) > ModPatchReport.MaximumPatches)
            throw new InvalidDataException("Too many individual patch settings.");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, optIn ? "beta.txt" : "disabled.txt");
        if (File.Exists(path)) File.Copy(path, path + ".bak", overwrite: true);
        DurableFile.ReplaceText(path, string.Join(Environment.NewLine, ids.Order(StringComparer.Ordinal)));
    }
}
