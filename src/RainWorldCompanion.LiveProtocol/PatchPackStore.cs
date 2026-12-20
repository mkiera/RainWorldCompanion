using System.Globalization;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Text;

namespace RainWorldCompanion.LiveProtocol;

public sealed class VerifiedPatchPack
{
    internal VerifiedPatchPack(string modId, int revision, int minimumLoaderApi, byte[] assemblyBytes)
    {
        ModId = modId;
        Revision = revision;
        MinimumLoaderApi = minimumLoaderApi;
        AssemblyBytes = assemblyBytes;
    }

    public string ModId { get; }
    public int Revision { get; }
    public int MinimumLoaderApi { get; }
    public byte[] AssemblyBytes { get; }
    public bool Withdrawn => AssemblyBytes.Length == 0;
}

public sealed class PatchPackStore
{
    public const int MaximumAssemblyBytes = 4 * 1024 * 1024;
    public const int MaximumPackageBytes = 12 * 1024 * 1024;
    private readonly string _directory;
    private readonly string _modId;
    private readonly RSAParameters _publicKey;
    private readonly int _loaderApi;

    public PatchPackStore(string directory, RSAParameters publicKey, int loaderApi, string modId = "")
    {
        if (string.IsNullOrWhiteSpace(directory)) throw new ArgumentException("A patch directory is required.", nameof(directory));
        if (loaderApi < 1) throw new ArgumentOutOfRangeException(nameof(loaderApi));
        _directory = Path.GetFullPath(directory);
        _modId = modId == "" ? "" : PatchCatalogEntry.Normalize(modId);
        _publicKey = publicKey;
        _loaderApi = loaderApi;
    }

    [DataContract]
    private sealed class Package
    {
        [DataMember(IsRequired = true)] public string ModId = "";
        [DataMember(IsRequired = true)] public int Revision;
        [DataMember(IsRequired = true)] public int MinimumLoaderApi;
        [DataMember(IsRequired = true)] public string Assembly = "";
        [DataMember(IsRequired = true)] public string Sha256 = "";
        [DataMember(IsRequired = true)] public string Signature = "";

        // Sign a fixed representation so JSON formatting cannot affect verification between .NET and Mono.
        public byte[] Manifest() => Encoding.UTF8.GetBytes(FormattableString.Invariant(
            $"RainWorldCompanion.PatchPack/2\n{ModId}\n{Revision}\n{MinimumLoaderApi}\n{Sha256}\n"));
    }

    public static byte[] CreatePackage(byte[] assemblyBytes, int revision, int minimumLoaderApi, RSA signingKey, string modId = "")
    {
        if (assemblyBytes.Length is 0 or > MaximumAssemblyBytes) throw new ArgumentOutOfRangeException(nameof(assemblyBytes));
        return Sign(assemblyBytes, revision, minimumLoaderApi, signingKey, modId);
    }

    public static byte[] CreateWithdrawal(int revision, RSA signingKey, string modId = "") =>
        Sign(Array.Empty<byte>(), revision, 1, signingKey, modId);

