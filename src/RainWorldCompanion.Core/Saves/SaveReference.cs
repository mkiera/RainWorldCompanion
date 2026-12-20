using System.Text;
using System.Globalization;
using System.Xml.Linq;
using RainWorldCompanion.Core.Backups;
using RainWorldCompanion.Core.Editing;
using RainWorldCompanion.Core.System;
using static RainWorldCompanion.Core.Saves.SaveReferencePair;

namespace RainWorldCompanion.Core.Saves;

public static class SaveReference
{
    internal static XElement? Find(XElement root, XElement keys, XElement values)
    {
        var names = keys.Elements().Select(k => k.Value).ToArray();
        int active = Array.IndexOf(names, "save");
        if (active < 0 || values.Elements().ElementAt(active).Attribute(Serialization + "Ref") is not { } reference)
        {
            return null;
        }

        string? source = Resolve(root, names, values.Elements().ToArray(), active);
        if (source is null || !SaveChecksum.TryUnwrap(source, out string payload, out bool valid) || !valid || payload.Length == 0)
        {
            throw new SaveContainerException("The save points to missing or invalid data. Restore an earlier backup.");
        }

        return reference.Parent;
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
