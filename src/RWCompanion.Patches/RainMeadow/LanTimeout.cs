using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RainWorldCompanion.LiveProtocol;

namespace RWCompanion.Patches.RainMeadow;

public sealed class LanTimeout : IModPatch
{
    public PatchDefinition Definition { get; } = new()
    {
        Id = "rainmeadow.lan-timeout",
        Number = 1,
        Name = "Rain Meadow LAN timeout",
        Description = "Count at most one heartbeat toward a LAN timeout when a long frame delays incoming packets.",
        ModId = "henpemaz_rainmeadow",
        AssemblyName = "Rain Meadow",
        ModuleIds =
        [
            "4a207cc3-eefb-4d2c-adf0-ada7e56855f1", // Workshop 1.16.3
            "35eb6b55-7290-466b-bab2-f6f6ec618f10", // GitHub 1.17.1
            "6ee103bb-564b-4435-a94d-1bf3531bff11"  // GitHub 1.17.2
        ],
        Revision = 1
    };

    public IDisposable Apply(Assembly target)
    {
        var manager = target.GetType("RainMeadow.UDPPeerManager", throwOnError: true)!;
        var update = manager.GetMethod("Update", BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly,
            null, Type.EmptyTypes, null);
        if (update == null || update.ReturnType != typeof(void))
            throw new MissingMethodException(manager.FullName, "Update");

        var harmony = new Harmony("rwcompanion." + Definition.Id);
        try
        {
            harmony.Patch(update, transpiler: new HarmonyMethod(typeof(LanTimeout), nameof(LimitTimeout)));
            return new Registration(harmony);
        }
        catch
        {
            harmony.UnpatchSelf();
            throw;
        }
    }

    private sealed class Registration(Harmony harmony) : IDisposable
    {
        public void Dispose() => harmony.UnpatchSelf();
    }

    private static IEnumerable<CodeInstruction> LimitTimeout(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        int write = code.FindIndex(i => i.opcode == OpCodes.Stfld && i.operand is FieldInfo { Name: "TicksSinceLastIncomingPacket" });
        int beat = code.FindIndex(i => i.opcode == OpCodes.Ldfld && i.operand is FieldInfo { Name: "UdpHeartbeat" });
        if (write < 3 || beat <= write || beat + 2 >= code.Count ||
            code[write - 3].opcode != OpCodes.Ldfld || !Equals(code[write - 3].operand, code[write].operand) ||
            code[write - 2].opcode != OpCodes.Ldloc_0 || code[write - 1].opcode != OpCodes.Add ||
            code[beat - 1].opcode != OpCodes.Ldsfld || code[beat - 1].operand is not FieldInfo { Name: "rainMeadowOptions" } ||
            code[beat + 1].opcode != OpCodes.Callvirt || code[beat + 1].operand is not MethodInfo { Name: "get_Value" } ||
            code[beat + 2].opcode != OpCodes.Conv_I8)
            throw new InvalidOperationException("Rain Meadow's LAN timeout calculation has changed.");

        // The outgoing packet timer needs the full frame time. Only cap the incoming silence counter.
        var cap = code.GetRange(beat - 1, 4).Select(i => i.Clone()).ToList();
        cap.Add(new CodeInstruction(OpCodes.Call, typeof(Math).GetMethod(nameof(Math.Min), [typeof(long), typeof(long)])));
        code.InsertRange(write - 1, cap);
        return code;
    }
}
