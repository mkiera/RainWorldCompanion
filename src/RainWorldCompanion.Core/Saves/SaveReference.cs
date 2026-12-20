using System.Text;
using System.Globalization;
using System.Xml.Linq;
using RainWorldCompanion.Core.Backups;
using RainWorldCompanion.Core.Editing;
using RainWorldCompanion.Core.System;

namespace RainWorldCompanion.Core.Saves;

public static class SaveReference
{
    private static readonly XNamespace Serialization = "http://schemas.microsoft.com/2003/10/Serialization/";
    private static readonly XNamespace Instance = "http://www.w3.org/2001/XMLSchema-instance";

    internal static XElement? Find(XElement root, XElement keys, XElement values)
    {
        var names = keys.Elements().Select(k => k.Value).ToList();
        int active = names.IndexOf("save");
        if (active < 0 || values.Elements().ElementAt(active).Attribute(Serialization + "Ref") is not { } reference)
        {
            return null;
        }

        // A blank slot can be intentional. Only an explicit reference proves the backup is current.
        var save = reference.Parent!;
        int index = names.IndexOf("save__Backup");
        var backup = index < 0 ? null : values.Elements().ElementAt(index);
        if (backup is null || reference.Value.Length == 0 || save.Nodes().Any()
            || save.Attribute(Serialization + "Id") is not null
            || names.Distinct(StringComparer.Ordinal).Count() != names.Count
            || backup.HasElements || backup.Attribute(Serialization + "Ref") is not null
            || backup.Attribute(Instance + "nil") is not null
            || (string?)backup.Attribute(Serialization + "Id") != reference.Value
            || root.DescendantsAndSelf().Count(e => (string?)e.Attribute(Serialization + "Id") == reference.Value) != 1
            || !SaveChecksum.TryUnwrap(backup.Value, out string payload, out bool valid) || !valid || payload.Length == 0)
        {
            throw new SaveContainerException("The save points to missing or invalid data. Restore an earlier backup.");
        }

        return save;
    }

    public static SaveWritePlan PlanRepair(string path, string expectedSha256)
    {
        if (CanonicalPath.IsLink(path))
        {
            throw new SaveContainerException("Cannot repair a link. Select the original file.");
        }

        var bytes = File.ReadAllBytes(path);
        var original = SaveContainer.Parse(path, bytes, out var save);
        if (save is null || original.RecoverySha256 != expectedSha256)
        {
            throw new SaveContainerException("The save changed. Refresh before repairing it.");
        }

        var document = save.Document!;
        var ids = document.Descendants().Attributes(Serialization + "Id").Select(a => a.Value).ToHashSet();
        int id = 1;
        while (ids.Contains(id.ToString(CultureInfo.InvariantCulture)))
        {
            id++;
        }

        string value = original.Entries["save__Backup"];
        save.Attribute(Serialization + "Ref")!.Remove();
        save.Attribute(Instance + "nil")?.Remove();
        save.SetAttributeValue(Serialization + "Id", id);
        save.Value = value;

        var xml = document.ToString(SaveOptions.DisableFormatting);
        var preamble = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble : default;
        int size = preamble.Length + Encoding.UTF8.GetByteCount(xml);
        if (Math.Max(size, bytes.Length) > ContainerText.MaximumLength)
        {
            throw new SaveContainerException("The repaired save exceeds the size limit.");
        }

        var output = new byte[Math.Max(size, bytes.Length)];
        preamble.CopyTo(output);
        Encoding.UTF8.GetBytes(xml, output.AsSpan(preamble.Length));
        var repaired = SaveContainer.Parse(path, output, out var remaining);
        if (remaining is not null || repaired.StructureProblem is not null
            || original.Entries.Count != repaired.Entries.Count
            || original.Entries.Any(pair => !repaired.Entries.TryGetValue(pair.Key, out var text)
                || text != (pair.Key == "save" ? value : pair.Value)))
        {
            throw new SaveContainerException("The repaired copy failed its read-back check.");
        }

        return new SaveWritePlan(path, expectedSha256, output, Hashing.ComputeSha256(output),
            bytes.Length, output.Length, ["Restored the referenced save data."], []);
    }
}
