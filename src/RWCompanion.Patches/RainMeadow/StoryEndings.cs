using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using static RWCompanion.Mod.GameAccess;

namespace RWCompanion.Patches.RainMeadow;

public sealed class GourmandEnding() : MeadowPatch(30)
{
    private static readonly StoryEnding Ending = new("Gourmand", "OE_FINAL03", "OE_SEXTRA", "GoToRedsGameOver");
    protected override void Install(Harmony harmony, Assembly target) => Ending.Install(harmony, target, GetType());
    protected override void Cleanup() => Ending.Clear();
    private static bool ReceiveDen(object __0, string __1, bool __2, bool __runOriginal) =>
        __runOriginal && !Ending.RecordDen(__0, __1, __2);
    private static void Before(out bool __state) => __state = Ending.CanStart;
    private static void Receive(MethodBase __originalMethod, bool __state, bool __runOriginal) =>
        Ending.Receive(__originalMethod, __runOriginal && __state);
    private static bool CanRecord(object __0, bool __1) => Ending.CanRecord(__0, __1);
    private static void Saved(object __instance, bool __result) => Ending.Saved(__instance, __result);
}

public sealed class ArtificerEnding() : MeadowPatch(31)
{
    private static readonly StoryEnding Ending = new("Artificer", "LC_FINAL", "LC_FINAL", "GoToRedsGameOver");
    protected override void Install(Harmony harmony, Assembly target) => Ending.Install(harmony, target, GetType());
    protected override void Cleanup() => Ending.Clear();
    private static bool ReceiveDen(object __0, string __1, bool __2, bool __runOriginal) =>
        __runOriginal && !Ending.RecordDen(__0, __1, __2);
    private static void Before(out bool __state) => __state = Ending.CanStart;
    private static void Receive(MethodBase __originalMethod, bool __state, bool __runOriginal) =>
        Ending.Receive(__originalMethod, __runOriginal && __state);
    private static bool CanRecord(object __0, bool __1) => Ending.CanRecord(__0, __1);
    private static void Saved(object __instance, bool __result) => Ending.Saved(__instance, __result);
}

public sealed class RivuletEnding() : MeadowPatch(32)
{
    private static readonly StoryEnding Ending = new("Rivulet", "SL_AI", "SL_AI", "GoToRivuletEnding");
    protected override void Install(Harmony harmony, Assembly target) => Ending.Install(harmony, target, GetType());
    protected override void Cleanup() => Ending.Clear();
    private static void ReceiveDen(MethodBase __originalMethod, string __0, bool __1, bool __runOriginal) =>
        Ending.Receive(__originalMethod, __runOriginal, null, __0, __1);
    private static void Before(out bool __state) => __state = Ending.CanStart;
    private static void Receive(MethodBase __originalMethod, object __0, bool __state, bool __runOriginal) =>
        Ending.Receive(__originalMethod, __runOriginal && __state, __0);
    private static bool CanRecord(object __0, bool __1) => Ending.CanRecord(__0, __1);
    private static void Saved(object __instance, bool __result) => Ending.Saved(__instance, __result);
}

public sealed class SaintEnding() : MeadowPatch(33)
{
    private static readonly StoryEnding Ending = new("Saint", "HR_FINAL", "SI_SAINTINTRO", "GoToSaintEnding");
    protected override void Install(Harmony harmony, Assembly target) => Ending.Install(harmony, target, GetType());
    protected override void Cleanup() => Ending.Clear();
    private static void ReceiveDen(MethodBase __originalMethod, string __0, bool __1, bool __runOriginal) =>
        Ending.Receive(__originalMethod, __runOriginal, null, __0, __1);
    private static void Before(out bool __state) => __state = Ending.CanStart;
    private static void Receive(MethodBase __originalMethod, object __0, bool __state, bool __runOriginal) =>
        Ending.Receive(__originalMethod, __runOriginal && __state, __0);
    private static bool CanRecord(object __0, bool __1) => Ending.CanRecord(__0, __1);
    private static void Saved(object __instance, bool __result) => Ending.Saved(__instance, __result);
}

public sealed class SpearmasterEnding() : MeadowPatch(34)
{
    private static readonly StoryEnding Ending = new("Spear", "SI_A07", "SI_A07", "GoToSpearmasterEnding");
    protected override void Cleanup() => Ending.Clear();
    private static void ReceiveDen(MethodBase __originalMethod, string __0, bool __1, bool __runOriginal) =>
        Ending.Receive(__originalMethod, __runOriginal, null, __0, __1);
    private static void Before(out bool __state) => __state = Ending.CanStart;
    private static void Receive(MethodBase __originalMethod, object __0, bool __state, bool __runOriginal) =>
        Ending.Receive(__originalMethod, __runOriginal && __state, __0);
    private static bool CanRecord(object __0, bool __1) => Ending.CanRecord(__0, __1);
    private static void Saved(object __instance, bool __result) => Ending.Saved(__instance, __result);

