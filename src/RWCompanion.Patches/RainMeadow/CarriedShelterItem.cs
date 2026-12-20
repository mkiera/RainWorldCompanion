using System.Reflection;
using HarmonyLib;
using static RWCompanion.Mod.GameAccess;

namespace RWCompanion.Patches.RainMeadow;

public sealed class CarriedShelterItem() : MeadowPatch(40)
{
    private static Type online = null!;
    private static Type story = null!;
    private static object? pendingLobby;
    private static uint generation;
    private static object? campaign;
    private static int nextCycle;
    private static string[]? carried;

    protected override void Install(Harmony harmony, Assembly target)
    {
        online = target.GetType("RainMeadow.OnlineManager", true)!;
        story = target.GetType("RainMeadow.StoryGameMode", true)!;
        var meadow = target.GetType("RainMeadow.RainMeadow", true)!;
        var state = target.GetType("RainMeadow.AbstractPhysicalObjectState", true)!;
        var snapshot = AccessTools.Constructor(state, [target.GetType("RainMeadow.OnlinePhysicalObject", true)!,
            target.GetType("RainMeadow.OnlineResource", true)!, typeof(uint)]);
        harmony.Patch(snapshot, postfix: new HarmonyMethod(typeof(CarriedShelterItem), nameof(CarriedPosition)));
        harmony.Patch(AccessTools.DeclaredMethod(meadow, "SaveState_SessionEnded"),
            postfix: new HarmonyMethod(typeof(CarriedShelterItem), nameof(AfterSleep)));
        harmony.Patch(AccessTools.DeclaredMethod(meadow, "ApplyClientSaveState"),
            postfix: new HarmonyMethod(typeof(CarriedShelterItem), nameof(AfterLoad)));
    }

    private static void CarriedPosition(object __instance, object onlineEntity, bool ___inDen)
    {
        if (!___inDen || Get(onlineEntity, "isMine") is not true) return;
        var lobby = Get(online, "lobby");
        if (Get(lobby, "isOwner") is not false || !story.IsInstanceOfType(Get(lobby, "gameMode")) ||
            Get(onlineEntity, "apo") is not { } item || Get(Get(item, "Room"), "shelter") is not true ||
            Get(item, "world") is not { } world || Get(Get(world, "offScreenDen"), "index") is not int den ||
            Get(__instance, "pos") is not { } pos) return;
        foreach (var avatar in Items(Get(Get(world, "game"), "Players")))
        {
            if (!ReferenceEquals(item, Get(Get(avatar, "realizedCreature"), "objectInStomach"))) continue;
            // Stock peers save room changes as loose items. Only the outgoing position uses the world's offscreen den.
            Set(pos, "room", den);
            Set(pos, "abstractNode", -1);
            Set(pos, "x", -1);
            Set(pos, "y", -1);
            Set(__instance, "pos", pos);
            return;
        }
    }

    private static void AfterSleep(object self, bool survived, bool newMalnourished)
    {
        Clear();
        var lobby = Get(online, "lobby");
        var mode = Get(lobby, "gameMode");
        if (!survived || newMalnourished || !story.IsInstanceOfType(mode) || Get(lobby, "isOwner") is not false ||
            Get(mode, "saveToDisk") is not false || Get(mode, "campaignGeneration") is not uint run ||
            Get(self, "cycleNumber") is not int cycle ||
            Get(self, "swallowedItems") is not string[] items) return;
        pendingLobby = lobby;
        generation = run;
        campaign = Get(self, "saveStateNumber");
        nextCycle = cycle;
        carried = (string[])items.Clone();
    }

    private static void AfterLoad(object host)
    {
        // With Sync Save off, Meadow starts the next cycle from a blank client save.
        if (carried != null && ReferenceEquals(Get(online, "lobby"), pendingLobby) &&
            Equals(generation, Get(Get(pendingLobby, "gameMode"), "campaignGeneration")) &&
            Equals(campaign, Get(host, "saveStateNumber")) && Equals(nextCycle, Get(host, "cycleNumber")) &&
            Get(host, "swallowedItems") == null)
            Set(host, "swallowedItems", carried);
        Clear();
    }

    private static void Clear()
    {
        pendingLobby = null;
        campaign = null;
        carried = null;
    }

    protected override void Cleanup() => Clear();
}
