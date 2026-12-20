using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace RWCompanion.Patches.RainMeadow;

public sealed class DepartedOwnerRelease() : MeadowPatch(4)
{
    protected override void Install(Harmony harmony, Assembly target)
    {
        var entity = target.GetType("RainMeadow.OnlineEntity", true)!;
        harmony.Patch(entity.GetMethod("Release", Type.EmptyTypes), transpiler: new HarmonyMethod(typeof(DepartedOwnerRelease), nameof(CheckOwner)));
    }

    private static IEnumerable<CodeInstruction> CheckOwner(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        int check = code.FindIndex(i => i.operand is MethodInfo { Name: "op_Inequality", DeclaringType.Name: "OnlinePlayer" });
        if (check < 4 || check + 1 >= code.Count || code[check - 4].opcode != OpCodes.Ldarg_0 ||
            code[check - 3].operand is not MethodInfo { Name: "get_primaryResource" } ||
            code[check - 2].operand is not FieldInfo { Name: "owner" } owner || code[check - 1].opcode != OpCodes.Ldnull ||
            !code[check + 1].Branches(out var end) ||
            (code[check + 1].opcode != OpCodes.Brfalse && code[check + 1].opcode != OpCodes.Brfalse_S) ||
            owner.FieldType.GetField("hasLeft") is not { } left)
            throw new InvalidOperationException("The entity release owner check changed.");
        var guard = code.GetRange(check - 4, 3).Select(i => i.Clone()).ToList();
        guard.Add(new CodeInstruction(OpCodes.Ldfld, left));
        guard.Add(new CodeInstruction(OpCodes.Brtrue, end));
        code.InsertRange(check + 2, guard);
        return code;
    }
}

public sealed class ExpiredEntityRequest() : MeadowPatch(5)
{
    protected override void Install(Harmony harmony, Assembly target)
    {
        var entity = target.GetType("RainMeadow.OnlineEntity", true)!;
        harmony.Patch(entity.GetMethod("Requested", [target.GetType("RainMeadow.RPCEvent", true)!]),
            transpiler: new HarmonyMethod(typeof(ExpiredEntityRequest), nameof(RequireResource)));
    }

    private static IEnumerable<CodeInstruction> RequireResource(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        var code = instructions.ToList();
        int check = code.FindIndex(i => i.operand is FieldInfo { Name: "isTransferable" }) - 1;
        int deny = code.FindIndex(i => i.operand is ConstructorInfo { DeclaringType.FullName: "RainMeadow.GenericResult+Error" }) - 3;
        var primary = code.FirstOrDefault(i => i.operand is MethodInfo { Name: "get_primaryResource" });
        if (check < 0 || deny <= check || deny + 4 >= code.Count || primary == null || code[check].opcode != OpCodes.Ldarg_0 ||
            code[deny].opcode != OpCodes.Ldarg_1 || code[deny + 1].operand is not FieldInfo { Name: "from" } ||
            code[deny + 2].opcode != OpCodes.Ldarg_1 || code[deny + 4].operand is not MethodInfo { Name: "QueueEvent" })
            throw new InvalidOperationException("The entity request denial path changed.");
        // Use Meadow's existing error response before either ownership path can send an acceptance.
        var reject = generator.DefineLabel();
        code[deny].labels.Add(reject);
        code.InsertRange(check, [new(OpCodes.Ldarg_0), primary.Clone(), new(OpCodes.Brfalse, reject)]);
        return code;
    }
}

public sealed class ExpiredEventReply() : MeadowPatch(6)
{
    protected override void Install(Harmony harmony, Assembly target)
    {
        var result = target.GetType("RainMeadow.GenericResult", true)!;
        harmony.Patch(result.GetMethod("Process", Type.EmptyTypes), transpiler: new HarmonyMethod(typeof(ExpiredEventReply), nameof(RequireRequest)));
    }

