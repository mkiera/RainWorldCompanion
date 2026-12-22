using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Text;

namespace RainWorldCompanion.LiveProtocol;

[DataContract]
public sealed class PatchCatalogEntry
{
    [DataMember(IsRequired = true)] public string ModId { get; set; } = "";
    [DataMember(IsRequired = true)] public int Revision { get; set; }
    [DataMember(IsRequired = true)] public int MinimumLoaderApi { get; set; }
    [DataMember(IsRequired = true)] public string Sha256 { get; set; } = "";
    public string FileName => Sha256 + ".rwpack";

    public static string Hash(byte[] package)
    {
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(package)).Replace("-", "").ToLowerInvariant();
    }

    public static bool ValidModId(string? value) => value is { Length: > 0 and <= ProtocolInfo.MaximumModIdLength }
        && value != "." && value != ".." && value == value.Trim()
        && !value.Any(c => char.IsControl(c) || char.IsSurrogate(c) || "<>:\"/\\|?*".IndexOf(c) >= 0);

    internal static string Normalize(string value) => ValidModId(value) ? value.ToLowerInvariant()
        : throw new InvalidDataException("Invalid mod ID in patch data.");
}

[DataContract]
public sealed class PatchCatalog
{
    public const int MaximumBytes = 256 * 1024;
    [DataMember(IsRequired = true)] public int Revision { get; set; }
    [DataMember(IsRequired = true)] public PatchCatalogEntry[] Entries { get; set; } = Array.Empty<PatchCatalogEntry>();
    [DataMember(IsRequired = true)] private string Signature = "";

    public static byte[] Sign(PatchCatalog catalog, RSA signer)
    {
        if (signer.KeySize < 2048) throw new ArgumentException("Patch signing requires at least 2048 bits.", nameof(signer));
        var signed = new PatchCatalog { Revision = catalog.Revision, Entries = catalog.Entries };
        signed.Signature = Convert.ToBase64String(signer.SignData(signed.Manifest(), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        var bytes = PatchPackStore.Encode(signed);
        if (bytes.Length > MaximumBytes) throw new InvalidDataException("Patch catalog is too large.");
        return bytes;
    }

    public static PatchCatalog Verify(byte[] data, RSAParameters key)
    {
        if (data.Length is 0 or > MaximumBytes) throw new InvalidDataException("Invalid patch catalog size.");
        var catalog = PatchPackStore.Decode<PatchCatalog>(data);
        PatchPackStore.VerifySignature(catalog.Manifest(), catalog.Signature, key);
        foreach (var entry in catalog.Entries) entry.ModId = entry.ModId.ToLowerInvariant();
        return catalog;
    }

    private byte[] Manifest()
    {
        if (Revision < 1 || Entries is not { Length: <= 512 })
            throw new InvalidDataException("Invalid patch catalog revision or entry count.");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var text = new StringBuilder(FormattableString.Invariant($"RainWorldCompanion.PatchCatalog/1\n{Revision}\n"));
        foreach (var entry in Entries)
        {
            if (entry == null || entry.Revision < 1 || entry.MinimumLoaderApi < 1 ||
                !seen.Add(PatchCatalogEntry.Normalize(entry.ModId)) || entry.Sha256 is not { Length: 64 } ||
                !entry.Sha256.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'))
                throw new InvalidDataException("Invalid or duplicate patch catalog entry.");
            text.Append(FormattableString.Invariant(
                $"{entry.ModId}\n{entry.Revision}\n{entry.MinimumLoaderApi}\n{entry.Sha256}\n"));
        }
        return Encoding.UTF8.GetBytes(text.ToString());
    }
}
