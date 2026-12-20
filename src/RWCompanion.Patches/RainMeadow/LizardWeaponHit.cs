using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace RWCompanion.Patches.RainMeadow;

public sealed class LizardWeaponHit() : MeadowPatch(25)
{
    protected override void Install(Harmony harmony, Assembly target)
    {
        var meadow = target.GetType("RainMeadow.RainMeadow", true)!;
        harmony.Patch(AccessTools.DeclaredMethod(meadow, "Lizard_Violence"),
            transpiler: new HarmonyMethod(typeof(LizardWeaponHit), nameof(SkipSecondHit)));
    }

    private static IEnumerable<CodeInstruction> SkipSecondHit(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        int pending = code.FindIndex(i => i.operand is MethodInfo { Name: "get_isPending" });
        int weaponSource = code.FindIndex(i => i.operand is FieldInfo { Name: "sourceObject", DeclaringType.Name: "Explosion" });
        if (pending < 0 || pending + 6 >= code.Count || code[pending + 1].opcode != OpCodes.Brfalse ||
            code[pending + 2].opcode != OpCodes.Ldloc_0 || code[pending + 3].operand is not FieldInfo { Name: "owner" } ||
            code[pending + 4].operand is not FieldInfo { Name: "isMe" } || code[pending + 5].opcode != OpCodes.Brtrue ||
            weaponSource < 0 || weaponSource >= pending || code[weaponSource + 1].opcode != OpCodes.Stloc_3 ||
            code[weaponSource].operand is not FieldInfo { FieldType.Name: "PhysicalObject" } source)
            throw new InvalidOperationException("Rain Meadow's lizard hit handling has changed.");

        // Meadow already forwarded this weapon collision to the lizard's owner. Keep the local impact.
        int original = code.FindLastIndex(i => i.opcode == OpCodes.Ldarg_1);
        if (original <= pending || code[original - 1].opcode != OpCodes.Ret || code[original].labels.Count == 0)
            throw new InvalidOperationException("Rain Meadow's lizard damage callback has changed.");
        code.InsertRange(pending + 6,
        [
            new(OpCodes.Ldloc_3),
            new(OpCodes.Isinst, source.FieldType.Assembly.GetType("Weapon", true)),
            new(OpCodes.Brtrue, code[original].labels[0])
        ]);
        return code;
    }
}
