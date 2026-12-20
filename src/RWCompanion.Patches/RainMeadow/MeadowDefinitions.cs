using RainWorldCompanion.LiveProtocol;
using RainWorldCompanion.PatchPack;

namespace RWCompanion.Patches.RainMeadow;

internal static class MeadowDefinitions
{
    private static readonly PatchDefinition[] All = PatchManifest.Read(typeof(MeadowDefinitions).Assembly);

    internal static PatchDefinition Create(int number) => All.Single(p => p.Number == number);
}
