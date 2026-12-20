using System.Collections;
using System.Reflection;
using HarmonyLib;
using RWCompanion.Mod;
using Remix = (System.Collections.Generic.Dictionary<string, bool> Bools, System.Collections.Generic.Dictionary<string, float> Floats, System.Collections.Generic.Dictionary<string, int> Ints);

namespace RWCompanion.Patches.RainMeadow;

public sealed class RemixHandoff() : MeadowPatch(35)
{
    private static Type manager = null!, mode = null!;
    private static WeakReference? joinedLobby;
    private static Remix? local;

    protected override void Install(Harmony harmony, Assembly target)
    {
        manager = target.GetType("RainMeadow.OnlineManager", true)!;
        mode = target.GetType("RainMeadow.OnlineGameMode", true)!;
        var lobby = target.GetType("RainMeadow.Lobby", true)!;
        var resource = target.GetType("RainMeadow.OnlineResource", true)!;
        harmony.Patch(lobby.GetConstructors().Single(), postfix: new HarmonyMethod(typeof(RemixHandoff), nameof(Remember)));
        harmony.Patch(AccessTools.DeclaredMethod(resource, "NewOwner"),
            prefix: new HarmonyMethod(typeof(RemixHandoff), nameof(Transfer)));
    }

    protected override void Cleanup()
    {
        joinedLobby = null;
        local = null;
    }

    private static void Remember(object __instance)
    {
        joinedLobby = null;
        local = null;
        if (GameAccess.Get(__instance, "isOwner") is true || GameAccess.Get(__instance, "modsChecked") is true) return;
        if (GameAccess.Call(mode, "GetHostRemixSettings", GameAccess.Get(__instance, "gameMode")) is Remix settings &&
            settings.Bools.Count + settings.Floats.Count + settings.Ints.Count > 0)
        {
            joinedLobby = new WeakReference(__instance);
            local = settings;
        }
    }

    private static void Transfer(object __instance, object? __0)
    {
        if (!ReferenceEquals(joinedLobby?.Target, __instance) || local is not { } settings ||
            !ReferenceEquals(GameAccess.Get(manager, "lobby"), __instance) ||
            GameAccess.Get(__0, "isMe") is not true || GameAccess.Get(GameAccess.Get(__instance, "owner"), "hasLeft") is not true)
            return;

        // Workshop guests read Remix options only once, so changing them while guests remain would split the lobby.
        if (!Alone(GameAccess.Get(manager, "players"), __0) || !Alone(GameAccess.Get(__instance, "participants"), __0)) return;
        GameAccess.Call(mode, "SetClientRemixSettings", settings.Bools, settings.Floats, settings.Ints);
        GameAccess.Set(__instance, "configurableBools", settings.Bools);
        GameAccess.Set(__instance, "configurableFloats", settings.Floats);
        GameAccess.Set(__instance, "configurableInts", settings.Ints);
        GameAccess.Set(__instance, "latestState", null);
    }

    private static bool Alone(object? players, object? me) => players is IList list && list.Contains(me) &&
        list.Cast<object>().All(p => ReferenceEquals(p, me) || GameAccess.Get(p, "hasLeft") is true);
}