    protected override void Install(Harmony harmony, Assembly target)
    {
        Ending.Install(harmony, target, GetType());
        var type = target.GetType("RainMeadow.RainMeadow", true)!;
        var update = AccessTools.DeclaredMethod(type, "SpearmasterEnding_Update")
            ?? throw new MissingMethodException(type.FullName, "SpearmasterEnding_Update");
        harmony.Patch(update, prefix: new HarmonyMethod(GetType(), nameof(BeforeBroadcast)),
            postfix: new HarmonyMethod(GetType(), nameof(AfterBroadcast)));
    }

    private static void BeforeBroadcast(object self, out bool __state) =>
        __state = Text(self, "SMEndingPhase") == "PEARLDATA" && !Ending.Finished(Get(Get(self, "room"), "game"));

    private static void AfterBroadcast(object self, bool __state, bool __runOriginal)
    {
        if (!__runOriginal || !__state || Text(self, "SMEndingPhase") != "SCROLL") return;
        var room = Get(self, "room");
        if (Text(Get(room, "abstractRoom"), "name") == "SI_A07") Ending.Broadcast(Get(room, "game"));
    }
}

internal sealed class StoryEnding(string campaign, string room, string den, string method)
{
    private Type online = null!, rpc = null!, storyType = null!, custom = null!, mods = null!;
    private object? saving;
    private bool accepted;
    private MethodInfo ending = null!, beat = null!, force = null!;
    private Delegate sendEnding = null!;
    private PendingEnding pending = new();
    private ConditionalWeakTable<object, object> recorded = new();

    internal void Install(Harmony harmony, Assembly target, Type patch)
    {
        online = target.GetType("RainMeadow.OnlineManager", true)!;
        rpc = target.GetType("RainMeadow.RPCEvent", true)!;
        storyType = target.GetType("RainMeadow.StoryGameMode", true)!;
        var methods = target.GetType("RainMeadow.StoryRPCs", true)!;
        var game = Type.GetType("RainWorldGame, Assembly-CSharp", true)!;
        custom = game.Assembly.GetType("RWCustom.Custom", true)!;
        mods = game.Assembly.GetType("ModManager", true)!;
        beat = game.GetMethod("BeatGameMode", [game, typeof(bool)]) ?? throw new MissingMethodException(game.Name, "BeatGameMode");
        ending = methods.GetMethod(method, method == "GoToRedsGameOver" ? Type.EmptyTypes : [rpc])
            ?? throw new MissingMethodException(methods.Name, method);
        if (method != "GoToRedsGameOver") sendEnding = ending.CreateDelegate(typeof(Action<>).MakeGenericType(rpc));
        force = methods.GetMethod("ForceSaveNewDenLocation", [typeof(string), typeof(bool)])
            ?? throw new MissingMethodException(methods.Name, "ForceSaveNewDenLocation");
        var progression = game.Assembly.GetType("PlayerProgression", true)!;
        var write = progression.GetMethod("SaveWorldStateAndProgression", [typeof(bool)])
            ?? throw new MissingMethodException(progression.Name, "SaveWorldStateAndProgression");
        harmony.Patch(write, postfix: new HarmonyMethod(patch, "Saved"));
        if (method == "GoToRedsGameOver")
        {
            var forceGame = game.GetMethod("ForceSaveNewDenLocation", [game, typeof(string), typeof(bool)])
                ?? throw new MissingMethodException(game.Name, "ForceSaveNewDenLocation");
            harmony.Patch(forceGame, prefix: new HarmonyMethod(patch, "ReceiveDen") { priority = Priority.Last });
        }
        else harmony.Patch(force, postfix: new HarmonyMethod(patch, "ReceiveDen"));
        harmony.Patch(ending, prefix: new HarmonyMethod(patch, "Before"), postfix: new HarmonyMethod(patch, "Receive"));
        harmony.Patch(beat, prefix: new HarmonyMethod(patch, "CanRecord"));
    }

    internal void Clear()
    {
        pending = new();
        recorded = new();
    }

    private object? Game => Get(Get(Get(custom, "rainWorld"), "processManager"), "currentMainLoop");
    private static object? Save(object? game) => Get(Get(game, "session"), "saveState");
    private string Flag => campaign == "Saint" ? "ascended" : "altEnding";
    internal bool Finished(object? game) => Get(Get(Save(game), "deathPersistentSaveData"), Flag) is true;

