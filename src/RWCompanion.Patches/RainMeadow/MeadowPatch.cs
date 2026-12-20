using System.Reflection;
using HarmonyLib;
using RainWorldCompanion.LiveProtocol;

namespace RWCompanion.Patches.RainMeadow;

public abstract class MeadowPatch(int number) : IModPatch
{
    public PatchDefinition Definition { get; } = MeadowDefinitions.Create(number);

    public IDisposable Apply(Assembly target)
    {
        var harmony = new Harmony("rwcompanion." + Definition.Id);
        var handle = new Registration(harmony, Cleanup);
        try
        {
            Install(harmony, target);
            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    protected abstract void Install(Harmony harmony, Assembly target);
    protected virtual void Cleanup() { }

    private sealed class Registration(Harmony harmony, Action cleanup) : IDisposable
    {
        public void Dispose()
        {
            try { harmony.UnpatchSelf(); }
            finally { cleanup(); }
        }
    }
}
