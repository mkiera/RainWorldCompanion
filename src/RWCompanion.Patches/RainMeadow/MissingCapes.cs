using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;

namespace RWCompanion.Patches.RainMeadow;

public sealed class MissingCapes() : MeadowPatch(22)
{
    protected override void Install(Harmony harmony, Assembly target)
    {
        var cosmetics = target.GetType("RainMeadow.CosmeticManager", throwOnError: true)!;
        var parse = cosmetics.GetMethod("ParseAvailableCosmetics", Type.EmptyTypes);
        var fetch = cosmetics.GetMethod("FetchCosmetics", Type.EmptyTypes)
            ?.GetCustomAttribute<AsyncStateMachineAttribute>()?.StateMachineType;
        var resume = fetch?.GetMethod("MoveNext", BindingFlags.NonPublic | BindingFlags.Instance);
        if (parse?.IsStatic != true || parse.ReturnType != typeof(void) || resume == null)
            throw new MissingMethodException("Rain Meadow's cape loader has changed.");
        harmony.Patch(parse, transpiler: new HarmonyMethod(typeof(MissingCapes), nameof(CheckFile)));
        harmony.Patch(resume, transpiler: new HarmonyMethod(typeof(MissingCapes), nameof(RefreshAfterDownload)));
    }

    private static IEnumerable<CodeInstruction> CheckFile(IEnumerable<CodeInstruction> instructions,
        ILGenerator generator, MethodBase original)
    {
        var code = instructions.ToList();
        var cache = original.DeclaringType!.GetField("cape_cache", BindingFlags.NonPublic | BindingFlags.Static);
        int open = code.FindIndex(i => i.Calls(typeof(File).GetMethod(nameof(File.OpenRead))));
        if (open < 0 || cache?.FieldType.GetConstructor(Type.EmptyTypes) is not { } constructor)
            throw new InvalidOperationException("Rain Meadow's cape parser has changed.");

        var present = generator.DefineLabel();
        code[open].labels.Add(present);
        code.InsertRange(open, [
            new(OpCodes.Newobj, constructor),
            new(OpCodes.Stsfld, cache),
            new(OpCodes.Dup),
            new(OpCodes.Call, typeof(File).GetMethod(nameof(File.Exists))),
            new(OpCodes.Brtrue, present),
            new(OpCodes.Pop),
            new(OpCodes.Ret)
        ]);
        return code;
    }

    private static IEnumerable<CodeInstruction> RefreshAfterDownload(IEnumerable<CodeInstruction> instructions,
        ILGenerator generator, MethodBase original)
    {
        var code = instructions.ToList();
        var parse = original.DeclaringType!.DeclaringType!.GetMethod("ParseAvailableCosmetics", Type.EmptyTypes);
        int compare = code.FindIndex(i => i.Calls(typeof(string).GetMethod("op_Inequality")));
        int path = code.FindIndex(i => i.opcode == OpCodes.Ldfld && i.operand is FieldInfo f &&
            f.Name.StartsWith("<capes_txt>", StringComparison.Ordinal));
        if (compare < 0 || path <= compare || code[compare + 1].opcode != OpCodes.Brfalse ||
            code[compare + 1].operand is not Label end)
            throw new InvalidOperationException("Rain Meadow's cape download has changed.");
        int finish = code.FindIndex(i => i.labels.Contains(end));
        if (finish <= path || code[finish - 1].opcode != OpCodes.Endfinally)
            throw new InvalidOperationException("Rain Meadow's cape download has changed.");

        // Both the unchanged hash and the completed write jump here. Only the write needs a fresh parse.
        var skip = generator.DefineLabel();
        var refresh = new CodeInstruction(OpCodes.Call, parse);
        refresh.labels.AddRange(code[finish].labels);
        code[finish].labels.Clear();
        code[finish].labels.Add(skip);
        code[compare + 1].operand = skip;
        code.Insert(finish, refresh);
        code.InsertRange(compare + 1, [
            new(OpCodes.Ldarg_0),
            code[path].Clone(),
            new(OpCodes.Call, typeof(File).GetMethod(nameof(File.Exists))),
            new(OpCodes.Ldc_I4_0),
            new(OpCodes.Ceq),
            new(OpCodes.Or)
        ]);
        return code;
    }
}
