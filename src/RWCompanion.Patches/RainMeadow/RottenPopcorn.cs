using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RWCompanion.Mod;

namespace RWCompanion.Patches.RainMeadow;

public sealed class RottenPopcorn() : MeadowPatch(11)
{
    protected override void Install(Harmony harmony, Assembly target)
    {
        var cob = target.GetType("RainMeadow.OnlineSeedCob", true)!;
        var create = cob.GetMethod("ApoFromDef", BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            ?? throw new MissingMethodException(cob.FullName, "ApoFromDef");
        harmony.Patch(create, transpiler: new HarmonyMethod(typeof(RottenPopcorn), nameof(RestoreRot)));
    }

    private static IEnumerable<CodeInstruction> RestoreRot(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        var code = instructions.ToList();
        int read = code.FindIndex(i => i.opcode == OpCodes.Ldfld && i.operand is FieldInfo
            { Name: "data", DeclaringType.Name: "PlacedObject" });
        if (read < 0 || read + 2 >= code.Count || code[read + 1].opcode != OpCodes.Isinst ||
            code[read + 2].opcode != OpCodes.Newobj || code[read + 2].operand is not ConstructorInfo
                { DeclaringType.FullName: "SeedCob+AbstractSeedCob" })
            throw new InvalidOperationException("Rain Meadow's popcorn plant construction has changed.");

        // Keep the room's placed object while Meadow passes just its data into the constructor.
        var placed = generator.DeclareLocal(((FieldInfo)code[read].operand).DeclaringType!);
        code.InsertRange(read + 3, [new(OpCodes.Dup), new(OpCodes.Ldloc, placed),
            new(OpCodes.Call, AccessTools.Method(typeof(RottenPopcorn), nameof(SetRot)))]);
        code.InsertRange(read, [new(OpCodes.Dup), new(OpCodes.Stloc, placed)]);
        return code;
    }

    private static void SetRot(object cob, object placed)
    {
        var game = cob.GetType().Assembly;
        if (GameAccess.Get(game.GetType("ModManager"), "Watcher") is true &&
            GameAccess.Get(game.GetType("Watcher.WatcherEnums+PlacedObjectType"), "RottenSeedCob") is { } rotten &&
            rotten.Equals(GameAccess.Get(placed, "type")))
            GameAccess.Set(cob, "rotted", true);
    }
}
