using System.Reflection;
using HarmonyLib;
using RWCompanion.Mod;

namespace RWCompanion.Patches.RainMeadow;

public sealed class SaintRubicon() : MeadowPatch(29)
{
    private static Type online = null!, story = null!, rpc = null!;

    protected override void Install(Harmony harmony, Assembly target)
    {
        online = target.GetType("RainMeadow.OnlineManager", true)!;
        story = target.GetType("RainMeadow.StoryGameMode", true)!;
        rpc = target.GetType("RainMeadow.RPCEvent", true)!;
        var meadow = target.GetType("RainMeadow.RainMeadow", true)!;
        var den = AccessTools.DeclaredMethod(meadow, "RainWorldGame_ForceSaveNewDenLocation")
            ?? throw new MissingMethodException(meadow.FullName, "RainWorldGame_ForceSaveNewDenLocation");
        var game = den.GetParameters()[1].ParameterType.Assembly;
        var intro = game.GetType("MoreSlugcats.MSCRoomSpecificScript+HR_C01RegionIntro", true)!;
        var update = AccessTools.DeclaredMethod(intro, "Update", [typeof(bool)])
            ?? throw new MissingMethodException(intro.FullName, "Update");
        harmony.Patch(den, prefix: new HarmonyMethod(typeof(SaintRubicon), nameof(FollowDescent)));
        harmony.Patch(update, prefix: new HarmonyMethod(typeof(SaintRubicon), nameof(CameraReady)));
    }

    private static void FollowDescent(object game, string roomName)
    {
        if (roomName != "HR_C01") return;
        var lobby = GameAccess.Get(online, "lobby");
        var mode = GameAccess.Get(lobby, "gameMode");
        if (!story.IsInstanceOfType(mode) || GameAccess.Get(mode, "applyingRemoteDenLocation") is not true) return;
        var sender = GameAccess.Get(GameAccess.Get(rpc, "currentRPCEvent"), "from");
        if (sender == null || GameAccess.Get(lobby, "isOwner") is not true &&
            !ReferenceEquals(sender, GameAccess.Get(lobby, "owner"))) return;

        var world = GameAccess.Get(game, "world");
        var overWorld = GameAccess.Get(game, "overWorld");
        if (GameAccess.EnumValue(GameAccess.Get(game, "StoryCharacter")) != "Saint" ||
            world == null || GameAccess.Text(world, "name") != "SB" || overWorld == null ||
            GameAccess.Get(overWorld, "worldLoader") != null || GameAccess.Get(GameAccess.Get(game, "manager"), "upcomingProcess") != null ||
            GameAccess.Get(game, "globalRain") is not { } rain) return;

        var warp = GameAccess.Get(AccessTools.Field(overWorld.GetType(), "currentSpecialWarp").FieldType, "WARP_VS_HR");
        if (warp == null) return;
        var entrance = GameAccess.Get(GameAccess.Call(world, "GetAbstractRoom", "SB_E05SAINT"), "realizedRoom");
        var descent = GameAccess.Items(GameAccess.Get(entrance, "updateList"))
            .FirstOrDefault(item => item?.GetType().FullName == "MoreSlugcats.MSCRoomSpecificScript+VS_E05WrapAround");
        if (descent != null) GameAccess.Set(descent, "loadStarted", true);
        GameAccess.Call(rain, "ResetRain");
        GameAccess.Call(overWorld, "InitiateSpecialWarp", warp, descent);
    }

    private static bool CameraReady(object __instance)
    {
        if (!story.IsInstanceOfType(GameAccess.Get(GameAccess.Get(online, "lobby"), "gameMode"))) return true;
        // The intro selects camera position 1, which the room we are leaving may not have.
        var room = GameAccess.Get(__instance, "room");
        var cameras = GameAccess.Get(GameAccess.Get(room, "game"), "cameras") as Array;
        return room != null && cameras is { Length: > 0 } && ReferenceEquals(GameAccess.Get(cameras.GetValue(0), "room"), room);
    }
}
