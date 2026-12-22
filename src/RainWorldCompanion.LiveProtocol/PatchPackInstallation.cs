using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Text;

namespace RainWorldCompanion.LiveProtocol;

public static class PatchPackInstallation
{
    public const int LoaderApi = 5;
    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RainWorldCompanion", "mod-patches");

    [DataContract]
    private sealed class PublicKey
    {
        [DataMember(Name = "modulus", IsRequired = true)] public string Modulus = "";
        [DataMember(Name = "exponent", IsRequired = true)] public string Exponent = "";
    }

    [DataContract]
    private sealed class BundledHook
    {
        [DataMember(Name = "version", IsRequired = true)] public string Version = "";
    }

    // Companion bundles the Game Hook it was built with. Loader API 5 arrived in 1.4.0.
    private static readonly Version FirstManagingHook = new(1, 4, 0);

    public static string BundledHookPath(string appFolder) => Path.Combine(appFolder, "CompanionMod", "release.json");

    // Null means no Companion has recorded its folder here.
    public static bool? CompanionManagesPatches(string directory, out bool installed)
    {
        installed = false;
        try
        {
            var release = BundledHookPath(File.ReadAllText(Path.Combine(directory, "companion.txt")).Trim());
            if (!File.Exists(release)) return false;
            installed = true;
            return Version.TryParse(LiveJson.Deserialize<BundledHook>(File.ReadAllText(release)).Version, out var version)
                && version >= FirstManagingHook;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    public static void RemoveDownloads(string directory)
    {
        var mods = Path.Combine(directory, "mods");
        if (Directory.Exists(mods)) Directory.Delete(mods, true);
        File.Delete(Path.Combine(directory, "catalog.txt"));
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

    public static PatchPackStore? Open(string modId) => Key() is { } key
        ? new PatchPackStore(FolderFor(modId), key, LoaderApi, modId) : null;

    public static string FolderFor(string modId) => Path.Combine(Folder, "mods",
        PatchCatalogEntry.Hash(Encoding.UTF8.GetBytes(PatchCatalogEntry.Normalize(modId))));

    public static string[] DisabledIds() => ReadIds(Folder, false);

    public static string[] BetaOptIns() => ReadIds(Folder, true);

    public static bool TurnedOff(PatchDefinition patch, ICollection<string> disabled, ICollection<string> optIns) =>
        disabled.Contains(patch.Id) || (patch.Beta && !optIns.Contains(patch.Id));

    public static string[] ReadIds(string directory, bool beta)
    {
        var path = Path.Combine(directory, beta ? "beta.txt" : "disabled.txt");
        try
        {
            var disabled = File.ReadLines(path).Take(ModPatchReport.MaximumPatches + 2).ToArray();
            if (disabled.Length > ModPatchReport.MaximumPatches + (beta ? 0 : 1)
                || disabled.Any(id => (beta || id != "*") && !PatchDefinition.ValidId(id)))
                throw new InvalidDataException("Invalid patch preferences.");
            return disabled;
        }
        catch (FileNotFoundException) { return Array.Empty<string>(); }
        catch (DirectoryNotFoundException) { return Array.Empty<string>(); }
    }
}
