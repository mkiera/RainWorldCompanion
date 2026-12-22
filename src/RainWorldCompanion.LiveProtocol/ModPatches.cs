using System.Reflection;

namespace RainWorldCompanion.LiveProtocol;

public interface IModPatch
{
    PatchDefinition Definition { get; }
    IDisposable Apply(Assembly target);
}

public interface IPeerModPatch : IModPatch
{
    bool HasCompatiblePeers { get; }
}

public sealed class PatchDefinition
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string ModId { get; set; } = "";
    public string AssemblyName { get; set; } = "";
    public string[] ModuleIds { get; set; } = Array.Empty<string>();
    public int Revision { get; set; }
    public int Number { get; set; }
    public bool Beta { get; set; }
    public string Scope { get; set; } = "local";

    public static bool ValidId(string? id) => id is { Length: > 0 and <= 80 }
        && id.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '-' or '_');

    public bool Matches(PatchDefinition? other) => other != null
        && Id == other.Id && Revision == other.Revision && Number == other.Number
        && Name == other.Name && Description == other.Description && Scope == other.Scope && Beta == other.Beta
        && ModId == other.ModId && AssemblyName == other.AssemblyName
        && ModuleIds != null && other.ModuleIds != null && ModuleIds.SequenceEqual(other.ModuleIds);

    public bool IsValid() =>
        ValidId(Id) && Number >= 0 && Revision > 0 && Scope is "local" or "host" or "owner" or "shared"
        && ValidText(ModId, ProtocolInfo.MaximumModIdLength) && ValidText(AssemblyName, 128)
        && ValidText(Name, 96) && ValidText(Description, 320)
        && ModuleIds is { Length: > 0 and <= 32 }
        && ModuleIds.All(value => Guid.TryParseExact(value, "D", out var module) && module != Guid.Empty);

    private static bool ValidText(string? text, int limit) =>
        !string.IsNullOrWhiteSpace(text) && text!.Length <= limit && !text.Any(char.IsControl);
}

public sealed class ModPatchStatus
{
    public const string WaitingForPeers = "Waiting for other players to enable the same patch revision.";
    public int PackRevision { get; set; }
    public PatchDefinition Definition { get; set; } = new();
    public string State { get; set; } = "";
    public string Reason { get; set; } = "";
}

public sealed class ModPatchReport
{
    public const int MaximumPatches = 128;
    public int PackRevision { get; set; }
    public ModPatchStatus[] Patches { get; set; } = Array.Empty<ModPatchStatus>();
    public string Problem { get; set; } = "";

    public bool IsValid()
    {
        if (Problem is not { Length: <= 240 } || Patches is not { Length: <= MaximumPatches }
            || PackRevision < 0 || PackRevision == 0 && (Patches.Length > 0 || Problem.Length == 0)) return false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return Patches.All(p => p?.Definition?.IsValid() == true && p.PackRevision >= 0 && seen.Add(p.Definition.Id)
            && p.State is "active" or "disabled" or "skipped" or "failed" && p.Reason is { Length: <= 240 });
    }
}
