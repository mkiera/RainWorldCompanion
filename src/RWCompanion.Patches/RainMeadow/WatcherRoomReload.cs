using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace RWCompanion.Patches.RainMeadow;

public sealed class WatcherRoomReload() : MeadowPatch(19)
{
    protected override void Install(Harmony harmony, Assembly target)
    {
        var type = target.GetType("RainMeadow.RainMeadow", true)!;
        var shortcut = AccessTools.DeclaredMethod(type, "CreatureSuckedIntoShortCut")
            ?? throw new MissingMethodException(type.FullName, "CreatureSuckedIntoShortCut");
        var session = target.GetType("RainMeadow.WorldSession", true)!;
        var state = target.GetType("RainMeadow.WorldSession+WorldState", true)!;
        var create = state.GetConstructor([session, typeof(uint)]) ?? throw new MissingMethodException(state.FullName, ".ctor");
        var read = AccessTools.DeclaredMethod(state, "ReadTo", [target.GetType("RainMeadow.OnlineResource", true)!])
            ?? throw new MissingMethodException(state.FullName, "ReadTo");

        harmony.Patch(shortcut, transpiler: new HarmonyMethod(typeof(WatcherRoomReload), nameof(SkipMissingOwner)));
        harmony.Patch(create, transpiler: new HarmonyMethod(typeof(WatcherRoomReload), nameof(EmptyRoomList)));
        harmony.Patch(read, transpiler: new HarmonyMethod(typeof(WatcherRoomReload), nameof(WaitForRooms)));
    }

    private static IEnumerable<CodeInstruction> SkipMissingOwner(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        var code = instructions.ToList();
        var checks = code.Where(i => i.operand is MethodInfo { Name: "get_isOwner", DeclaringType.FullName: "RainMeadow.OnlineResource" }).ToArray();
        int owner = code.FindIndex(i => i.operand is FieldInfo { Name: "owner", DeclaringType.FullName: "RainMeadow.OnlineResource" });
        if (checks.Length != 2 || owner <= code.IndexOf(checks[1]) || code[owner - 1].opcode != OpCodes.Ldloc_0
            || checks.Any(i => code[code.IndexOf(i) - 1].opcode != OpCodes.Ldloc_0)
            || code[code.IndexOf(checks[0]) + 1].opcode != OpCodes.Brfalse)
            throw new InvalidOperationException("Rain Meadow's shortcut owner checks have changed.");

        // The original shortcut has already run. Only skip the broadcast or forwarding call.
        var end = code[code.IndexOf(checks[0]) + 1].operand;
        var send = generator.DefineLabel();
        code[owner + 1].labels.Add(send);
        code.InsertRange(owner + 1, [new(OpCodes.Dup), new(OpCodes.Brtrue, send), new(OpCodes.Pop), new(OpCodes.Br, end)]);
        foreach (var check in checks)
            code.InsertRange(code.IndexOf(check) - 1, [new(OpCodes.Ldloc_0), new(OpCodes.Brfalse, end)]);
        return code;
    }

    private static IEnumerable<CodeInstruction> EmptyRoomList(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        var code = instructions.ToList();
        var rooms = code.Single(i => i.opcode == OpCodes.Ldfld && i.operand is FieldInfo { Name: "abstractRooms", DeclaringType.FullName: "World" });
        var room = ((FieldInfo)rooms.operand).FieldType.GetElementType()!;
        var empty = typeof(Array).GetMethod(nameof(Array.Empty))!.MakeGenericMethod(room);
        var ready = generator.DefineLabel();
        int next = code.IndexOf(rooms) + 1;
        code[next].labels.Add(ready);
        // Room deltas still need an empty baseline while the region reloads.
        code.InsertRange(next, [new(OpCodes.Dup), new(OpCodes.Brtrue, ready), new(OpCodes.Pop), new(OpCodes.Call, empty)]);
        return code;
    }

    private static IEnumerable<CodeInstruction> WaitForRooms(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        int rooms = code.FindIndex(i => i.operand is FieldInfo { Name: "realizedRooms" });
        int world = code.FindIndex(i => i.operand is FieldInfo { Name: "world", DeclaringType.FullName: "RainMeadow.WorldSession" });
        if (world < 1 || code[world - 1].opcode != OpCodes.Ldloc_0 || rooms <= world || code[rooms + 1].opcode != OpCodes.Brfalse)
            throw new InvalidOperationException("Rain Meadow's room update has changed.");

        var array = AccessTools.Field(((FieldInfo)code[world].operand).FieldType, "abstractRooms");
        code.InsertRange(rooms + 2, [
            new(OpCodes.Ldloc_0), code[world].Clone(), new(OpCodes.Ldfld, array), code[rooms + 1].Clone()
        ]);
        return code;
    }
}
