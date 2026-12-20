using System.Globalization;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;
using RainWorldCompanion.LiveProtocol;
using RainWorldCompanion.PatchPack;

const string catalogName = "catalog.rwcatalog";

try
{
    switch (args)
    {
        case ["public-key", var keyFile, var output]:
        {
            using var key = ReadKey(keyFile);
            var source = key.ExportParameters(false);
            WriteNew(output, JsonSerializer.SerializeToUtf8Bytes(new { modulus = source.Modulus, exponent = source.Exponent }));
            break;
        }
        case ["prepare", var keyFile, var revision, var folder, .. var changes]:
        {
            using var key = ReadKey(keyFile);
            Prepare(key, PositiveNumber(revision), folder, changes);
            break;
        }
        case ["sign", var keyFile, var modId, var revision, var output, var assembly, .. var options] when options.Length <= 1:
        {
            using var key = ReadKey(keyFile);
            var api = options.Length == 1 ? PositiveNumber(options[0]) : PatchPackInstallation.LoaderApi;
            var package = Sign(key, modId, PositiveNumber(revision), assembly, api);
            Inspect(package, key.ExportParameters(false));
            WriteNew(output, package);
            break;
        }
        case ["withdraw", var keyFile, var modId, var revision, var output]:
        {
            using var key = ReadKey(keyFile);
            var package = PatchPackStore.CreateWithdrawal(PositiveNumber(revision), key, ModId(modId));
            Inspect(package, key.ExportParameters(false));
            WriteNew(output, package);
            break;
        }
        case ["verify", var keyFile, var packageFile]:
        {
            using var key = JsonDocument.Parse(ReadLimited(keyFile, 16384));
            var publicKey = new RSAParameters
            {
                Modulus = key.RootElement.GetProperty("modulus").GetBytesFromBase64(),
                Exponent = key.RootElement.GetProperty("exponent").GetBytesFromBase64()
            };
            if (Path.GetExtension(packageFile).Equals(".rwcatalog", StringComparison.OrdinalIgnoreCase))
                InspectCatalog(packageFile, publicKey);
            else
                Inspect(ReadLimited(packageFile, PatchPackStore.MaximumPackageBytes), publicKey);
            break;
        }
        default:
            Console.Error.WriteLine($"""
                Run from the repository root with dotnet run --project build/PatchPack --
                  public-key <key.pem> <public.json>
                  prepare <private.pem> <catalogRevision> <newFolder> (--initial | --previous <folder>) <changes...>
                    --pack <modId> <revision> <assembly.dll> [--api N]
                    --withdraw <modId> <revision>
                  sign <private.pem> <modId> <revision> <output.rwpack> <assembly.dll> [minimumLoaderApi]
                  withdraw <private.pem> <modId> <revision> <output.rwpack>
                  verify <public.json> <catalog.rwcatalog | pack.rwpack>
                Signing uses loader API {PatchPackInstallation.LoaderApi} by default.
                Existing files are never overwritten.
                """);
            return args is ["--help"] ? 0 : 2;
    }
    return 0;
}
catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
                              or CryptographicException or ArgumentException or InvalidOperationException
                              or BadImageFormatException or KeyNotFoundException or FormatException or JsonException
                              or System.Xml.XmlException or OverflowException)
{
    Console.Error.WriteLine($"Patch pack error: {error.Message}");
    return 1;
}

static int PositiveNumber(string text) =>
    int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0
        ? number : throw new ArgumentException("Revision and minimum loader API must be positive integers.");

static string ModId(string value) => PatchCatalogEntry.ValidModId(value)
    ? value.ToLowerInvariant() : throw new ArgumentException("Expected a valid target mod ID.");

static RSA ReadKey(string path)
{
    var key = RSA.Create();
    try
    {
        key.ImportFromPem(File.ReadAllText(path));
        if (key.KeySize < 2048) throw new CryptographicException("Use an RSA key of at least 2048 bits.");
        return key;
    }
    catch
    {
        key.Dispose();
        throw;
    }
}

