using System.Reflection;
using HarmonyLib;
using static RWCompanion.Mod.GameAccess;

namespace RWCompanion.Patches.RainMeadow;

public sealed class CoreSocket() : MeadowPatch(41)
{
    private static Type _manager = null!;

    protected override void Install(Harmony harmony, Assembly target)
    {
        _manager = target.GetType("RainMeadow.OnlineManager", true)!;
        var story = target.GetType("RainMeadow.StoryGameMode", true)!;
        foreach (var name in new[] { "ShouldSyncAPOInWorld", "ShouldSyncAPOInRoom", "ShouldRegisterAPO" })
            harmony.Patch(AccessTools.DeclaredMethod(story, name), postfix: new HarmonyMethod(typeof(CoreSocket), nameof(KeepLocal)));
        var physical = target.GetType("RainMeadow.OnlinePhysicalObject", true)!;
        harmony.Patch(AccessTools.DeclaredMethod(physical, "JoinImpl"), prefix: new HarmonyMethod(typeof(CoreSocket), nameof(AcceptRemote)));
    }

    private static bool IsCoreCell(object? item) =>
        EnumValue(Get(item, "type")) == "EnergyCell" && Text(Get(item, "Room"), "name") == "RM_CORE";

    private static void KeepLocal(object __1, ref bool __result)
    {
        // The socket is temporary. The cell released into the room is a different, persistent object.
        if (__result && Get(__1, "destroyOnAbstraction") is true && IsCoreCell(__1)) __result = false;
    }

    private static bool AcceptRemote(object __instance, object __1) =>
        Get(__1, "destroyOnAbstraction") is not true || !IsCoreCell(Get(__instance, "apo"))
        || Get(Get(_manager, "lobby"), "gameMode")?.GetType().FullName != "RainMeadow.StoryGameMode";
}
