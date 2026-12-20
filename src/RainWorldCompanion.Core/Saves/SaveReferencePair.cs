using System.Xml.Linq;

namespace RainWorldCompanion.Core.Saves;

internal static class SaveReferencePair
{
    internal static readonly XNamespace Serialization = "http://schemas.microsoft.com/2003/10/Serialization/";
    internal static readonly XNamespace Instance = "http://www.w3.org/2001/XMLSchema-instance";

    // A blank slot can be intentional. Only an explicit reference proves the two keys shared a value.
    internal static string? Resolve(XElement root, string[] keys, XElement[] values, int index)
    {
        var value = values[index];
        string? id = (string?)value.Attribute(Serialization + "Ref");
        int other = Array.IndexOf(keys, keys[index] == "save" ? "save__Backup" : "save");
        if (string.IsNullOrEmpty(id) || other < 0 || value.Nodes().Any()
            || value.Attribute(Serialization + "Id") != null
            || keys.Distinct(StringComparer.Ordinal).Count() != keys.Length)
            return null;

        var source = values[other];
        if (source.HasElements || source.Attribute(Serialization + "Ref") != null
            || source.Attribute(Instance + "nil") != null
            || (string?)source.Attribute(Serialization + "Id") != id
            || root.DescendantsAndSelf().Count(e => (string?)e.Attribute(Serialization + "Id") == id) != 1)
            return null;

        return source.Value;
    }
}