static byte[] ReadLimited(string path, int limit)
{
    using var stream = File.OpenRead(path);
    if (stream.Length > limit) throw new InvalidDataException($"File exceeds {limit} bytes.");
    var bytes = new byte[stream.Length];
    stream.ReadExactly(bytes);
    return bytes;
}

static void WriteNew(string path, byte[] bytes)
{
    var pending = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
    try
    {
        using (var output = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            output.Write(bytes);
            output.Flush(true);
        }
        File.Move(pending, path);
    }
    finally { File.Delete(pending); }
    Console.WriteLine($"Created {path} ({bytes.Length} bytes)");
}

static byte[] Sign(RSA key, string modId, int revision, string path, int api)
{
    var assembly = ReadLimited(path, PatchPackStore.MaximumAssemblyBytes);
    var target = ModId(modId);
    var definitions = ReadAssembly(assembly, target);
    return PatchPackStore.CreatePackage(assembly, revision, api, key, target, definitions);
}

static void Prepare(RSA key, int revision, string folder, string[] changes)
{
    var publicKey = key.ExportParameters(false);
    string? previous = null;
    var entries = new Dictionary<string, PatchCatalogEntry>(StringComparer.OrdinalIgnoreCase);
    int i;
    if (changes is ["--previous", var source, ..])
    {
        previous = source;
        var catalog = PatchCatalog.Verify(ReadLimited(Path.Combine(source, catalogName), PatchCatalog.MaximumBytes), publicKey);
        if (revision <= catalog.Revision) throw new InvalidDataException("Increase the catalog revision.");
        foreach (var entry in catalog.Entries) entries.Add(entry.ModId, entry);
        i = 2;
    }
    else if (changes is ["--initial", ..]) i = 1;
    else throw new ArgumentException("Pass --initial for the first publication or --previous <folder> for an update.");

    var target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
    if (Directory.Exists(target) || File.Exists(target)) throw new IOException("Use a new output folder.");
    var staging = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
    var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    try
    {
        Directory.CreateDirectory(staging);
        while (i < changes.Length)
        {
            if (changes.Length - i < 3) throw new ArgumentException("Expected a change, mod ID and revision.");
            var action = changes[i++];
            var modId = ModId(changes[i++]);
            int number = PositiveNumber(changes[i++]);
            if (!changed.Add(modId)) throw new ArgumentException($"Duplicate change for {modId}.");
            if (entries.TryGetValue(modId, out var old) && number <= old.Revision)
                throw new ArgumentException($"Increase the revision for {modId} beyond {old.Revision}.");

            byte[] package;
            if (action == "--withdraw") package = PatchPackStore.CreateWithdrawal(number, key, modId);
            else if (action == "--pack" && i < changes.Length)
            {
                var assembly = changes[i++];
                int api = PatchPackInstallation.LoaderApi;
                if (i + 1 < changes.Length && changes[i] == "--api")
                {
                    api = PositiveNumber(changes[i + 1]);
                    i += 2;
                }
                package = Sign(key, modId, number, assembly, api);
            }
            else throw new ArgumentException("Expected --pack <modId> <revision> <assembly.dll> or --withdraw <modId> <revision>.");

            var pack = PatchPackStore.Verify(package, publicKey, int.MaxValue);
            var entry = new PatchCatalogEntry
            {
                ModId = pack.ModId, Revision = pack.Revision, MinimumLoaderApi = pack.MinimumLoaderApi,
                Sha256 = PatchCatalogEntry.Hash(package)
            };
            entries[entry.ModId] = entry;
            File.WriteAllBytes(Path.Combine(staging, entry.FileName), package);
        }

        if (changed.Count == 0) throw new ArgumentException("Specify at least one --pack or --withdraw.");
        if (previous != null)
        {
            foreach (var entry in entries.Values.Where(e => !changed.Contains(e.ModId)))
                File.WriteAllBytes(Path.Combine(staging, entry.FileName),
                    ReadLimited(Path.Combine(previous, entry.FileName), PatchPackStore.MaximumPackageBytes));
        }
        var next = new PatchCatalog { Revision = revision, Entries = entries.Values.OrderBy(e => e.ModId, StringComparer.Ordinal).ToArray() };
        var path = Path.Combine(staging, catalogName);
        File.WriteAllBytes(path, PatchCatalog.Sign(next, key));
        InspectCatalog(path, publicKey);
        Directory.Move(staging, target);
        Console.WriteLine($"Prepared {target}. Changed {changed.Count}, reused {entries.Count - changed.Count}.");
    }
    finally
    {
        if (Directory.Exists(staging)) Directory.Delete(staging, true);
    }
}

