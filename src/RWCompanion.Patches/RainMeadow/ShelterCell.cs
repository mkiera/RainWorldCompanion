using System.Reflection;
using HarmonyLib;
using static RWCompanion.Mod.GameAccess;

namespace RWCompanion.Patches.RainMeadow;

public sealed class ShelterCell() : MeadowPatch(43)
{
    private static Type _manager = null!;

    protected override void Install(Harmony harmony, Assembly target)
    {
        _manager = target.GetType("RainMeadow.OnlineManager", true)!;
        var tracker = FindType("MoreSlugcats.PersistentObjectTracker") ?? throw new TypeLoadException("PersistentObjectTracker");
        harmony.Patch(AccessTools.DeclaredMethod(tracker, "LinkObjectToTracker"),
            postfix: new HarmonyMethod(typeof(ShelterCell), nameof(KeepShelterPosition)));
    }

    private static void KeepShelterPosition(object __instance, object __0, bool __result)
    {
        // The tracker matches cells by type alone and can move a saved cell back to the core on load.
        if (!__result || Text(__instance, "lastSeenRoom") != "RM_CORE"
            || EnumValue(Get(__0, "type")) != "EnergyCell"
            || Get(Get(_manager, "lobby"), "gameMode")?.GetType().FullName != "RainMeadow.StoryGameMode"
            || Get(__0, "Room") is not { } room || Get(room, "shelter") is not true
            || Text(Get(room, "world"), "name") != Text(__instance, "lastSeenRegion")) return;

        Call(__instance, "ChangeDesiredSpawnLocation", Get(__0, "pos"));
        Set(__instance, "lastSeenRoom", Text(room, "name"));
    }
}
