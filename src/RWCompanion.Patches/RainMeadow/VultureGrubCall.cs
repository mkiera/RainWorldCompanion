using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace RWCompanion.Patches.RainMeadow;

public sealed class VultureGrubCall() : MeadowPatch(15)
{
    protected override void Install(Harmony harmony, Assembly target)
    {
        var meadow = target.GetType("RainMeadow.RainMeadow", true)!;
        harmony.Patch(AccessTools.DeclaredMethod(meadow, "VultureGrub_AttemptCallVulture"),
            transpiler: new HarmonyMethod(typeof(VultureGrubCall), nameof(RequireOwner)));
    }

    private static IEnumerable<CodeInstruction> RequireOwner(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        var code = instructions.ToList();
        int mine = code.FindIndex(i => i.operand is MethodInfo { Name: "get_isMine" });
        if (mine < 3 || mine + 1 >= code.Count || code[mine - 3].operand is not MethodInfo { Name: "GetOnlineObject" }
            || code[mine - 2].opcode != OpCodes.Brfalse || code[mine + 1].opcode != OpCodes.Brfalse
            || !code.Any(i => i.labels.Contains((Label)code[mine - 2].operand) && i.labels.Contains((Label)code[mine + 1].operand))
            || code.Last().opcode != OpCodes.Ret)
            throw new InvalidOperationException("Rain Meadow's vulture call ownership check has changed.");

        // Only the non-owner skips the call. Offline and untracked grubs still need the original method.
        var end = generator.DefineLabel();
        code.Last().labels.Add(end);
        code[mine + 1].operand = end;
        return code;
    }
}
