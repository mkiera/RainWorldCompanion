using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RWCompanion.Mod;

namespace RWCompanion.Patches.RainMeadow;

public sealed class BoxWormLarva() : MeadowPatch(26)
{
    protected override void Install(Harmony harmony, Assembly target)
    {
        var state = target.GetType("RainMeadow.LarvaHolderState", true)!;
        harmony.Patch(AccessTools.DeclaredMethod(state, "ReadTo"),
            transpiler: new HarmonyMethod(typeof(BoxWormLarva), nameof(CheckRelease)));
    }

    private static IEnumerable<CodeInstruction> CheckRelease(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        int write = code.FindLastIndex(i => i.operand is MethodInfo { Name: "set_hasLarva" });
        if (write < 7 || code[write - 1].operand is not FieldInfo { Name: "hasLarva" } ||
            code[write - 4].operand is not FieldInfo { Name: "abstractLarva" } ||
            code[write - 6].operand is not FieldInfo { Name: "apo" } || code[write - 7].opcode != OpCodes.Ldloc_0)
            throw new InvalidOperationException("Rain Meadow's box worm larva update has changed.");

        code.InsertRange(write, [new(OpCodes.Ldarg_1), new(OpCodes.Ldloc_0),
            CodeInstruction.Call(typeof(BoxWormLarva), nameof(KeepUntilReleased))]);
        return code;
    }

    private static bool KeepUntilReleased(bool hasLarva, object holder, object onlineLarva)
    {
        if (hasLarva || GameAccess.Get(onlineLarva, "isMine") is not true ||
            GameAccess.Get(GameAccess.Get(holder, "timeToDislodge"), "isFinished") is not true) return hasLarva;

        var larva = GameAccess.Get(GameAccess.Get(holder, "abstractLarva"), "realizedObject");
        return GameAccess.Get(larva, "edible") is false && GameAccess.Get(larva, "room") is { } room &&
            room == GameAccess.Get(holder, "room");
    }
}
