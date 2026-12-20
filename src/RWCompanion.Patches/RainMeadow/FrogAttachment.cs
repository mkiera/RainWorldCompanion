using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RWCompanion.Mod;

namespace RWCompanion.Patches.RainMeadow;

public sealed class FrogAttachment() : MeadowPatch(13)
{
    protected override void Install(Harmony harmony, Assembly target)
    {
        var grasp = target.GetType("RainMeadow.GraspRef", true)!;
        harmony.Patch(AccessTools.DeclaredMethod(grasp, "MakeGrasp"),
            transpiler: new HarmonyMethod(typeof(FrogAttachment), nameof(ObserveGrab)));
    }

    private static IEnumerable<CodeInstruction> ObserveGrab(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        int grab = code.FindIndex(i => i.operand is MethodInfo { Name: "Grab", DeclaringType.Name: "Creature" });
        if (grab < 0 || grab + 1 >= code.Count || code[grab + 1].opcode != OpCodes.Pop)
            throw new InvalidOperationException("Rain Meadow's replicated grab has changed.");

        var game = ((MethodInfo)code[grab].operand).DeclaringType!.Assembly;
        code[grab + 1].opcode = OpCodes.Ldarg_1;
        code.InsertRange(grab + 2,
        [
            new CodeInstruction(OpCodes.Isinst, game.GetType("Watcher.Frog", true)),
            new CodeInstruction(OpCodes.Ldarg_2),
            new CodeInstruction(OpCodes.Isinst, game.GetType("Player", true)),
            CodeInstruction.Call(typeof(FrogAttachment), nameof(Attach))
        ]);
        return code;
    }

    private static void Attach(bool grabbed, object? frog, object? player)
    {
        if (!grabbed || frog == null || player == null || GameAccess.Get(frog, "room") == null
            || GameAccess.Get(frog, "FrogState") is not { } state
            || GameAccess.Get(GameAccess.Get(player, "abstractCreature"), "ID") is not { } id) return;

        // A replicated grab skips Frog.Attach. Calling Attach here would also take food a second time.
        GameAccess.Set(frog, "currentTargetFood", GameAccess.Get(player, "CurrentFood"));
        GameAccess.Set(frog, "throwLatch", false);
        GameAccess.Set(frog, "throwLatchGracePeriod", 0);
        GameAccess.Set(frog, "timeAttached", 0);
        GameAccess.Set(state, "creatureAttachedTo", id);
        GameAccess.Call(frog, "setCollisions", false);
        GameAccess.Call(frog, "MakeUmbilical");
        if (GameAccess.Get(frog, "graphicsModule") is { } graphics && graphics.GetType().FullName == "Watcher.FrogGraphics")
            GameAccess.Call(graphics, "ChangeOverlap", true);
    }
}
