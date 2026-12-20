using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using static RWCompanion.Mod.GameAccess;

namespace RWCompanion.Patches.RainMeadow;

public sealed class ArenaPreferences() : MeadowPatch(21)
{
    private static Type online = null!, meadow = null!, setupType = null!, arenaType = null!;
    private static WeakReference? creatorLobby;
    private static ConditionalWeakTable<object, object> personal = new();
    private static WeakReference? countdownArena;
    private static int countdown;
    private static int refreshing;

    protected override void Install(Harmony harmony, Assembly target)
    {
        const string ui = "UI.Components.";
        const string settings = ui + "OnlineArenaSettingsInferface";
        const string config = ui + "Configurables.OnlineSettingUIconfig";
        const string teams = ui + "OnlineTeamBattleSettingsInterface";
        const string challenge = ui + "OnlineArenaChallengeSettingsInterface";
        const string playlist = ui + "ArenaLevelSelector+PlaylistHolder";
        Type TypeOf(string name) => target.GetType("RainMeadow." + name, true)!;
        HarmonyMethod? Hook(string? name) => name == null ? null : new HarmonyMethod(typeof(ArenaPreferences), name);
        void Patch(string type, string method, string? before = null, string? after = null, string? edit = null,
            string? final = null)
        {
            var t = TypeOf(type);
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public |
                                       BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            var original = method == ".ctor" ? (MethodBase)t.GetConstructors(flags).Single(c => !c.IsStatic)
                : t.GetMethods(flags).Single(m => m.Name == method);
            harmony.Patch(original, Hook(before), Hook(after), Hook(edit), Hook(final), null);
        }

        online = TypeOf("OnlineManager");
        meadow = TypeOf("RainMeadow");
        setupType = TypeOf("ArenaOnlineSetup");
        arenaType = TypeOf("ArenaOnlineGameMode");
        Patch("Lobby", ".ctor", after: nameof(RememberCreator));
        Patch("UI.ArenaOnlineLobbyMenu", "ShutDownProcess", edit: nameof(GuardOwnerSave));
        foreach (string page in new[] { ui + "OnlineArenaBaseGameModeTab", challenge, teams })
            Patch(page, "OnShutdown", nameof(SaveAll));
        Patch("ArenaOnlineSetup", "SaveNonSessionToFile", nameof(SavePersonalSetup));
        Patch(settings, "CallForSync", nameof(BeginRefresh), edit: nameof(WriteTimer), final: nameof(EndRefresh));
        Patch(settings, "SetChecked", nameof(BeforeCheck), nameof(SaveChoice));
        Patch(settings, "SetSelected", after: nameof(SaveChoice));
        Patch(ui + "ArenaLevelSelector+PlaylistSelector", "LevelItemClicked", nameof(BeforePlaylist), nameof(AfterPlaylist));
        Patch(playlist, "LevelItemClicked", nameof(BeforePlaylist), nameof(AfterPlaylist));
        Patch(playlist, "RemovePlaylistLevelItem", nameof(BeforePlaylist), nameof(AfterPlaylist));
        Patch(ui + "ArenaLevelSelector", "LoadNewPlaylist", after: nameof(SaveImportedPlaylist));
        Patch(playlist + "+<>c__DisplayClass17_0", "<.ctor>b__1", after: nameof(SaveShuffle));

        Patch(ui + "OnlineSlugcatSettingsBase", "CallForSync", edit: nameof(SyncClientOnly));
        Patch(config, "Update", nameof(BeginRefresh), final: nameof(EndRefresh));
        Patch(config, "<.ctor>b__9_0", nameof(AllowEdit), nameof(SaveEdit));
        var enumList = TypeOf(ui + "Configurables.OnlineSettingEnumList");
        var init = enumList.GetMethods(AccessTools.allDeclared).Single(m => m.Name == "InitWithNewList"
            && m.GetParameters().FirstOrDefault()?.ParameterType.GetGenericArguments().FirstOrDefault()?.Name == "ListItem");
        harmony.Patch(init, Hook(nameof(BeginRefresh)), transpiler: Hook(nameof(InitEnum)), finalizer: Hook(nameof(EndRefresh)));
        Patch(teams, "ColorPicker_OnValueChangedEvent", nameof(BeforeTeam), nameof(AfterTeam));
        Patch(teams, "NameTextBox_OnValueUpdated", nameof(BeforeTeam), nameof(AfterTeam));
        Patch(teams + "+<>c__DisplayClass31_0", "<.ctor>b__0", edit: nameof(TeamLerp));
        Patch(challenge + "+<>c__DisplayClass21_0", "<.ctor>b__0", edit: nameof(ChallengeId));
        Patch(ui + "DrownInterface", ".ctor", edit: nameof(UnbindStoreKey));
        Patch(ui + "DrownInterface", "SyncTextBox", edit: nameof(QuietText));

        Patch(settings, ".ctor", edit: nameof(ReadTimer));
        Patch(settings, "Update", nameof(ObserveTimer));
        Patch(settings, "<.ctor>b__9_1", edit: nameof(WriteTimer));
        Patch("ArenaOnlineGameMode", "ResetGameTimer", edit: nameof(ReadTimer));
        Patch("ExternalArenaGameMode", "ResetGameTimer", edit: nameof(ReadTimer));
        foreach (string mode in new[] { "ExternalArenaGameMode", "FFA", "Arena.ArenaOnlineGameModes.TeamBattle.TeamBattleMode" })
            Patch(mode, "SetTimer", edit: nameof(ReadTimer));
    }