    // A local fade may finish after the same win arrived from another player.
    internal bool CanRecord(object game, bool standard) => standard || !recorded.TryGetValue(game, out var save)
        || !ReferenceEquals(save, Save(game)) || !Finished(game);

    private bool Campaign(object? game, object? story) => game != null && story?.GetType() == storyType &&
        Get(mods, "MSC") is true && Get(game, "IsStorySession") is true &&
        EnumValue(Get(story, "currentCampaign")) == campaign && EnumValue(Get(game, "StoryCharacter")) == campaign &&
        EnumValue(Get(Save(game), "saveStateNumber")) == campaign;

    internal bool CanStart => Get(Get(Game, "manager"), "upcomingProcess") == null;

    // Meadow has already forwarded the den. BeatGameMode saves that same den with the win in one write.
    internal bool RecordDen(object game, string shelter, bool saveWorld) =>
        saving == null && !saveWorld && shelter == den && ReferenceEquals(game, Game) &&
        Get(Get(online, "lobby"), "gameMode") is { } story && Get(story, "applyingRemoteDenLocation") is true &&
        Get(story, "denForcedThisCycle") is true && Text(story, "myLastDenPos") == den &&
        Receive(force, true, shelter: shelter);

    internal bool Receive(MethodBase called, bool ran, object? argument = null, string? shelter = null, bool saveWorld = false)
    {
        var message = Get(rpc, "currentRPCEvent");
        if (!ran || !called.Equals(Get(Get(message, "handler"), "method")) || Get(message, "from") is not { } sender ||
            Get(sender, "isMe") is not false || Get(sender, "hasLeft") is not false ||
            Get(online, "lobby") is not { } lobby || Get(lobby, "gameMode") is not { } story ||
            !Items(Get(lobby, "participants")).Any(p => ReferenceEquals(p, sender)) ||
            Game is not { } game || !Campaign(game, story) || Save(game) is not { } save ||
            Get(story, "campaignGeneration") is not uint generation || Get(game, "clock") is not int tick) return false;

        bool host = Get(lobby, "isOwner") is true;
        bool reds = method == "GoToRedsGameOver";
        bool location = called.Name == "ForceSaveNewDenLocation";
        if (!host && !ReferenceEquals(sender, Get(lobby, "owner")) ||
            !location && !reds && !ReferenceEquals(argument, message)) return false;

        var manager = Get(game, "manager");
        string next = EnumValue(Get(manager, "upcomingProcess"));
        // Outer Expanse and Metropolis start the slideshow before saving. The other finales save first.
        bool first = reds != location;
        var signal = pending.Take(game);
        if (location && (shelter != den || saveWorld) ||
            Get(Get(save, "deathPersistentSaveData"), Flag) is not false ||
            host && !InFinalRoom(lobby, sender)) return false;
        if (reds && (campaign == "Gourmand"
                ? next != "SlideShow" || EnumValue(Get(manager, "nextSlideshow")) != "GourmandAltEnd"
                : next != "KarmaToMinScreen")) return false;
        if (first)
        {
            if (reds || next == "") pending.Start(game, sender, lobby, save, generation, tick);
            return false;
        }

        // Moon fades out for 200 ticks before credits. The other pairs are sent in the same update.
        if (signal?.Matches(sender, lobby, save, generation, tick, campaign == "Rivulet" ? 600 : 120) != true ||
            !reds && (Text(save, "denPosition") != den || next != (host ? "" : campaign == "Rivulet" ? "SlideShow" : "Credits")) ||
            !Ready(game, story, save) || recorded.TryGetValue(game, out _)) return false;
        if (!Record(game, story, save)) return false;
        recorded.Add(game, save);
        if (host && !reds)
        {
            ending.Invoke(null, [null]);
            Send(lobby, sender);
        }
        return true;
    }

    internal void Saved(object progression, bool success)
    {
        if (ReferenceEquals(saving, progression)) accepted = success;
    }

