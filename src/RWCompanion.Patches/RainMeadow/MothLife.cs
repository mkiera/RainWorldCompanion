using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace RWCompanion.Patches.RainMeadow;

public sealed class MothLife() : MeadowPatch(27)
{
    protected override void Install(Harmony harmony, Assembly target)
    {
        var state = target.GetType("RainMeadow.MothStateState", true)!;
        var creature = target.GetType("RainMeadow.OnlineCreature", true)!;
        harmony.Patch(AccessTools.Constructor(state, [creature]),
            transpiler: new HarmonyMethod(typeof(MothLife), nameof(CaptureLife)));
    }

    private static IEnumerable<CodeInstruction> CaptureLife(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        var code = instructions.ToList();
        if (code.Count < 4 || code[0].opcode != OpCodes.Ldarg_0 || code[1].opcode != OpCodes.Call ||
            code[1].operand is not ConstructorInfo { DeclaringType.Name: "CreatureStateState" } empty ||
            empty.GetParameters().Length != 0 || code[2].opcode != OpCodes.Ldarg_1)
            throw new InvalidOperationException("Rain Meadow's moth state constructor has changed.");

        var creature = empty.DeclaringType.Assembly.GetType("RainMeadow.OnlineCreature", true)!;
        var capture = AccessTools.Constructor(empty.DeclaringType, [creature]);
        var remote = generator.DefineLabel();
        var next = generator.DefineLabel();
        code[0].labels.Add(remote);
        code[2].labels.Add(next);
        code.InsertRange(0,
        [
            new(OpCodes.Ldarg_1),
            new(OpCodes.Callvirt, AccessTools.PropertyGetter(creature, "isMine")),
            new(OpCodes.Brfalse, remote),
            new(OpCodes.Ldarg_0),
            new(OpCodes.Ldarg_1),
            new(OpCodes.Call, capture),
            new(OpCodes.Br, next)
        ]);
        return code;
    }
}
