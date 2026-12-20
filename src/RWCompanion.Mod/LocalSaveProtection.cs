using System.Runtime.CompilerServices;
using System.Xml;
using System.Xml.Linq;
using static RainWorldCompanion.Core.Saves.SaveReferencePair;

namespace RWCompanion.Mod;

internal sealed class LocalSaveProtection(Func<string, string> checksum)
{
    private readonly ConditionalWeakTable<object, object> _failedReads = new();

    internal static bool IsLocal(string? name) => name is "sav" or "sav2" or "sav3";

    internal byte[] BeginRead(object file, byte[] bytes)
    {
        // A failed read can still lead to a write of an empty slot.
        _failedReads.GetOrCreateValue(file);
        return Expand(bytes);
    }

    internal void ReadSucceeded(object file) => _failedReads.Remove(file);

    internal byte[] PrepareWrite(object file, byte[] bytes)
    {
        if (_failedReads.TryGetValue(file, out _))
            throw new IOException("Cannot overwrite a local save after a failed read.");
        return Expand(bytes);
    }

    private byte[] Expand(byte[] bytes)
    {
        int end = bytes.Length;
        while (end > 0 && bytes[end - 1] == 0) end--;
        if (!HasReference(bytes, end)) return bytes;

        using var input = new MemoryStream(bytes, 0, end, false);
        using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        var root = XDocument.Load(reader, LoadOptions.PreserveWhitespace).Root!;
        var keys = root.Element("Keys")?.Elements().Select(element => element.Value).ToArray();
        var values = root.Element("Values")?.Elements().ToArray();
        if (keys == null || values == null || keys.Length != values.Length)
            throw new InvalidDataException("Invalid keys or values in a referenced local save.");

        for (int i = 0; i < keys.Length; i++)
        {
            if (keys[i] is not ("save" or "save__Backup") || values[i].Attribute(Serialization + "Ref") is not { } reference)
                continue;

            string? text = Resolve(root, keys, values, i);
            if (text == null || text.Length < 32 || checksum(text.Substring(32)) != text.Substring(0, 32))
                throw new InvalidDataException("The local save points to missing or invalid data. Restore an earlier backup.");

            // Rain World reads InnerText and otherwise treats a shared string as an empty campaign list.
            reference.Remove();
            values[i].Attribute(Instance + "nil")?.Remove();
            values[i].Value = text;
            using var output = new MemoryStream();
            using (var writer = XmlWriter.Create(output, new XmlWriterSettings { OmitXmlDeclaration = true, NewLineHandling = NewLineHandling.Entitize }))
                root.WriteTo(writer);
            return output.ToArray();
        }
        return bytes;
    }

    // Skip the second XML parse for ordinary saves, which can contain several megabytes of maps.
    private static bool HasReference(byte[] data, int end)
    {
        for (int i = 0; i + 3 < end; i++)
            if (data[i] == ':' && data[i + 1] == 'R' && data[i + 2] == 'e' && data[i + 3] == 'f')
                return true;
        return false;
    }
}
