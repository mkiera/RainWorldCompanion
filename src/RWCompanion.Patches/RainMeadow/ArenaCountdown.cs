using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using static RWCompanion.Mod.GameAccess;

namespace RWCompanion.Patches.RainMeadow;

public sealed class ArenaCountdown() : MeadowPatch(37)
{
    private const string Choices = "onlineArenaSettingsInterfaceMultiChoice";
    private const string Key = "RoundCountdown";
    private static Type online = null!;
    private static WeakReference? rememberedLobby;
    private static int seconds;

    protected override void Install(Harmony harmony, Assembly target)
    {
        Type TypeOf(string name) => target.GetType("RainMeadow." + name, true)!;
        static MethodInfo Method(Type type, string name) => type.GetMethod(name, AccessTools.allDeclared)
            ?? throw new MissingMethodException(type.FullName, name);
        static HarmonyMethod Hook(string name) => new(typeof(ArenaCountdown), name);
        online = TypeOf("OnlineManager");
        var state = TypeOf("ArenaLobbyData+State");
        var write = Method(TypeOf("ArenaLobbyData"), "MakeState");
        harmony.Patch(write, postfix: Hook(nameof(Send)));
        harmony.Patch(Method(state, "ReadTo"), postfix: Hook(nameof(Receive)));

        var settings = TypeOf("UI.Components.OnlineArenaSettingsInferface");
        harmony.Patch(Method(settings, "CallForSync"), postfix: Hook(nameof(Edited)));
        harmony.Patch(Method(settings, "<.ctor>b__9_1"), postfix: Hook(nameof(Edited)));
        var read = Hook(nameof(ReadTimer));
        read.priority = Priority.Last;
        harmony.Patch(settings.GetConstructors(AccessTools.allDeclared).Single(c => !c.IsStatic), transpiler: read);
        harmony.Patch(Method(TypeOf("ArenaOnlineGameMode"), "ResetGameTimer"), transpiler: read);
        harmony.Patch(Method(TypeOf("ExternalArenaGameMode"), "ResetGameTimer"), transpiler: read);
        foreach (string mode in new[] { "ExternalArenaGameMode", "FFA", "Arena.ArenaOnlineGameModes.TeamBattle.TeamBattleMode" })
            harmony.Patch(Method(TypeOf(mode), "SetTimer"), transpiler: read);
    }

    protected override void Cleanup() => rememberedLobby = null;

    private static void Remember(object lobby, int value)
    {
        if (!ReferenceEquals(rememberedLobby?.Target, lobby)) rememberedLobby = new WeakReference(lobby);
        seconds = value;
    }

    private static void Edited()
    {
        var lobby = Get(online, "lobby");
        if (lobby != null && Get(lobby, "isOwner") is true && Get(Get(lobby, "gameMode"), "setupTime") is int value)
            Remember(lobby, value);
    }

    private static void Send(object __result, object __0)
    {
        if (!ReferenceEquals(__0, Get(online, "lobby")) || Get(__0, "isOwner") is not true
            || Get(__result, Choices) is not Dictionary<string, int> choices) return;
        if (!ReferenceEquals(rememberedLobby?.Target, __0))
        {
            if (Get(__result, "isInGame") is not false || Get(__result, "arenaSetupTime") is not int value) return;
            Remember(__0, value);
        }
        // Meadow serializes a byte count and copies this dictionary before sending it.
        if (choices.Count < byte.MaxValue || choices.ContainsKey(Key)) choices[Key] = seconds;
    }

    private static void Receive(object __instance, object __1)
    {
        if (!ReferenceEquals(__1, Get(online, "lobby")) || Get(__1, "isOwner") is not false) return;
        // A stock host may relay an old key after choosing a different time in the lobby.
        if (Get(__instance, Choices) is Dictionary<string, int> choices && choices.TryGetValue(Key, out int value)
            && value >= 0 && (Get(__instance, "isInGame") is true || Equals(Get(__instance, "arenaSetupTime"), value)))
            Remember(__1, value);
        else rememberedLobby = null;
    }

    private static int AfterHandoff(int fallback)
    {
        var lobby = Get(online, "lobby");
        return lobby != null && ReferenceEquals(rememberedLobby?.Target, lobby) && Get(lobby, "isOwner") is true
            ? seconds : fallback;
    }

    private static IEnumerable<CodeInstruction> ReadTimer(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        int key = code.IndexOf(code.Single(i => i.operand is FieldInfo { Name: "ArenaCountDownTimer" }));
        if (code[key + 1].operand is not MethodInfo { Name: "get_Value", ReturnType.Name: "Int32" })
            throw new InvalidOperationException("Arena countdown getter changed.");
        int next = key + 2;
        if (code[next].operand is MethodInfo { DeclaringType: { } type, Name: "LobbyTime" } && type == typeof(ArenaPreferences))
            next++;
        code.Insert(next, new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(ArenaCountdown), nameof(AfterHandoff))));
        return code;
    }
}