    protected override void Cleanup()
    {
        creatorLobby = countdownArena = null;
        personal = new();
        refreshing = 0;
    }

    private static object? Lobby => Get(online, "lobby");
    private static object? Arena => Get(Lobby, "gameMode");
    private static bool Owner => Get(Lobby, "isOwner") is true;
    private static bool SaveAll() => CreatedHere(Owner);
    private static bool CreatedHere(bool isOwner) => isOwner && ReferenceEquals(creatorLobby?.Target, Lobby);
    private static bool NewHost => Owner && !SaveAll();
    private static void RememberCreator(object __instance, object __1) =>
        creatorLobby = Get(__1, "isMe") is true ? new WeakReference(__instance) : null;

    private static void BeginRefresh() => refreshing++;
    private static void EndRefresh() => refreshing--;

    private static void Save(string option, object? current, object changed)
    {
        if (refreshing == 0 && Owner && !Equals(current, changed))
            Set(Get(Get(meadow, "rainMeadowOptions"), option)!, "Value", changed);
    }

    // After a handoff the on-screen setup belongs to the lobby. Start edits from the saved personal setup.
    private static object? PersonalGame(object? control)
    {
        if (!NewHost || Get(control, "GetArenaSetup") is not { } setup || !setupType.IsInstanceOfType(setup))
            return null;
        var copy = personal.GetValue(setup, s =>
            Activator.CreateInstance(setupType.BaseType!, AccessTools.Field(setupType, "manager").GetValue(s))!);
        return Call(copy, "GetOrInitiateGameTypeSetup", Get(setup, "currentGameType"));
    }

    private static bool SavePersonalSetup(object __instance)
    {
        if (!personal.TryGetValue(__instance, out var copy)) return true;
        var session = Get(__instance, "gametypeSetups");
        var current = Get(__instance, "currentGameType");
        try
        {
            Set(__instance, "gametypeSetups", Get(copy, "gametypeSetups"));
            Set(__instance, "currentGameType", Get(copy, "currentGameType"));
            Call(__instance, "SaveToFile");
        }
        finally
        {
            Set(__instance, "currentGameType", current);
            Set(__instance, "gametypeSetups", session);
        }
        return false;
    }

    private static void BeforeCheck(object __0, bool __1)
    {
        if (refreshing != 0 || !Owner) return;
        (string field, string option) = Get(__0, "IDString") switch
        {
            "OVERSEER" => ("enableOverseer", "EnableOverseer"),
            "ITEMSTEAL" => ("itemSteal", "ArenaItemSteal"),
            "MIDGAMEJOIN" => ("allowJoiningMidRound", "ArenaAllowMidJoin"),
            "ENABLEBOMBS" => ("enableBombs", "EnableBombs"),
            "ENABLEBEES" => ("enableBees", "EnableBees"),
            "PIGGY" => ("piggyBack", "EnablePiggyBack"),
            "CORPSEGRAB" => ("enableCorpseGrab", "EnableCorpseGrab"),
            _ => ("", "")
        };
        if (field.Length > 0) Save(option, Get(Arena, field), __1);
    }

