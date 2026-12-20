using System.Collections;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using static RWCompanion.Mod.GameAccess;

namespace RWCompanion.Patches.RainMeadow;

public sealed class RoomReattachment() : MeadowPatch(44)
{
    protected override void Install(Harmony harmony, Assembly target)
    {
        var meadow = target.GetType("RainMeadow.RainMeadow", true)!;
        harmony.Patch(AccessTools.DeclaredMethod(meadow, "RoomOnAddObject"),
            transpiler: new HarmonyMethod(typeof(RoomReattachment), nameof(CheckLists)));
    }

    private static IEnumerable<CodeInstruction> CheckLists(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        var code = instructions.ToList();
        var check = code.FindIndex(c => c.operand is MethodInfo { Name: "NeedsGraphicsAttach" });
        if (check < 2 || check + 2 >= code.Count || code[check - 2].opcode != OpCodes.Ldarg_2
            || code[check - 1].opcode != OpCodes.Ldarg_3
            || (code[check + 1].opcode != OpCodes.Brfalse && code[check + 1].opcode != OpCodes.Brfalse_S))
            throw new InvalidOperationException("Meadow's room graphics check has changed.");

        var attach = generator.DefineLabel();
        code[check + 2].labels.Add(attach);
        code.InsertRange(check + 2, [
            new(OpCodes.Ldarg_2), new(OpCodes.Ldarg_3),
            new(OpCodes.Call, AccessTools.DeclaredMethod(typeof(RoomReattachment), nameof(PrepareAttachment))),
            new(OpCodes.Brtrue, attach), new(OpCodes.Ret)
        ]);
        return code;
    }

    private static bool PrepareAttachment(object room, object item)
    {
        // Cells draw themselves, so they can already be visible with no graphics module.
        if (Get(item, "graphicsModule") == null && Get(room, "drawableObjects") is IList drawables && drawables.Contains(item))
            return false;

        // Meadow removes only the update entry before adding the object to its collision layer again.
        foreach (var layer in Items(Get(room, "physicalObjects")).OfType<IList>())
            layer.Remove(item);
        return true;
    }
}