static void InspectCatalog(string path, RSAParameters key)
{
    var catalog = PatchCatalog.Verify(ReadLimited(path, PatchCatalog.MaximumBytes), key);
    var patchIds = new HashSet<string>(StringComparer.Ordinal);
    var patchNumbers = new HashSet<int>();
    foreach (var entry in catalog.Entries)
    {
        var file = Path.Combine(Path.GetDirectoryName(path)!, entry.FileName);
        var package = ReadLimited(file, PatchPackStore.MaximumPackageBytes);
        var pack = Inspect(package, key);
        foreach (var definition in pack.Definitions)
        {
            if (!patchIds.Add(definition.Id))
                throw new InvalidDataException($"Multiple packs use the patch ID {definition.Id}.");
            if (!patchNumbers.Add(definition.Number))
                throw new InvalidDataException($"Multiple packs use patch number {definition.Number}.");
        }
        if (entry.Sha256 != PatchCatalogEntry.Hash(package) || pack.ModId != entry.ModId
            || pack.Revision != entry.Revision || pack.MinimumLoaderApi != entry.MinimumLoaderApi)
            throw new InvalidDataException($"The catalog entry for {entry.ModId} does not match its pack.");
    }
    Console.WriteLine($"Verified catalog {catalog.Revision} with {catalog.Entries.Length} entries.");
}

static VerifiedPatchPack Inspect(byte[] package, RSAParameters key)
{
    var pack = PatchPackStore.Verify(package, key, int.MaxValue);
    if (!PatchCatalogEntry.ValidModId(pack.ModId)) throw new InvalidDataException("The pack has no target mod ID.");
    if (pack.Withdrawn)
    {
        Console.WriteLine($"Verified withdrawal of {pack.ModId} at revision {pack.Revision}");
        return pack;
    }
    var definitions = ReadAssembly(pack.AssemblyBytes, pack.ModId);
    if (definitions.Length != pack.Definitions.Length || definitions.Where((d, i) => !d.Matches(pack.Definitions[i])).Any())
        throw new InvalidDataException($"Signed patch definitions do not match the assembly for {pack.ModId}.");
    Console.WriteLine($"Verified {pack.ModId} revision {pack.Revision}, minimum loader API {pack.MinimumLoaderApi}");
    foreach (var definition in definitions)
        Console.WriteLine($"  {definition.Id} revision {definition.Revision}: {definition.Name}");
    Console.WriteLine($"SHA-256 {PatchCatalogEntry.Hash(package)}");
    return pack;
}