    private static void SaveChoice(object __instance, object __0)
    {
        if (refreshing != 0) return;
        string? field = Get(__0, "IDString") switch
        {
            "SPEARSHIT" => "spearsHitPlayers",
            "EVILAI" => "evilAI",
            "ROOMREPEAT" => "levelRepeats",
            "SESSIONLENGTH" => "sessionTimeLengthIndex",
            "WILDLIFE" => "wildLifeSetting",
            _ => null
        };
        if (field != null && PersonalGame(__instance) is { } game)
            Set(game, field, Get(Get(__instance, "GetGameTypeSetup"), field));
    }

    private static object? Selector(object control) => Get(control, "MyLevelSelector");

    private static void SaveImportedPlaylist(object __instance, List<string> __0, bool __1)
    {
        // Each guest refresh passes the lobby's own list. A clipboard import passes a separate list.
        if (__1 && !ReferenceEquals(__0, Get(Arena, "playList")) && PersonalGame(__instance) is { } game)
            Set(game, "playList", new List<string>(__0));
    }

    private static void BeforePlaylist(object __instance, out string[]? __state) =>
        __state = NewHost ? (Get(Selector(__instance), "SelectedPlayList") as List<string>)?.ToArray() : null;

    private static void AfterPlaylist(object __instance, string[]? __state)
    {
        if (__state == null) return;
        var selector = Selector(__instance);
        if (Get(selector, "SelectedPlayList") is List<string> list && !list.SequenceEqual(__state)
            && PersonalGame(selector) is { } game)
            Set(game, "playList", new List<string>(list));
    }

    private static void SaveShuffle(object __instance)
    {
        var holder = Get(__instance, "<>4__this")!;
        if (PersonalGame(Selector(holder)) is { } game)
            Set(game, "shufflePlaylist", Get(holder, "ShuffleStatus"));
    }

    private static bool AllowEdit(object __instance) =>
        refreshing == 0 && (Get(__instance, "isClient") is true || Owner);

    private static void SaveEdit(object __instance, bool __runOriginal)
    {
        if (__runOriginal && NewHost) Call(__instance, "SaveOption", false);
    }

    private static void SyncOption(object option)
    {
        if (Get(option, "isClient") is true || SaveAll()) Call(option, "SyncValueToAttribute");
    }

    private static string InitialValue(string original, object control) =>
        Get(control, "isClient") is true || SaveAll() ? original :
            Get(Get(control, "data"), "AttributeValue")?.ToString() ?? original;

    private static object? TeamValue(object control, int index, MethodBase method) =>
        (Get(Get(control, "teamBattleMode"), method.Name.StartsWith("Color") ? "teamColors" : "teamNames") as IDictionary)?[index];

    private static void BeforeTeam(object __instance, int __0, MethodBase __originalMethod, out object? __state) =>
        __state = TeamValue(__instance, __0, __originalMethod);

    private static void AfterTeam(object __instance, int __0, MethodBase __originalMethod, object? __state)
    {
        if (__0 is < 0 or > 3 || TeamValue(__instance, __0, __originalMethod) is not { } value) return;
        string team = __0 switch { 0 => "Martyr", 1 => "Outlaws", 2 => "DragonSlayers", _ => "Chieftain" };
        Save(team + (value is string ? "TeamName" : "TeamColor"), __state, value);
    }

    private static void ChangeLerp(object mode, float value)
    {
        Save("TeamColorLerp", Get(mode, "lerp"), value);
        Set(mode, "lerp", value);
    }

    private static void ChangeChallenge(object mode, int value)
    {
        Save("ChallengeID", Get(mode, "challengeID"), value);
        Set(mode, "challengeID", value);
    }

    private static object CopyKey(object key)
    {
        var ctor = key.GetType().GetConstructors().Single(c =>
            c.GetParameters().Length == 2 && c.GetParameters()[1].ParameterType.Name == "ConfigurableInfo");
        var copy = ctor.Invoke([Get(key, "Value"), null]);
        Set(copy, "OI", Get(meadow, "rainMeadowOptions"));
        return copy;
    }

