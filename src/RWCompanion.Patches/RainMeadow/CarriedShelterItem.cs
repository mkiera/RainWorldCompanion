using System.Reflection;
using HarmonyLib;
using static RWCompanion.Mod.GameAccess;

namespace RWCompanion.Patches.RainMeadow;

public sealed class CarriedShelterItem() : MeadowPatch(40)
{
    private static Type online = null!;
    private static Type story = null!;
    private static Type extensions = null!;
    private static readonly Dictionary<object, (object OnlineId, string SavedId, string Shelter, object Type)> Guests = new();
    private static readonly HashSet<object> Resolved = new();
    private static object? pendingLobby;
    private static uint generation;
    private static object? campaign;
    private static int slot;
    private static int nextCycle;
    private static string[]? carried;

    protected override void Install(Harmony harmony, Assembly target)
    {
        online = target.GetType("RainMeadow.OnlineManager", true)!;
        story = target.GetType("RainMeadow.StoryGameMode", true)!;
        extensions = target.GetType("RainMeadow.Extensions", true)!;
        var meadow = target.GetType("RainMeadow.RainMeadow", true)!;
        var state = target.GetType("RainMeadow.AbstractPhysicalObjectState", true)!;
        var snapshot = AccessTools.Constructor(state, [target.GetType("RainMeadow.OnlinePhysicalObject", true)!,
            target.GetType("RainMeadow.OnlineResource", true)!, typeof(uint)]);
        harmony.Patch(snapshot, postfix: new HarmonyMethod(typeof(CarriedShelterItem), nameof(CarriedPosition)));
        harmony.Patch(AccessTools.DeclaredMethod(meadow, "SaveState_SessionEnded"),
            prefix: new HarmonyMethod(typeof(CarriedShelterItem), nameof(BeforeSleep)),
            postfix: new HarmonyMethod(typeof(CarriedShelterItem), nameof(AfterSleep)));
        harmony.Patch(AccessTools.DeclaredMethod(target.GetType("RainMeadow.PlayerStateState", true)!, "ReadTo"),
            postfix: new HarmonyMethod(typeof(CarriedShelterItem), nameof(GuestState)));
        harmony.Patch(AccessTools.DeclaredMethod(online, "LeaveLobby"),
            prefix: new HarmonyMethod(typeof(CarriedShelterItem), nameof(Clear)));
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

    private static void BeforeSleep(object game, bool survived, bool newMalnourished)
    {
        // A restart reloads the last successful sleep, including the original loose copy on a host.
        if (!survived || newMalnourished)
        {
            Resolved.Clear();
            return;
        }
        Clear();
        var lobby = Get(online, "lobby");
        if (Get(lobby, "isOwner") is not true ||
            !story.IsInstanceOfType(Get(lobby, "gameMode"))) return;
        foreach (var pair in Items(Get(lobby, "playerAvatars")))
        {
            if (Get(pair, "Key") is not { } guest || Get(guest, "isMe") is not false ||
                Get(pair, "Value") is not { } id || Call(id, "FindEntity", true) is not { } avatar ||
                !ReferenceEquals(Get(avatar, "owner"), guest)) continue;
            var player = Get(Get(avatar, "apo"), "realizedCreature");
            if (Get(player, "objectInStomach") is not { } item || Get(item, "InDen") is not true ||
                !ReferenceEquals(Get(item, "world"), Get(game, "world")) ||
                Get(item, "Room") is not { } room || Get(room, "shelter") is not true ||
                !Items(Get(room, "entities")).Contains(item) || Get(item, "type") is not { } type ||
                Get(Call(extensions, "GetOnlineObject", item), "id") is not { } networkId) continue;
            Guests[guest] = (networkId, Text(item, "ID"), Text(room, "name"), type);
        }
    }

    private static void GuestState(object abstractCreature)
    {
        if (Guests.Count == Resolved.Count) return;
        var lobby = Get(online, "lobby");
        if (!ReferenceEquals(lobby, pendingLobby) || Get(lobby, "isOwner") is not true ||
            !Equals(generation, Get(Get(lobby, "gameMode"), "campaignGeneration"))) return;
        var player = Get(abstractCreature, "realizedCreature");
        if (Get(player, "objectInStomach") is not { } original ||
            Get(player, "room") is not { } room || Get(room, "abstractRoom") is not { } shelter ||
            Get(shelter, "shelter") is not true) return;
        var save = Get(Get(Get(room, "game"), "session"), "saveState");
        if (!SameSave(save)) return;
        var avatar = Call(extensions, "GetOnlineObject", abstractCreature);
        if (Get(avatar, "isAvatar") is not true || Get(avatar, "owner") is not { } guest ||
            Resolved.Contains(guest) || !Guests.TryGetValue(guest, out var prior) || prior.Shelter != Text(shelter, "name") ||
            !Equals(prior.Type, Get(original, "type")) ||
            !Equals(prior.OnlineId, Get(Call(extensions, "GetOnlineObject", original), "id"))) return;

        // The host's saved ID identifies the loose copy. Meadow can assign the same seed to a different item.
        foreach (var item in Items(Get(shelter, "entities")))
        {
            if (ReferenceEquals(item, original) || !Equals(prior.Type, Get(item, "type")) ||
                Text(item, "ID") != prior.SavedId || Get(item, "InDen") is not false ||
                Get(item, "realizedObject") is not { } loose || !ReferenceEquals(Get(loose, "room"), room) ||
                Get(Get(loose, "grabbedBy"), "Count") is not 0 ||
                Get(Call(extensions, "GetOnlineObject", item), "isMine") is not true) continue;
            Resolved.Add(guest);
            Call(loose, "Destroy");
            return;
        }
    }

    private static void AfterSleep(object self, bool survived, bool newMalnourished)
    {
        var lobby = Get(online, "lobby");
        var mode = Get(lobby, "gameMode");
        if (!survived || newMalnourished || !story.IsInstanceOfType(mode) ||
            Get(mode, "campaignGeneration") is not uint run || Get(self, "cycleNumber") is not int cycle ||
            SaveSlot(self) is not int saveSlot) return;
        if (Get(lobby, "isOwner") is false && Get(mode, "saveToDisk") is false &&
            Get(self, "swallowedItems") is string[] items)
            carried = (string[])items.Clone();
        if (carried == null && Guests.Count == 0) return;
        pendingLobby = lobby;
        generation = run;
        campaign = Get(self, "saveStateNumber");
        slot = saveSlot;
        nextCycle = cycle;
    }

    private static object? SaveSlot(object? save) =>
        Get(Get(Get(Get(save, "progression"), "rainWorld"), "options"), "saveSlot");

    private static bool SameSave(object? save) => Equals(slot, SaveSlot(save)) &&
        Equals(campaign, Get(save, "saveStateNumber")) && Equals(nextCycle, Get(save, "cycleNumber"));

    private static void AfterLoad(object host)
    {
        if (carried == null || Get(host, "malnourished") is true) return;
        var lobby = Get(online, "lobby");
        var mode = Get(lobby, "gameMode");
        if (!ReferenceEquals(lobby, pendingLobby) || Get(lobby, "isOwner") is not false ||
            !Equals(generation, Get(mode, "campaignGeneration")) || Get(mode, "saveToDisk") is not false ||
            !SameSave(host))
        {
            Clear();
            return;
        }
        // With Sync Save off, Meadow starts both a new cycle and each retry from a blank client save.
        if (Get(host, "swallowedItems") == null) Set(host, "swallowedItems", carried.Clone());
    }

    private static void Clear()
    {
        Guests.Clear();
        Resolved.Clear();
        pendingLobby = null;
        campaign = null;
        carried = null;
    }

    protected override void Cleanup() => Clear();
}
