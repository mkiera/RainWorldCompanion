using System.Reflection;
using HarmonyLib;
using RWCompanion.Mod;

namespace RWCompanion.Patches.RainMeadow;

public sealed class WatcherCampaignSeed() : MeadowPatch(38)
{
    private static Type online = null!;
    private static Func<int, int, int> range = null!;

    protected override void Install(Harmony harmony, Assembly target)
    {
        online = target.GetType("RainMeadow.OnlineManager", true)!;
        var meadow = target.GetType("RainMeadow.RainMeadow", true)!;
        var save = AccessTools.DeclaredMethod(meadow, "SaveStateHandler")
            ?? throw new MissingMethodException(meadow.FullName, "SaveStateHandler");
        var random = GameAccess.FindType("UnityEngine.Random") ?? throw new TypeLoadException("UnityEngine.Random");
        var method = random.GetMethod("Range", [typeof(int), typeof(int)]) ?? throw new MissingMethodException(random.FullName, "Range");
        range = (Func<int, int, int>)method.CreateDelegate(typeof(Func<int, int, int>));
        harmony.Patch(save, prefix: new HarmonyMethod(typeof(WatcherCampaignSeed), nameof(ChooseSeed)));
    }

    private static void ChooseSeed(object self, object storyGameMode)
    {
        var lobby = GameAccess.Get(online, "lobby");
        if (GameAccess.Get(lobby, "isOwner") is not true || !ReferenceEquals(GameAccess.Get(lobby, "gameMode"), storyGameMode)) return;
        var save = GameAccess.Get(self, "currentSaveState");
        if (GameAccess.EnumValue(GameAccess.Get(save, "saveStateNumber")) != "Watcher") return;
        // Player normally chooses the seed. A creature-only campaign may never spawn a Player.
        var misc = GameAccess.Get(self, "miscProgressionData");
        if (misc != null && GameAccess.Get(misc, "watcherCampaignSeed") is 0)
            GameAccess.Set(misc, "watcherCampaignSeed", range(1, 100000));
    }
}
