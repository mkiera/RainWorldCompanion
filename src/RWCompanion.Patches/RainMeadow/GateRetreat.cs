using System.Collections;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RWCompanion.Mod;

namespace RWCompanion.Patches.RainMeadow;

public sealed class GateRetreat() : MeadowPatch(23)
{
    private static WeakReference? waitingAtGate;

    protected override void Install(Harmony harmony, Assembly target)
    {
        var mark = new HarmonyMethod(typeof(GateRetreat), nameof(MarkTransition));
        harmony.Patch(AccessTools.DeclaredMethod(target.GetType("RainMeadow.StoryRPCs", true),
            "RegionGateOrWarpMeetRequirement"), transpiler: mark);
        harmony.Patch(AccessTools.DeclaredMethod(target.GetType("RainMeadow.RainMeadow", true),
            "Watcher_WarpPoint_Update"), transpiler: mark);
        harmony.Patch(AccessTools.DeclaredMethod(target.GetType("RainMeadow.StoryGameMode", true),
            "LobbyTick"), transpiler: new HarmonyMethod(typeof(GateRetreat), nameof(CheckAvatars)));
    }

    protected override void Cleanup() => waitingAtGate = null;

    // Region gates and Watcher warps share the same transition flag.
    private static IEnumerable<CodeInstruction> MarkTransition(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        var code = instructions.ToList();
        int store = Enumerable.Range(1, code.Count - 1).Single(i =>
            code[i].opcode == OpCodes.Stfld && code[i].operand is FieldInfo { Name: "readyForTransition" } &&
            code[i - 1].opcode == OpCodes.Ldc_I4_1);
        code.InsertRange(store - 1,
        [
            new(OpCodes.Dup),
            new(original.Name == "Watcher_WarpPoint_Update" ? OpCodes.Ldc_I4_0 : OpCodes.Ldc_I4_1),
            CodeInstruction.Call(typeof(GateRetreat), nameof(Mark))
        ]);
        return code;
    }

    private static void Mark(object mode, bool gate) => waitingAtGate = gate ? new WeakReference(mode) : null;

    private static IEnumerable<CodeInstruction> CheckAvatars(IEnumerable<CodeInstruction> instructions, MethodBase original, ILGenerator generator)
    {
        var code = instructions.ToList();
        int clear = code.FindIndex(i => i.opcode == OpCodes.Stfld && i.operand is FieldInfo { Name: "gateRoom" });
        if (clear < 6 || code[clear - 1].opcode != OpCodes.Ldnull || code[clear - 2].opcode != OpCodes.Ldarg_0 ||
            code[clear - 3].opcode != OpCodes.Bne_Un || code[clear - 4].opcode != OpCodes.Ldc_I4_1 ||
            code[clear - 5].operand is not FieldInfo { Name: "readyForTransition" } transition)
            throw new InvalidOperationException("Rain Meadow's transition check has changed.");

        var avatars = original.GetMethodBody()!.LocalVariables.Single(v =>
            v.LocalType.IsGenericType && v.LocalType.GetGenericTypeDefinition() == typeof(IEnumerable<>) &&
            v.LocalType.GetGenericArguments()[0].FullName == "RainMeadow.OnlinePhysicalObject");
        var proceed = generator.DefineLabel();
        code[clear + 1].labels.Add(proceed);
        int all = code.FindIndex(clear, i => i.operand is MethodInfo { Name: "All" });
        if (all < 0 || code[all + 1].opcode != OpCodes.Brfalse)
            throw new InvalidOperationException("Rain Meadow's gate readiness check has changed.");
        code.InsertRange(clear + 1,
        [
            new(OpCodes.Ldarg_0),
            new(OpCodes.Ldloc, (short)avatars.LocalIndex),
            CodeInstruction.Call(typeof(GateRetreat), nameof(Abandoned)),
            new(OpCodes.Brfalse, proceed),
            new(OpCodes.Ldarg_0),
            new(OpCodes.Ldc_I4_0),
            new(OpCodes.Stfld, transition),
            new(OpCodes.Br, code[all + 1].operand)
        ]);
        return code;
    }

    private static bool Abandoned(object mode, IEnumerable avatars)
    {
        if (!ReferenceEquals(waitingAtGate?.Target, mode)) return false;
        foreach (var avatar in avatars)
        {
            var room = GameAccess.Get(GameAccess.Get(avatar, "apo"), "Room");
            if (GameAccess.Get(room, "gate") is false) return true;
        }
        return false;
    }
}