    private bool Record(object game, object story, object save)
    {
        if (saving != null || Get(story, "applyingRemoteDenLocation") is not bool previous ||
            Get(story, "saveToDisk") is not bool disk || Get(save, "progression") is not { } progression ||
            Get(Get(progression, "miscProgressionData"), "integersMSC") is not int[] unlocks ||
            Get(save, "deathPersistentSaveData") is not { } data || Get(save, "miscWorldSaveData") is not { } world ||
            campaign == "Gourmand" && Get(data, "winState") == null) return false;

        // BeatGameMode sets completion flags before the game's save routine can refuse the write.
        var before = (int[])unlocks.Clone();
        var karma = Get(data, "karma");
        var ascended = Get(data, "ascended");
        var reinforced = Get(data, "reinforcedKarma");
        var throws = Get(world, "SSaiThrowOuts");
        var food = Get(save, "skipNextCycleFoodDrain");
        var previousDen = Get(save, "denPosition");
        var forced = Get(save.GetType(), "forcedEndRoomToAllowwSave");
        bool complete = false;
        saving = progression;
        accepted = false;
        try
        {
            Set(story, "applyingRemoteDenLocation", true);
            if (campaign == "Artificer") Set(data, "reinforcedKarma", false);
            if (campaign == "Gourmand") Set(world, "SSaiThrowOuts", 0);
            beat.Invoke(null, [game, false]);
            complete = (!disk || accepted) && Finished(game) && Text(save, "denPosition") == den;
            return complete;
        }
        finally
        {
            saving = null;
            Set(story, "applyingRemoteDenLocation", previous);
            Set(save.GetType(), "forcedEndRoomToAllowwSave", forced);
            if (!complete)
            {
                before.CopyTo(unlocks, 0);
                Set(data, Flag, false);
                Set(data, "ascended", ascended);
                Set(data, "karma", karma);
                Set(data, "reinforcedKarma", reinforced);
                Set(world, "SSaiThrowOuts", throws);
                Set(save, "skipNextCycleFoodDrain", food);
                Set(save, "denPosition", previousDen);
            }
        }
    }

    private bool InFinalRoom(object lobby, object sender)
    {
        foreach (var avatar in Items(Get(lobby, "playerAvatars")))
        {
            if (!ReferenceEquals(Get(avatar, "Key"), sender) || Get(avatar, "Value") is not { } id) continue;
            var entity = Call(id, "FindEntity", true);
            if (ReferenceEquals(Get(entity, "owner"), sender) &&
                Text(Get(Get(entity, "abstractCreature"), "Room"), "name") == room) return true;
        }
        return false;
    }

    private static bool Ready(object game, object story, object save)
    {
        var progression = Get(save, "progression");
        var session = Get(game, "session");
        if (!ReferenceEquals(Get(Get(game, "rainWorld"), "progression"), progression) ||
            !ReferenceEquals(Get(progression, "currentSaveState"), save) || Get(progression, "loadInProgress") is not false ||
            Get(progression, "miscProgressionData") == null || Get(save, "miscWorldSaveData") == null ||
            Get(save, "deathPersistentSaveData") == null || Get(session, "creatureCommunities") == null ||
            Get(Get(game, "overWorld"), "activeWorld") is not { } world || Get(world, "region") == null || Get(world, "regionState") == null ||
            Get(game, "FirstAlivePlayer") is not { } player || Get(player, "Room") == null ||
            !ReferenceEquals(Get(player, "world"), world) || Get(player, "realizedCreature") is not { } body ||
            Get(Get(body, "playerState"), "playerNumber") is not int index ||
            Get(session, "playerSessionRecords") is not Array records || index < 0 || index >= records.Length ||
            records.GetValue(index) == null) return false;
        if (Get(story, "saveToDisk") is false) return true;
        if (Get(progression, "saveFileDataInMemory") is not { } file || !OnlineSlot.FileType.IsInstanceOfType(file) ||
            OnlineSlot.FileName(file) == null ||
            OnlineSlot.ReadFailed(file) || Get(progression, "CanSave") is not true) return false;
        var writer = OnlineSlot.Method("Write_Default", typeof(void), typeof(byte[]), typeof(string));
        return Harmony.GetPatchInfo(writer)?.Prefixes.Any(p => p.PatchMethod.DeclaringType == typeof(OnlineSlotWrite)) == true;
    }

    internal void Broadcast(object? game)
    {
        if (game == null || !ReferenceEquals(game, Game) || Get(online, "lobby") is not { } lobby ||
            !Campaign(game, Get(lobby, "gameMode")) || !Finished(game) || Get(Save(game), "denPosition") as string != den ||
            recorded.TryGetValue(game, out _)) return;
        Send(lobby, null);
    }

    private void Send(object lobby, object? except)
    {
        bool host = Get(lobby, "isOwner") is true;
        foreach (var player in Items(Get(lobby, "participants")))
        {
            if (Get(player, "isMe") is true || Get(player, "hasLeft") is true || ReferenceEquals(player, except) ||
                !host && !ReferenceEquals(player, Get(lobby, "owner"))) continue;
            Call(player, "InvokeOnceRPC", sendEnding, Array.Empty<object>());
        }
    }
}
