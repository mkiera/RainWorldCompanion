using System.Reflection;
using System.Xml;
using System.Xml.Linq;
using RainWorldCompanion.LiveProtocol;

namespace RainWorldCompanion.PatchPack;

internal static class PatchManifest
{
    internal const string ResourceName = "patches.xml";

    internal static PatchDefinition[] Read(Assembly assembly)
    {
        var modId = assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "ModId").Value;
        using var stream = assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidDataException($"Missing embedded {ResourceName}.");
        return Read(stream, modId ?? throw new InvalidDataException("Missing ModId."));
    }

    internal static PatchDefinition[] Read(Stream stream, string modId)
    {
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        var root = XElement.Load(reader);
        if (root.Name != "patches" || root.Elements().Any(e => e.Name != "patch" && e.Name != "module"))
            throw new InvalidDataException($"Expected patches with module and patch elements in {ResourceName}.");

        var modules = root.Elements("module").Select(m => Required(m, "id")).ToArray();
        var numbers = new HashSet<int>();
        var definitions = new List<PatchDefinition>();
        foreach (var patch in root.Elements("patch"))
        {
            foreach (var attribute in patch.Attributes())
                if (attribute.Name.ToString() is not ("id" or "number" or "revision" or "name" or "scope" or "modules"))
                    throw new InvalidDataException($"Unknown patch attribute {attribute.Name}.");
            var definition = new PatchDefinition
            {
                ModId = modId,
                AssemblyName = Required(root, "assembly"),
                ModuleIds = (string?)patch.Attribute("modules") is { } ids ? ids.Split(' ') : modules,
                Id = Required(patch, "id"),
                Number = (int?)patch.Attribute("number") ?? 0,
                Revision = (int?)patch.Attribute("revision") ?? 0,
                Scope = (string?)patch.Attribute("scope") ?? "local",
                Name = Required(patch, "name"),
                Description = patch.Value.Trim()
            };
            if (!definition.IsValid() || patch.HasElements || definition.Number < 1 || !numbers.Add(definition.Number))
                throw new InvalidDataException($"Invalid patch or duplicate number for {definition.Id}.");
            if (definition.ModuleIds.Except(modules, StringComparer.OrdinalIgnoreCase).Any())
                throw new InvalidDataException($"Unknown module for {definition.Id}.");
            definitions.Add(definition);
        }
        return definitions.ToArray();
    }

    private static string Required(XElement element, string attribute) =>
        (string?)element.Attribute(attribute) ?? throw new InvalidDataException($"Missing {attribute} on {element.Name}.");
}