    private static void RefreshText(object box, int value)
    {
        if (Get(box, "valueInt") is int current && current == value) return;
        Call(box, "ForceValue", value.ToString(CultureInfo.InvariantCulture));
        Call(box, "Change");
    }

    // setupTime doubles as the running clock. Remember it in the lobby without adding network fields.
    private static void ObserveTimer()
    {
        if (Arena is { } arena && !Owner && Get(arena, "isInGame") is false)
            RememberTime(arena, (int)Get(arena, "setupTime")!);
    }

    private static void RememberTime(object arena, int value)
    {
        if (!ReferenceEquals(countdownArena?.Target, arena)) countdownArena = new WeakReference(arena);
        countdown = value;
    }

    private static int LobbyTime(int fallback)
    {
        if (Arena is not { } arena || !arenaType.IsInstanceOfType(arena)) return fallback;
        if (ReferenceEquals(countdownArena?.Target, arena)) return countdown;
        return Get(arena, "isInGame") is true ? fallback : (int)Get(arena, "setupTime")!;
    }

    private static void EditTime(object arena, int value)
    {
        if (!Owner) return;
        Save("ArenaCountDownTimer", Get(arena, "setupTime"), value);
        RememberTime(arena, value);
        Set(arena, "setupTime", value);
    }

    private static CodeInstruction Invoke(string name) => new(OpCodes.Call, AccessTools.Method(typeof(ArenaPreferences), name));

    private static IEnumerable<CodeInstruction> Replace(IEnumerable<CodeInstruction> instructions, string member, string callback)
    {
        var code = instructions.ToList();
        var site = code.Single(i => (i.opcode == OpCodes.Stfld || i.opcode == OpCodes.Callvirt)
            && i.operand is MemberInfo m && m.Name == member);
        site.opcode = OpCodes.Call;
        site.operand = Invoke(callback).operand;
        return code;
    }

    private static IEnumerable<CodeInstruction> GuardOwnerSave(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        var owner = code.Single(i => i.operand is MethodInfo { Name: "get_isOwner" });
        code.Insert(code.IndexOf(owner) + 1, Invoke(nameof(CreatedHere)));
        return code;
    }

    private static IEnumerable<CodeInstruction> InitEnum(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        var init = code.Single(i => i.operand is MethodInfo { Name: "_Initialize" });
        code.InsertRange(code.IndexOf(init), [new CodeInstruction(OpCodes.Ldarg_0), Invoke(nameof(InitialValue))]);
        return code;
    }

    private static IEnumerable<CodeInstruction> UnbindStoreKey(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        var key = code.Single(i => i.operand is FieldInfo { Name: "DrownStoreKey" });
        code.InsertRange(code.IndexOf(key) + 1, [Invoke(nameof(CopyKey)), new CodeInstruction(OpCodes.Castclass, ((FieldInfo)key.operand).FieldType)]);
        return code;
    }

    private static IEnumerable<CodeInstruction> ReadTimer(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        int key = code.IndexOf(code.Single(i => i.operand is FieldInfo { Name: "ArenaCountDownTimer" }));
        if (code[key + 1].operand is not MethodInfo { Name: "get_Value", ReturnType.Name: "Int32" })
            throw new InvalidOperationException("Arena countdown getter changed.");
        code.Insert(key + 2, Invoke(nameof(LobbyTime)));
        return code;
    }

    private static IEnumerable<CodeInstruction> SyncClientOnly(IEnumerable<CodeInstruction> instructions) =>
        Replace(instructions, "SyncValueToAttribute", nameof(SyncOption));
    private static IEnumerable<CodeInstruction> TeamLerp(IEnumerable<CodeInstruction> instructions) =>
        Replace(instructions, "lerp", nameof(ChangeLerp));
    private static IEnumerable<CodeInstruction> ChallengeId(IEnumerable<CodeInstruction> instructions) =>
        Replace(instructions, "challengeID", nameof(ChangeChallenge));
    private static IEnumerable<CodeInstruction> QuietText(IEnumerable<CodeInstruction> instructions) =>
        Replace(instructions, "set_valueInt", nameof(RefreshText));
    private static IEnumerable<CodeInstruction> WriteTimer(IEnumerable<CodeInstruction> instructions) =>
        Replace(instructions, "setupTime", nameof(EditTime));
}
