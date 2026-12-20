using RainWorldCompanion.LiveProtocol;

namespace RWCompanion.Patches.RainMeadow;

internal static class LanTimeoutDefinition
{
    internal static PatchDefinition Create() => new()
    {
        Id = "rainmeadow.lan-timeout",
        Number = 1,
        Name = "Rain Meadow LAN timeout",
        Description = "Fixes a bug that could disconnect players from a LAN game during a long load or a brief freeze.",
        ModId = "henpemaz_rainmeadow",
        AssemblyName = "Rain Meadow",
        ModuleIds =
        [
            "4a207cc3-eefb-4d2c-adf0-ada7e56855f1", // Workshop 1.16.3
            "35eb6b55-7290-466b-bab2-f6f6ec618f10", // GitHub 1.17.1
            "6ee103bb-564b-4435-a94d-1bf3531bff11"  // GitHub 1.17.2
        ],
        Revision = 1
    };
}
