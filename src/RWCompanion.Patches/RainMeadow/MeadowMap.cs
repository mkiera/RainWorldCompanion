using System.Reflection;

namespace RWCompanion.Patches.RainMeadow;

internal sealed class MeadowMap
{
    private readonly FieldInfo _map;
    private readonly MethodInfo _tryGetValue;

    internal MeadowMap(Assembly target, string typeName)
    {
        _map = target.GetType(typeName, true)!.GetField("map", BindingFlags.Static | BindingFlags.Public)
            ?? throw new MissingFieldException(typeName, "map");
        _tryGetValue = _map.FieldType.GetMethod("TryGetValue")
            ?? throw new MissingMethodException(_map.FieldType.FullName, "TryGetValue");
    }

    internal object? Find(object? key)
    {
        // Meadow replaces its lookup tables on each lobby change.
        if (key == null || _map.GetValue(null) is not { } map) return null;
        object?[] args = [key, null];
        return _tryGetValue.Invoke(map, args) is true ? args[1] : null;
    }
}
