using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RWCompanion.Mod;

namespace RWCompanion.Patches.RainMeadow;

public sealed class CarriedShortcut() : MeadowPatch(8)
{
    protected override void Install(Harmony harmony, Assembly target)
    {
        var type = target.GetType("RainMeadow.OnlinePhysicalObject", true)!;
        var join = type.GetMethod("JoinImpl", BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly,
            null, [target.GetType("RainMeadow.OnlineResource", true)!, target.GetType("RainMeadow.OnlineEntity+EntityState", true)!], null)
            ?? throw new MissingMethodException(type.FullName, "JoinImpl");
        harmony.Patch(join, transpiler: new HarmonyMethod(typeof(CarriedShortcut), nameof(ReleaseRiders)));
    }

    private static IEnumerable<CodeInstruction> ReleaseRiders(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        var code = instructions.ToList();
        // Only the tile entry checks room eligibility after removing the carrier from shortcuts.
        var call = Enumerable.Range(2, code.Count - 9).Single(i =>
            code[i].operand is MethodInfo { Name: "RemoveFromShortcuts", DeclaringType.FullName: "RainMeadow.Extensions" }
            && code[i - 2].opcode == OpCodes.Ldloc_S && code[i - 1].opcode == OpCodes.Ldnull
            && code[i + 1].opcode == OpCodes.Pop && code[i + 7].operand is MethodInfo { Name: "AllowedToExistInRoom" });
        var creature = ((MethodInfo)code[call].operand).GetParameters()[0].ParameterType;
        var getFlag = AccessTools.PropertyGetter(creature, "inShortcut");
        var getAbstract = AccessTools.PropertyGetter(creature, "abstractCreature");
        var connected = AccessTools.Method(getAbstract.ReturnType, "GetAllConnectedObjects", Type.EmptyTypes);
        var clear = AccessTools.DeclaredMethod(typeof(CarriedShortcut), nameof(ClearFlags)).MakeGenericMethod(creature);
        var resume = generator.DefineLabel();
        code[call + 2].labels.Add(resume);
        code[call + 1] = new CodeInstruction(OpCodes.Brfalse, resume);
        code.InsertRange(call + 2, [
            code[call - 2].Clone(), new(OpCodes.Callvirt, getAbstract), new(OpCodes.Callvirt, connected), new(OpCodes.Call, clear)
        ]);
        // RemoveFromShortcuts also returns true when the creature was never in a shortcut.
        code.InsertRange(call - 2, [
            code[call - 2].Clone(), new(OpCodes.Callvirt, getFlag), new(OpCodes.Brfalse, resume)
        ]);
        return code;
    }

    private static void ClearFlags<TCreature>(IEnumerable<object> connected) where TCreature : class
    {
        foreach (var item in connected)
            if (GameAccess.Get(item, "realizedObject") is TCreature creature)
                GameAccess.Set(creature, "inShortcut", false);
    }
}