static PatchDefinition[] ReadAssembly(byte[] assembly, string target)
{
    // The publisher reads the embedded manifest without executing patch code.
    using var image = new PEReader(new MemoryStream(assembly, writable: false));
    var metadata = image.GetMetadataReader();
    var modId = ReadModId(metadata);
    if (!string.Equals(modId, target, StringComparison.OrdinalIgnoreCase))
        throw new InvalidDataException($"Assembly target {modId} does not match pack target {target}.");
    int count = 0;
    foreach (var handle in metadata.TypeDefinitions)
    {
        var type = metadata.GetTypeDefinition(handle);
        if ((type.Attributes & TypeAttributes.Abstract) != 0 || !ImplementsPatch(metadata, handle)) continue;
        var name = metadata.GetString(type.Name);
        if (type.GetGenericParameters().Count > 0 || !type.GetMethods().Select(metadata.GetMethodDefinition)
            .Any(m => m.Attributes.HasFlag(MethodAttributes.Public) && metadata.GetString(m.Name) == ".ctor"
                && m.GetParameters().Count == 0))
            throw new InvalidDataException($"{name} needs a public parameterless constructor and no type parameters.");
        count++;
    }
    if (count is 0 or > ModPatchReport.MaximumPatches)
        throw new InvalidDataException($"Expected 1 to {ModPatchReport.MaximumPatches} concrete patch types.");

    var resources = metadata.ManifestResources.Select(metadata.GetManifestResource)
        .Where(r => metadata.GetString(r.Name) == PatchManifest.ResourceName).ToArray();
    if (resources.Length != 1 || !resources[0].Implementation.IsNil)
        throw new InvalidDataException($"Embed exactly one {PatchManifest.ResourceName} resource.");
    var directory = image.PEHeaders.CorHeader!.ResourcesDirectory;
    var offset = checked((int)resources[0].Offset);
    var data = image.GetSectionData(directory.RelativeVirtualAddress).GetReader(offset, directory.Size - offset);
    var length = data.ReadInt32();
    if (length <= 0 || length > data.RemainingBytes)
        throw new InvalidDataException("Invalid embedded patch manifest length.");
    using var stream = new MemoryStream(data.ReadBytes(length), writable: false);
    var definitions = PatchManifest.Read(stream, modId);
    if (definitions.Length != count)
        throw new InvalidDataException($"Found {definitions.Length} definitions for {count} concrete patch types.");
    return definitions;
}

static bool ImplementsPatch(MetadataReader metadata, TypeDefinitionHandle handle)
{
    var visited = new HashSet<TypeDefinitionHandle>();
    while (!handle.IsNil)
    {
        if (!visited.Add(handle)) throw new InvalidDataException("Circular patch inheritance.");
        var type = metadata.GetTypeDefinition(handle);
        foreach (var implementation in type.GetInterfaceImplementations())
        {
            var contract = metadata.GetInterfaceImplementation(implementation).Interface;
            if (contract.Kind != HandleKind.TypeReference) continue;
            var reference = metadata.GetTypeReference((TypeReferenceHandle)contract);
            if (metadata.GetString(reference.Name) != nameof(IModPatch)
                || metadata.GetString(reference.Namespace) != typeof(IModPatch).Namespace
                || reference.ResolutionScope.Kind != HandleKind.AssemblyReference) continue;
            var library = metadata.GetAssemblyReference((AssemblyReferenceHandle)reference.ResolutionScope);
            if (metadata.GetString(library.Name) == typeof(IModPatch).Assembly.GetName().Name) return true;
        }
        if (type.BaseType.Kind != HandleKind.TypeDefinition) break;
        handle = (TypeDefinitionHandle)type.BaseType;
    }
    return false;
}

static string ReadModId(MetadataReader metadata)
{
    string? id = null;
    foreach (var handle in metadata.GetAssemblyDefinition().GetCustomAttributes())
    {
        var attribute = metadata.GetCustomAttribute(handle);
        if (attribute.Constructor.Kind != HandleKind.MemberReference) continue;
        var ctor = metadata.GetMemberReference((MemberReferenceHandle)attribute.Constructor);
        if (ctor.Parent.Kind != HandleKind.TypeReference) continue;
        var type = metadata.GetTypeReference((TypeReferenceHandle)ctor.Parent);
        if (metadata.GetString(type.Namespace) != "System.Reflection"
            || metadata.GetString(type.Name) != nameof(AssemblyMetadataAttribute)) continue;
        var value = metadata.GetBlobReader(attribute.Value);
        if (value.ReadUInt16() != 1 || value.ReadSerializedString() != "ModId") continue;
        if (id != null) throw new InvalidDataException("The assembly declares more than one ModId.");
        id = value.ReadSerializedString() ?? "";
    }
    return id ?? throw new InvalidDataException("The patch project must declare ModId in AssemblyMetadata.");
}
