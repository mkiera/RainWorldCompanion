using System.Globalization;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;
using RainWorldCompanion.LiveProtocol;

const string defaultAssembly = "src/RWCompanion.Patches/bin/Release/net48/RWCompanion.Patches.dll";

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
        case ["sign", var keyFile, var revision, var output, .. var options] when options.Length <= 2:
        {
            var assembly = ReadLimited(options.ElementAtOrDefault(0) ?? defaultAssembly, PatchPackStore.MaximumAssemblyBytes);
            var minimumApi = options.Length == 2 ? PositiveNumber(options[1]) : PatchPackInstallation.LoaderApi;
            var number = PositiveNumber(revision);
            using var key = ReadKey(keyFile);
            var package = PatchPackStore.CreatePackage(assembly, number, minimumApi, key);
            Inspect(package, key.ExportParameters(false));
            WriteNew(output, package);
            break;
        }
        case ["withdraw", var keyFile, var revision, var output]:
        {
            using var key = ReadKey(keyFile);
            var package = PatchPackStore.CreateWithdrawal(PositiveNumber(revision), key);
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
            Inspect(ReadLimited(packageFile, PatchPackStore.MaximumPackageBytes), publicKey);
            break;
        }
        default:
            Console.Error.WriteLine($"""
                Run from the repository root with dotnet run --project build/PatchPack --
                  public-key <key.pem> <public.json>
                  sign <private.pem> <revision> <output.rwpack> [assembly.dll] [minimumLoaderApi]
                  withdraw <private.pem> <revision> <output.rwpack>
                  verify <public.json> <pack.rwpack>
                Signing uses the Release build of RWCompanion.Patches and loader API {PatchPackInstallation.LoaderApi} by default.
                Existing files are never overwritten.
                """);
            return args is ["--help"] ? 0 : 2;
    }
    return 0;
}
catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
                              or CryptographicException or ArgumentException or InvalidOperationException
                              or BadImageFormatException or KeyNotFoundException or FormatException or JsonException)
{
    Console.Error.WriteLine($"Patch pack error: {error.Message}");
    return 1;
}

static int PositiveNumber(string text) =>
    int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0
        ? number : throw new ArgumentException("Revision and minimum loader API must be positive integers.");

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

static void Inspect(byte[] package, RSAParameters key)
{
    var pack = PatchPackStore.Verify(package, key, int.MaxValue);
    if (pack.Withdrawn)
    {
        Console.WriteLine($"Verified pack {pack.Revision}, all patches withdrawn");
        return;
    }
    // Read the signed assembly's metadata without executing patch code in the publisher.
    using var image = new PEReader(new MemoryStream(pack.AssemblyBytes, writable: false));
    var metadata = image.GetMetadataReader();
    var names = new List<string>();
    foreach (var handle in metadata.TypeDefinitions)
    {
        var type = metadata.GetTypeDefinition(handle);
        if ((type.Attributes & TypeAttributes.Abstract) != 0) continue;
        foreach (var implementation in type.GetInterfaceImplementations())
        {
            var contract = metadata.GetInterfaceImplementation(implementation).Interface;
            if (contract.Kind != HandleKind.TypeReference) continue;
            var reference = metadata.GetTypeReference((TypeReferenceHandle)contract);
            if (metadata.GetString(reference.Name) != nameof(IModPatch)
                || metadata.GetString(reference.Namespace) != typeof(IModPatch).Namespace
                || reference.ResolutionScope.Kind != HandleKind.AssemblyReference) continue;
            var library = metadata.GetAssemblyReference((AssemblyReferenceHandle)reference.ResolutionScope);
            if (metadata.GetString(library.Name) != typeof(IModPatch).Assembly.GetName().Name) continue;
            var name = metadata.GetString(type.Name);
            if (type.GetGenericParameters().Count > 0 || !type.GetMethods().Select(metadata.GetMethodDefinition)
                .Any(m => m.Attributes.HasFlag(MethodAttributes.Public) && metadata.GetString(m.Name) == ".ctor"
                    && m.GetParameters().Count == 0))
                throw new InvalidDataException($"{name} needs a public parameterless constructor and no type parameters.");
            names.Add(name);
        }
    }
    if (names.Count == 0 || names.Count > ModPatchReport.MaximumPatches)
        throw new InvalidDataException($"Expected 1 to {ModPatchReport.MaximumPatches} concrete patch types.");
    Console.WriteLine($"Verified pack {pack.Revision}, minimum loader API {pack.MinimumLoaderApi}, {names.Count} patch types");
    foreach (var name in names) Console.WriteLine($"  {name}");
    Console.WriteLine($"SHA-256 {Convert.ToHexString(SHA256.HashData(package))}");
}