    private static byte[] Sign(byte[] assemblyBytes, int revision, int minimumLoaderApi, RSA signingKey, string modId)
    {
        if (revision < 1) throw new ArgumentOutOfRangeException(nameof(revision));
        if (minimumLoaderApi < 1) throw new ArgumentOutOfRangeException(nameof(minimumLoaderApi));
        if (signingKey.KeySize < 2048) throw new ArgumentException("Patch signing requires at least 2048 bits.", nameof(signingKey));
        var envelope = new Package
        {
            ModId = modId == "" ? "" : PatchCatalogEntry.Normalize(modId),
            Revision = revision, MinimumLoaderApi = minimumLoaderApi,
            Assembly = Convert.ToBase64String(assemblyBytes),
            Sha256 = Hash(assemblyBytes)
        };
        envelope.Signature = Convert.ToBase64String(signingKey.SignData(envelope.Manifest(), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        return Encode(envelope);
    }

    public static VerifiedPatchPack Verify(byte[] package, RSAParameters publicKey, int loaderApi)
    {
        if (package.Length is 0 or > MaximumPackageBytes) throw new InvalidDataException("Invalid patch pack size.");
        var envelope = Decode<Package>(package);
        if (envelope.Revision < 1 || envelope.MinimumLoaderApi < 1 || envelope.MinimumLoaderApi > loaderApi)
            throw new InvalidDataException("The patch pack revision or loader requirement is unsupported.");
        if (envelope.Assembly == null || envelope.Sha256 == null ||
            envelope.ModId != "" && envelope.ModId != PatchCatalogEntry.Normalize(envelope.ModId))
            throw new InvalidDataException("Missing or invalid patch pack data.");
        byte[] assembly;
        try { assembly = Convert.FromBase64String(envelope.Assembly); }
        catch (FormatException error) { throw new InvalidDataException("Invalid patch assembly encoding.", error); }
        if (assembly.Length > MaximumAssemblyBytes || envelope.Sha256 != Hash(assembly))
            throw new InvalidDataException("The patch assembly does not match its manifest.");
        VerifySignature(envelope.Manifest(), envelope.Signature, publicKey);
        return new VerifiedPatchPack(envelope.ModId, envelope.Revision, envelope.MinimumLoaderApi, assembly);
    }

    internal static void VerifySignature(byte[] manifest, string signature, RSAParameters key)
    {
        if (signature == null || key.Modulus == null || key.Exponent == null)
            throw new InvalidDataException("Missing patch signature or verification key.");
        try
        {
            using var rsa = RSA.Create();
            rsa.ImportParameters(new RSAParameters { Modulus = key.Modulus, Exponent = key.Exponent });
            if (rsa.KeySize < 2048 || !rsa.VerifyData(manifest, Convert.FromBase64String(signature),
                HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                throw new InvalidDataException("The patch signature is invalid.");
        }
        catch (Exception error) when (error is CryptographicException or FormatException or ArgumentException)
        {
            throw new InvalidDataException("Patch signature verification failed.", error);
        }
    }

    private static string Hash(byte[] bytes)
    {
        using var sha = SHA256.Create();
        return Convert.ToBase64String(sha.ComputeHash(bytes));
    }

    [DataContract]
    private sealed class State
    {
        [DataMember(IsRequired = true)] public int Highest;
        [DataMember(IsRequired = true)] public int Pending;
        [DataMember(IsRequired = true)] public int Trial;
        [DataMember(IsRequired = true)] public int Active;
        [DataMember(IsRequired = true)] public int Previous;
        [DataMember(IsRequired = true)] public bool Pinned;
    }

    public int PendingRevision
    {
        get
        {
            var state = ReadState();
            return Math.Max(state.Pending, state.Trial);
        }
    }
    public int HighestRevision => ReadState().Highest;
    public int PreviousRevision => ReadState().Previous;
    public int TrialRevision => ReadState().Trial;
    public int ActiveRevision => ReadState().Active;
    public bool Pinned => ReadState().Pinned;

    public bool Stage(byte[] package)
    {
        if (package.Length > MaximumPackageBytes) throw new InvalidDataException("Invalid patch pack size.");
        package = (byte[])package.Clone();
        var revision = VerifyTarget(package, _loaderApi).Revision;
        using var lease = Acquire();
        var state = ReadState();
        if (state.Pinned || revision <= state.Highest) return false;
        var obsolete = state.Pending;
        WriteAtomically(PathFor(revision), package);
        state.Pending = state.Highest = revision;
        Save(state, obsolete);
        return true;
    }

    public VerifiedPatchPack? Load()
    {
        if (!File.Exists(StatePath)) return null;
        using var lease = Acquire();
        var state = ReadState();
        // A new game reached startup before the previous launch could confirm its trial.
        if (state.Trial != 0) Reject(state, state.Trial);
        foreach (var revision in new[] { state.Pending, state.Active, state.Previous })
        {
            if (revision == 0) continue;
            VerifiedPatchPack pack;
            try { pack = ReadPack(revision); }
            catch (Exception error) when (error is InvalidDataException or FileNotFoundException)
            {
                Reject(state, revision);
                if (state.Active == 0 && state.Pending == 0) throw;
                continue;
            }
            // An older game hook may share storage with a newer Companion installation.
            if (pack.MinimumLoaderApi > _loaderApi) continue;
            if (state.Pending == revision)
            {
                state.Trial = revision;
                state.Pending = 0;
                Save(state);
            }
            return pack;
        }
        return null;
    }

    public void Confirm(int revision)
    {
        using var lease = Acquire();
        var state = ReadState();
        // A newer pack can arrive while the game is starting.
        if (revision <= 0 || state.Trial != revision) return;
        ReadPack(revision);
        var obsolete = state.Previous;
        state.Previous = state.Active;
        state.Active = revision;
        state.Trial = 0;
        Save(state, obsolete);
    }

    public void Reject(int revision)
    {
        using var lease = Acquire();
        Reject(ReadState(), revision);
    }

    private void Reject(State state, int revision)
    {
        if (revision <= 0) return;
        if (state.Pending == revision) state.Pending = 0;
        else if (state.Trial == revision) state.Trial = 0;
        else if (state.Previous == revision) state.Previous = 0;
        else if (state.Active == revision)
        {
            state.Active = state.Previous;
            state.Previous = 0;
        }
        else return;
        Save(state, revision);
    }

    public bool Rollback()
    {
        using var lease = Acquire();
        var state = ReadState();
        if (state.Active == 0 && state.Trial == 0 && state.Pending == 0) return false;
        int cancelled = state.Pending;
        int trial = state.Trial;
        int retired = state.Active;
        state.Trial = state.Pending = 0;
        state.Pinned = true;
        if (trial == 0 && cancelled == 0)
        {
            state.Active = state.Previous;
            state.Previous = 0;
        }
        if (state.Active != 0 && ReadPack(state.Active).MinimumLoaderApi > _loaderApi) return false;
        Save(state, cancelled, retired, trial);
        return true;
    }

    public void Unpin()
    {
        using var lease = Acquire();
        var state = ReadState();
        state.Pinned = false;
        Save(state);
    }

    private VerifiedPatchPack VerifyTarget(byte[] data, int loaderApi)
    {
        var pack = Verify(data, _publicKey, loaderApi);
        if (pack.ModId != _modId) throw new InvalidDataException("The patch pack targets a different mod.");
        return pack;
    }

    private VerifiedPatchPack ReadPack(int revision)
    {
        var pack = VerifyTarget(ReadBounded(PathFor(revision), MaximumPackageBytes), int.MaxValue);
        if (pack.Revision != revision) throw new InvalidDataException("The installed patch pack revision changed.");
        return pack;
    }

    private string StatePath => Path.Combine(_directory, "packs.json");
    private string PathFor(int revision) => Path.Combine(_directory, revision.ToString(CultureInfo.InvariantCulture) + ".pack");

    private State ReadState()
    {
        State state;
        try { state = Decode<State>(ReadBounded(StatePath, 4096)); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return new State(); }
        if (state.Highest < 0 || state.Active < 0 || state.Active > state.Highest || state.Previous < 0 ||
            (state.Previous != 0 && state.Previous >= state.Active) ||
            (state.Trial != 0 && (state.Trial <= state.Active || state.Trial > state.Highest || state.Pinned ||
                (state.Pending != 0 && state.Pending <= state.Trial))) ||
            (state.Pending != 0 && (state.Pending != state.Highest || state.Pending <= state.Active || state.Pinned)))
            throw new InvalidDataException("Invalid patch pack selection.");
        return state;
    }

    private void Save(State state, params int[] obsolete)
    {
        WriteAtomically(StatePath, Encode(state));
        foreach (var revision in obsolete)
        {
            if (revision == 0 || revision == state.Active || revision == state.Pending || revision == state.Trial || revision == state.Previous) continue;
            try { File.Delete(PathFor(revision)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private FileStream Acquire()
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "packs.lock");
        for (int attempt = 0; ; attempt++)
        {
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (attempt < 40) { Thread.Sleep(25); }
        }
    }

    internal static byte[] Encode<T>(T value) => Encoding.UTF8.GetBytes(LiveJson.Serialize(value));

    internal static T Decode<T>(byte[] bytes)
    {
        try { return LiveJson.Deserialize<T>(Encoding.UTF8.GetString(bytes)); }
        catch (Exception error) when (error is SerializationException or System.Xml.XmlException or FormatException or OverflowException)
        {
            throw new InvalidDataException("Malformed patch data.", error);
        }
    }

    private static byte[] ReadBounded(string path, int limit)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        var length = file.Length;
        if (length == 0 || length > limit) throw new InvalidDataException("Invalid patch file size.");
        using var reader = new BinaryReader(file);
        var bytes = reader.ReadBytes((int)length);
        if (bytes.Length != length) throw new InvalidDataException("Incomplete patch file.");
        return bytes;
    }

    private static void WriteAtomically(string path, byte[] bytes)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }
        finally { File.Delete(temp); }
    }
}
