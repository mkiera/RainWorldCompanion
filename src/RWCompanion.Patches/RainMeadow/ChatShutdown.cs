using System.Collections;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RWCompanion.Mod;

namespace RWCompanion.Patches.RainMeadow;

public sealed class ChatShutdown() : MeadowPatch(39)
{
    protected override void Install(Harmony harmony, Assembly target)
    {
        var menu = target.GetType("RainMeadow.StoryOnlineMenu", true)!;
        harmony.Patch(AccessTools.DeclaredMethod(menu, "ResetChatInput"),
            transpiler: new HarmonyMethod(typeof(ChatShutdown), nameof(GuardLookup)));
    }

    private static IEnumerable<CodeInstruction> GuardLookup(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        int lobby = code.FindIndex(i => i.opcode == OpCodes.Ldsfld &&
            i.operand is FieldInfo { Name: "lobby", DeclaringType.FullName: "RainMeadow.OnlineManager" });
        if (lobby < 0 || lobby + 10 != code.Count ||
            code[lobby + 1].operand is not FieldInfo { Name: "clientSettings" } ||
            code[lobby + 2].opcode != OpCodes.Ldsfld || code[lobby + 2].operand is not FieldInfo { Name: "mePlayer" } ||
            code[lobby + 4].operand is not MethodInfo { Name: "TryGetValue" } ||
            code[lobby + 8].opcode != OpCodes.Stfld || code[lobby + 8].operand is not FieldInfo { Name: "isInteracting" } ||
            code[lobby + 9].opcode != OpCodes.Ret)
            throw new InvalidOperationException("Rain Meadow's chat reset has changed.");

        // The textbox cleanup still runs when a disconnect clears the lobby before the menu closes.
        code.RemoveAt(lobby + 1);
        code.RemoveRange(lobby + 2, 6);
        code.Insert(lobby + 2, CodeInstruction.Call(typeof(ChatShutdown), nameof(ResetInteraction)));
        return code;
    }

    private static void ResetInteraction(object? lobby, object? player)
    {
        if (player != null && GameAccess.Get(lobby, "clientSettings") is IDictionary settings &&
            settings[player] is { } client)
            GameAccess.Set(client, "isInteracting", false);
    }
}
