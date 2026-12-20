using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace RWCompanion.Patches.RainMeadow;

public sealed class RemoteDestination() : MeadowPatch(9)
{
    protected override void Install(Harmony harmony, Assembly target)
    {
        var type = target.GetType("RainMeadow.AbstractCreatureState", true)!;
        var read = AccessTools.DeclaredMethod(type, "ReadTo", [target.GetType("RainMeadow.OnlineEntity", true)!])
            ?? throw new MissingMethodException(type.FullName, "ReadTo");
        harmony.Patch(read, transpiler: new HarmonyMethod(typeof(RemoteDestination), nameof(CheckWorld)));
    }

    private static IEnumerable<CodeInstruction> CheckWorld(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        var code = instructions.ToList();
        var set = code.FindIndex(i => i.operand is MethodInfo { Name: "SetDestinationNoPathing", DeclaringType.FullName: "AbstractCreatureAI" });
        var ai = code.Single(i => i.operand is FieldInfo { Name: "abstractAI", DeclaringType.FullName: "AbstractCreature" });
        if (set < 4 || code[set - 4].opcode != OpCodes.Ldloc_1 || code[set - 3].opcode != OpCodes.Ldarg_0
            || code[set - 2].operand is not FieldInfo { Name: "destination" } destination || code[set - 1].opcode != OpCodes.Ldc_I4_1
            || code[set + 1].opcode != OpCodes.Ldloc_0 || code[code.IndexOf(ai) - 1].opcode != OpCodes.Ldloc_0)
            throw new InvalidOperationException("Rain Meadow's destination update has changed.");

        var abstractAi = (FieldInfo)ai.operand;
        var world = AccessTools.Field(abstractAi.DeclaringType, "world");
        var rooms = AccessTools.Field(world.FieldType, "abstractRooms");
        var lookup = AccessTools.Method(world.FieldType, "GetAbstractRoom", [destination.FieldType]);
        var realAi = AccessTools.Field(abstractAi.FieldType, "RealAI");
        var path = AccessTools.PropertyGetter(realAi.FieldType, "pathFinder");
        var pathWorld = AccessTools.Field(path.ReturnType, "world");
        var skip = generator.DefineLabel();
        var apply = generator.DefineLabel();
        code[set + 1].labels.Add(skip);

        // Both changed room and changed node branches must pass the same world checks.
        var start = new CodeInstruction(OpCodes.Ldloc_0).MoveLabelsFrom(code[set - 4]);
        code[set - 4].labels.Add(apply);
        code.InsertRange(set - 4, [
            start, new(OpCodes.Ldfld, world), new(OpCodes.Brfalse, skip),
            new(OpCodes.Ldloc_0), new(OpCodes.Ldfld, world), new(OpCodes.Ldfld, rooms), new(OpCodes.Brfalse, skip),
            new(OpCodes.Ldloc_0), new(OpCodes.Ldfld, world), new(OpCodes.Ldarg_0), new(OpCodes.Ldfld, destination),
            new(OpCodes.Callvirt, lookup), new(OpCodes.Brfalse, skip),
            new(OpCodes.Ldloc_1), new(OpCodes.Ldfld, realAi), new(OpCodes.Brfalse, apply),
            new(OpCodes.Ldloc_1), new(OpCodes.Ldfld, realAi), new(OpCodes.Callvirt, path), new(OpCodes.Brfalse, apply),
            new(OpCodes.Ldloc_1), new(OpCodes.Ldfld, realAi), new(OpCodes.Callvirt, path), new(OpCodes.Ldfld, pathWorld),
            new(OpCodes.Ldloc_0), new(OpCodes.Ldfld, world), new(OpCodes.Bne_Un, skip)
        ]);
        return code;
    }
}
