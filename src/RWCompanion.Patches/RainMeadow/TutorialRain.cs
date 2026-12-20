using System.Collections;
using System.Reflection;
using HarmonyLib;
using RWCompanion.Mod;

namespace RWCompanion.Patches.RainMeadow;

public sealed class TutorialRain() : MeadowPatch(24)
{
    private static Type _manager = null!;
    private static Type _story = null!;
    private static MeadowMap _worlds = null!;

    protected override void Install(Harmony harmony, Assembly target)
    {
        _manager = target.GetType("RainMeadow.OnlineManager", true)!;
        _story = target.GetType("RainMeadow.StoryGameMode", true)!;
        _worlds = new MeadowMap(target, "RainMeadow.WorldSession");
        var tutorial = Type.GetType("OverseerTutorialBehavior, Assembly-CSharp", true)!;
        var update = AccessTools.DeclaredMethod(tutorial, "Update", Type.EmptyTypes)
            ?? throw new MissingMethodException(tutorial.FullName, "Update");
        harmony.Patch(update, prefix: new HarmonyMethod(typeof(TutorialRain), nameof(ReleaseRain)));
    }

    private static void ReleaseRain(object __instance, ref bool ___pauseRain)
    {
        if (!___pauseRain || !_story.IsInstanceOfType(GameAccess.Get(GameAccess.Get(_manager, "lobby"), "gameMode")))
            return;

        // Meadow copies the rain timer from the current world owner.
        var room = GameAccess.Get(__instance, "room");
        var session = _worlds.Find(GameAccess.Get(room, "world"));
        if (GameAccess.Get(session, "isActive") is not true || GameAccess.Get(session, "isOwner") is not true ||
            GameAccess.Get(GameAccess.Get(room, "game"), "Players") is not IList players)
            return;

        if (players.Count == 0 || Dead(players[0]) is true || players.Cast<object>().Any(player =>
            Dead(player) is false && GameAccess.Get(GameAccess.Get(player, "Room"), "name") is "SU_A43" or "SU_A22"))
            ___pauseRain = false;
    }

    private static bool? Dead(object? player) => GameAccess.Get(GameAccess.Get(player, "state"), "dead") as bool?;
}
