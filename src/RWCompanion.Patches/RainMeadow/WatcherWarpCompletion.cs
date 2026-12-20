using System.Reflection;
using HarmonyLib;
using RWCompanion.Mod;

namespace RWCompanion.Patches.RainMeadow;

public sealed class WatcherWarpCompletion() : MeadowPatch(17)
{
    protected override void Install(Harmony harmony, Assembly target)
    {
        var meadow = target.GetType("RainMeadow.RainMeadow", true)!;
        var loaded = AccessTools.DeclaredMethod(meadow, "OverWorld_WorldLoaded");
        var args = loaded?.GetParameters();
        if (args?.Length != 3 || args[1].ParameterType.Name != "OverWorld" || args[2].ParameterType != typeof(bool))
            throw new MissingMethodException(meadow.FullName, "OverWorld_WorldLoaded");
        harmony.Patch(loaded, prefix: new HarmonyMethod(typeof(WatcherWarpCompletion), nameof(HasPendingWarp)));
    }

    private static bool HasPendingWarp(object __instance, object self, bool warpUsed)
    {
        if (!warpUsed || GameAccess.Get(self, "reportBackToGate") != null ||
            GameAccess.Get(self, "specialWarpCallback") != null || GameAccess.Get(self, "worldLoader") != null ||
            GameAccess.Get(self, "warpWorldLoader") != null) return true;
        var meadow = __instance.GetType().Assembly;
        var lobby = GameAccess.Get(meadow.GetType("RainMeadow.OnlineManager"), "lobby");
        return GameAccess.Get(lobby, "isOwner") is not false ||
            meadow.GetType("RainMeadow.StoryGameMode")?.IsInstanceOfType(GameAccess.Get(lobby, "gameMode")) != true;
    }
}
