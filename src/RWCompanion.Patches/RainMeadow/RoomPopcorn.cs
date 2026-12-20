using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RWCompanion.Mod;

namespace RWCompanion.Patches.RainMeadow;

public sealed class RoomPopcorn() : MeadowPatch(28)
{
    private static Type _manager = null!;
    private static MeadowMap _rooms = null!;
    private static MeadowMap _objects = null!;
    private static readonly ConditionalWeakTable<object, List<object>> Pending = new();
    private static readonly List<WeakReference<object>> WaitingRooms = new();

    protected override void Install(Harmony harmony, Assembly target)
    {
        _manager = target.GetType("RainMeadow.OnlineManager", true)!;
        _rooms = new MeadowMap(target, "RainMeadow.RoomSession");
        _objects = new MeadowMap(target, "RainMeadow.OnlinePhysicalObject");
        var room = target.GetType("RainMeadow.RoomSession", true)!;
        var activate = AccessTools.DeclaredMethod(room, "ActivateImpl", Type.EmptyTypes)
            ?? throw new MissingMethodException(room.FullName, "ActivateImpl");
        var plant = Type.GetType("SeedCob, Assembly-CSharp", true)!;
        var place = AccessTools.DeclaredMethod(plant, "PlaceInRoom", [plant.Assembly.GetType("Room", true)!])
            ?? throw new MissingMethodException(plant.FullName, "PlaceInRoom");
        harmony.Patch(activate, prefix: new HarmonyMethod(typeof(RoomPopcorn), nameof(Activate)));
        harmony.Patch(place, prefix: new HarmonyMethod(typeof(RoomPopcorn), nameof(Place)));
    }

    private static bool Place(object __instance, object __0)
    {
        if (GameAccess.Get(_manager, "lobby") == null) return true;
        var room = GameAccess.Get(__0, "abstractRoom");
        if (GameAccess.Get(room, "firstTimeRealized") is not true ||
            ReferenceEquals(GameAccess.Get(room, "realizedRoom"), __0) ||
            GameAccess.Get(__instance, "AbstractCob") is not { } cob ||
            !Equals(GameAccess.Get(cob, "originRoom"), GameAccess.Get(room, "index")) ||
            _rooms.Find(room) is not { } session || GameAccess.Get(session, "isActive") is not false ||
            _objects.Find(cob) != null || GameAccess.Get(room, "entities") is not IList entities)
            return true;

        // Room.Loaded creates the local plant before Meadow assigns a room owner.
        int index = entities.IndexOf(cob);
        if (index < 0) return true;
        if (!Pending.TryGetValue(session, out var plants))
        {
            plants = new List<object>();
            Pending.Add(session, plants);
            WaitingRooms.RemoveAll(r => !r.TryGetTarget(out _));
            WaitingRooms.Add(new WeakReference<object>(session));
        }
        plants.Add(cob);
        entities.RemoveAt(index);
        return false;
    }

    private static void Activate(object __instance)
    {
        if (!Pending.TryGetValue(__instance, out var plants)) return;
        WaitingRooms.RemoveAll(r => !r.TryGetTarget(out var room) || ReferenceEquals(room, __instance));
        Pending.Remove(__instance);
        Restore(__instance, plants);
    }

    private static void Restore(object session, List<object> plants)
    {
        var room = GameAccess.Get(session, "absroom");
        if (!ReferenceEquals(_rooms.Find(room), session) || GameAccess.Get(room, "entities") is not IList entities) return;
        var mode = GameAccess.Get(GameAccess.Get(_manager, "lobby"), "gameMode");
        var world = GameAccess.Get(GameAccess.Get(session, "worldSession"), "world");
        if (mode == null || GameAccess.Get(world, "game") is not { } game ||
            GameAccess.Call(mode, "ShouldSpawnRoomItems", game, session) is not true) return;
        foreach (var plant in plants)
            if (_objects.Find(plant) == null && !entities.Contains(plant))
                entities.Add(plant);
    }

    protected override void Cleanup()
    {
        foreach (var reference in WaitingRooms)
        {
            if (!reference.TryGetTarget(out var session) || !Pending.TryGetValue(session, out var plants)) continue;
            Pending.Remove(session);
            Restore(session, plants);
        }
        WaitingRooms.Clear();
    }
}
