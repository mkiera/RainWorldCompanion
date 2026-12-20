using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RWCompanion.Mod;

namespace RWCompanion.Patches.RainMeadow;

public sealed class WatcherSavedWarp() : MeadowPatch(18)
{
    protected override void Install(Harmony harmony, Assembly target)
    {
        var meadow = target.GetType("RainMeadow.RainMeadow", true)!;
        var save = AccessTools.DeclaredMethod(meadow, "SaveStateHandler")
            ?? throw new MissingMethodException(meadow.FullName, "SaveStateHandler");
        harmony.Patch(save, transpiler: new HarmonyMethod(typeof(WatcherSavedWarp), nameof(AfterHostSave)));
    }

    private static IEnumerable<CodeInstruction> AfterHostSave(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        int applied = code.FindIndex(i => i.opcode == OpCodes.Stfld && i.operand is FieldInfo { Name: "appliedSaveStateString" });
        if (applied < 0 || !code.Take(applied).Any(i => i.operand is MethodInfo { Name: "ApplyClientSaveState" }))
            throw new InvalidOperationException("Rain Meadow's guest save loading has changed.");
        // Meadow fills in the guest's missing den immediately after applying the host save.
        code.InsertRange(applied + 1, [
            new(OpCodes.Ldarg_1),
            new(OpCodes.Ldarg_2),
            new(OpCodes.Call, AccessTools.Method(typeof(WatcherSavedWarp), nameof(UseSavedWarp)))
        ]);
        return code;
    }

    private static void UseSavedWarp(object progression, object story)
    {
        if (!string.IsNullOrEmpty(GameAccess.Text(story, "myLastDenPos")) || GameAccess.Get(story, "myLastWarp") != null) return;
        var save = GameAccess.Get(progression, "currentSaveState");
        if (GameAccess.EnumValue(GameAccess.Get(save, "saveStateNumber")) == "Watcher" &&
            GameAccess.Get(save, "warpPointTargetAfterWarpPointSave") is { } warp)
            GameAccess.Set(story, "myLastWarp", warp);
    }
}
