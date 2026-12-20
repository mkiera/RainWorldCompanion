using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Text;

namespace RainWorldCompanion.LiveProtocol;

public static class PatchPackInstallation
{
    public const int LoaderApi = 2;
    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RainWorldCompanion", "mod-patches");

    [DataContract]
    private sealed class PublicKey
    {
        [DataMember(Name = "modulus", IsRequired = true)] public string Modulus = "";
        [DataMember(Name = "exponent", IsRequired = true)] public string Exponent = "";
    }

    public static RSAParameters? Key()
    {
        using var resource = typeof(PatchPackInstallation).Assembly.GetManifestResourceStream("PatchPack.public.json");
        if (resource == null) return null;
        using var reader = new StreamReader(resource);
        var key = LiveJson.Deserialize<PublicKey>(reader.ReadToEnd());
        return new RSAParameters
        {
            Modulus = Convert.FromBase64String(key.Modulus),
            Exponent = Convert.FromBase64String(key.Exponent)
        };
    }

    public static PatchPackStore? Open() => Key() is { } key ? new PatchPackStore(Folder, key, LoaderApi) : null;

    public static PatchPackStore? Open(string modId) => Key() is { } key
        ? new PatchPackStore(FolderFor(modId), key, LoaderApi, modId) : null;

    public static string FolderFor(string modId) => Path.Combine(Folder, "mods",
        PatchCatalogEntry.Hash(Encoding.UTF8.GetBytes(PatchCatalogEntry.Normalize(modId))));

    public static string[] DisabledIds()
    {
        var path = Path.Combine(Folder, "disabled.txt");
        try
        {
            var disabled = File.ReadLines(path).Take(ModPatchReport.MaximumPatches + 2).ToArray();
            if (disabled.Length > ModPatchReport.MaximumPatches + 1
                || disabled.Any(id => id != "*" && !PatchDefinition.ValidId(id)))
                throw new InvalidDataException("Invalid disabled patch list.");
            return disabled;
        }
        catch (FileNotFoundException) { return Array.Empty<string>(); }
        catch (DirectoryNotFoundException) { return Array.Empty<string>(); }
    }
}