    private static IEnumerable<CodeInstruction> RequireRequest(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        var code = instructions.ToList();
        int cast = code.FindIndex(i => i.opcode == OpCodes.Isinst && i.operand is Type { FullName: "RainMeadow.ResolvableEvent" });
        if (cast < 1 || cast + 2 >= code.Count || code[cast - 1].operand is not FieldInfo { Name: "referencedEvent" }
            || code[cast + 1].opcode != OpCodes.Ldarg_0 || code[cast + 2].operand is not MethodInfo { Name: "Resolve" })
            throw new InvalidOperationException("The event reply resolver changed.");
        var resolve = generator.DefineLabel();
        code[cast + 1].labels.Add(resolve);
        code.InsertRange(cast + 1, [new(OpCodes.Dup), new(OpCodes.Brtrue, resolve), new(OpCodes.Pop), new(OpCodes.Ret)]);
        return code;
    }
}

public sealed class LobbyErrorExit() : MeadowPatch(7)
{
    protected override void Install(Harmony harmony, Assembly target)
    {
        var manager = target.GetType("RainMeadow.OnlineManager", true)!;
        var mod = target.GetType("RainMeadow.RainMeadow", true)!;
        harmony.Patch(manager.GetMethod("QuitWithError", [typeof(string)]),
            transpiler: new HarmonyMethod(typeof(LobbyErrorExit), nameof(LeaveBeforeSwitch)));
        harmony.Patch(mod.GetMethod("ProcessManager_RequestMainProcessSwitch_ProcessID", BindingFlags.NonPublic | BindingFlags.Instance),
            transpiler: new HarmonyMethod(typeof(LobbyErrorExit), nameof(RequireCurrentLoop)));
    }

    private static IEnumerable<CodeInstruction> RequireCurrentLoop(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        int gate = code.FindIndex(i => i.opcode == OpCodes.Isinst && i.operand is Type { FullName: "RainMeadow.MeadowGameMode" });
        var current = code.FirstOrDefault(i => i.operand is FieldInfo { Name: "currentMainLoop" });
        if (gate < 0 || gate + 1 >= code.Count || !code[gate + 1].Branches(out var original) || current == null ||
            (code[gate + 1].opcode != OpCodes.Brtrue && code[gate + 1].opcode != OpCodes.Brtrue_S))
            throw new InvalidOperationException("The lobby menu redirect changed.");
        code.InsertRange(gate + 2, [new(OpCodes.Ldarg_2), current.Clone(), new(OpCodes.Brfalse, original)]);
        return code;
    }

    private static IEnumerable<CodeInstruction> LeaveBeforeSwitch(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        var code = instructions.ToList();
        int request = code.FindIndex(i => i.operand is MethodInfo { Name: "RequestMainProcessSwitch" });
        int leave = code.FindIndex(i => i.operand is MethodInfo { Name: "LeaveLobby" });
        if (request < 3 || leave <= request || leave + 1 >= code.Count || code[request - 3].operand is not FieldInfo { Name: "instance" } ||
            code[request - 2].operand is not FieldInfo { Name: "manager" } manager ||
            code[request - 1].operand is not FieldInfo { Name: "MainMenu" } ||
            code[leave - 1].operand is not MethodInfo { Name: "ShowDialog" } ||
            AccessTools.Field(manager.FieldType, "processAfterModFinalization") is not { } retry)
            throw new InvalidOperationException("The lobby error menu switch changed.");
        // A failed process constructor is retried on the next update, ahead of a normal switch request.
        var saved = generator.DeclareLocal(manager.FieldType);
        var normal = generator.DefineLabel();
        var done = generator.DefineLabel();
        code[leave + 1].labels.Add(done);
        var load = new CodeInstruction(OpCodes.Ldloc, saved);
        load.labels.Add(normal);
        code.InsertRange(leave + 1, [
            new(OpCodes.Ldloc, saved), new(OpCodes.Ldfld, retry), new(OpCodes.Brfalse, normal),
            new(OpCodes.Ldloc, saved), code[request - 1].Clone(), new(OpCodes.Stfld, retry), new(OpCodes.Br, done),
            load, code[request - 1].Clone(), code[request].Clone()
        ]);
        code.RemoveRange(request - 1, 2);
        code.Insert(request - 1, new CodeInstruction(OpCodes.Stloc, saved));
        return code;
    }
}
