using RainWorldCompanion.LiveProtocol;

namespace RWCompanion.Patches.RainMeadow;

internal static class MeadowDefinitions
{
    private const string Workshop1163 = "4a207cc3-eefb-4d2c-adf0-ada7e56855f1";
    private const string Workshop1171 = "35eb6b55-7290-466b-bab2-f6f6ec618f10";
    private const string Release1172 = "6ee103bb-564b-4435-a94d-1bf3531bff11";

    internal static readonly PatchDefinition[] All =
    [
        Fix(1, "lan-timeout", "Rain Meadow LAN timeout",
            "Fixes a bug that could disconnect players from a LAN game during a long load or a brief freeze."),
        Fix(2, "interrupted-save", "Interrupted online saves",
            "Protects your previous online save if the game closes while saving or cannot read the slot."),
        Fix(3, "shared-save-data", "Campaigns that look empty",
            "Fixes online campaigns appearing empty when a save and its backup share the same data."),
        Fix(4, "host-disconnect", "Freeze when the host leaves",
            "Fixes a freeze that can leave guests stuck in the game after the host disconnects."),
        Fix(5, "missing-object", "Objects that leave the world",
            "Fixes an error when another player tries to take control of an object that has already left the world."),
        Fix(6, "late-reply", "Late replies after disconnecting",
            "Fixes an error when a reply arrives after the player has disconnected."),
        Fix(7, "lobby-exit", "Getting stuck when leaving a lobby",
            "Fixes a crash or a stuck screen when a lobby error occurs during a menu change."),
        Fix(8, "pipe-rider", "Losing control after a pipe",
            "Fixes riders being unable to move after another player carries them through a pipe."),
        Fix(9, "region-paths", "Creatures moving to the wrong region",
            "Fixes other players’ creatures trying to move back into the previous region after a region change."),
        Fix(10, "pomegranate", "Invisible pomegranates",
            "Fixes pomegranates that guests cannot see when they enter a room."),
        Fix(11, "rotten-popcorn", "Rotten popcorn",
            "Fixes rotten popcorn giving a full food pip in online games."),
        Fix(12, "needle-fade", "Spearmaster’s needles",
            "Fixes Spearmaster’s needles going dark for other players while they are still connected."),
        Fix(13, "frog-attachment", "Thrown frogs",
            "Fixes a thrown frog appearing to fall off another player while still attached."),
        Fix(14, "frog-drain", "Frog drain and starvation",
            "Fixes the effects of starvation and a frog draining food canceling each other out."),
        Fix(15, "grub-call", "Repeated vulture calls",
            "Fixes a vulture grub calling a second time on another player’s screen."),
        Fix(16, "ripple-map", "Watcher ripple egg map",
            "Fixes the ripple egg map failing to open for guests who have no local Watcher campaign."),
        Fix(17, "warp-completion", "Watcher warps ending early",
            "Fixes Watcher warps ending too soon or finishing twice for guests."),
        Fix(18, "warp-shelter", "Joining after a Watcher warp",
            "Fixes new guests starting at the previous shelter after the host has warped."),
        Fix(19, "warp-reload", "Rooms reloading during a warp",
            "Fixes errors when a shortcut or room updates while a Watcher warp reloads the region."),
        Fix(20, "spectate-focus", "Spectating with a controller",
            "Fixes the spectate list opening with no way to select a player using a controller."),
        Fix(21, "arena-preferences", "Personal Arena settings",
            "Fixes joined Arena lobbies overwriting your own settings and playlists."),
        Fix(22, "missing-capes", "Missing cape list",
            "Fixes Rain Meadow failing to start when the cape list is missing.")
    ];

    internal static PatchDefinition Create(int number) => All.Single(p => p.Number == number);

    private static PatchDefinition Fix(int number, string id, string name, string description) => new()
    {
        Id = "rainmeadow." + id,
        Number = number,
        Name = name,
        Description = description,
        ModId = "henpemaz_rainmeadow",
        AssemblyName = "Rain Meadow",
        ModuleIds = [Workshop1163, Workshop1171, Release1172],
        Revision = 1
    };
}
