using System.Reflection;
using RainWorldCompanion.LiveProtocol;

namespace RWCompanion.Mod;

internal sealed class ModPatchRuntime(Action<string> warn) : IDisposable
{
    private readonly List<Entry> _entries = new();
    private readonly HashSet<string> _disabled = new(StringComparer.OrdinalIgnoreCase);
    private string[]? _enabled;
    private int _assembliesChanged;
    private int _revision;

    internal ModPatchReport? Report { get; private set; }

    internal void Observe(string[] enabled)
    {
        bool first = _enabled == null;
        if (!first && _entries.Count == 0) return;
        if (_enabled != null && Interlocked.Exchange(ref _assembliesChanged, 0) == 0
            && enabled.SequenceEqual(_enabled, StringComparer.OrdinalIgnoreCase)) return;
        _enabled = enabled;
        try
        {
            if (first && !Load()) return;
            var active = new HashSet<string>(enabled, StringComparer.OrdinalIgnoreCase);
            if (!active.Contains("rwcompanion")) active.Clear();
            var assemblies = AppDomain.CurrentDomain.GetAssemblies().Where(a => !a.IsDynamic)
                .ToLookup(a => a.GetName().Name, StringComparer.OrdinalIgnoreCase);
            foreach (var entry in _entries)
            {
                var definition = entry.Definition;
                entry.Update(active.Contains(definition.ModId), _disabled.Contains(definition.Id),
                    assemblies[definition.AssemblyName], warn);
            }

            // The transport serializes earlier snapshots on another thread.
            var statuses = _entries.Select(e => e.Status).ToArray();
            Report = new ModPatchReport { PackRevision = _revision, Patches = statuses };
            if (!first) return;
            if (statuses.Any(s => s.State == "failed") && !statuses.Any(s => s.State == "active")
                && PatchPackSource.IsPending(_revision))
            {
                Dispose();
                PatchPackSource.Reject(_revision);
                Report.Problem = "No applicable patches could start. This update was rejected.";
                return;
            }
            PatchPackSource.Confirm(_revision);
        }
        catch (Exception error)
        {
            Dispose();
            warn("Mod patch pack unavailable: " + error.GetBaseException().Message);
            Report = new ModPatchReport { Problem = "Could not load mod patches. Check the Game Hook log." };
            if (first && _revision > 0)
            {
                try { PatchPackSource.Reject(_revision); }
                catch (Exception recovery) { warn("Patch rollback failed: " + recovery.GetBaseException().Message); }
            }
        }
    }

    private bool Load()
    {
        _disabled.UnionWith(PatchPackSource.DisabledIds());
        if (_disabled.Contains("*"))
        {
            Report = new ModPatchReport { Problem = "Mod patches are disabled." };
            return false;
        }
        var pack = PatchPackSource.Load();
        _revision = pack.Revision;
        // A signed withdrawal supersedes even the fixes bundled with the hook.
        if (pack.AssemblyBytes.Length == 0)
        {
            PatchPackSource.Confirm(_revision);
            Report = new ModPatchReport { PackRevision = _revision };
            return false;
        }
        var assembly = Assembly.Load(pack.AssemblyBytes);
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var numbers = new HashSet<int>();
        foreach (var type in assembly.GetTypes().Where(t => !t.IsAbstract && typeof(IModPatch).IsAssignableFrom(t)))
        {
            if (_entries.Count >= ModPatchReport.MaximumPatches)
                throw new InvalidDataException("Too many patches in this pack.");
            var patch = (IModPatch)Activator.CreateInstance(type)!;
            var definition = patch.Definition;
            if (definition == null || !definition.IsValid() || !ids.Add(definition.Id)
                || definition.Number > 0 && !numbers.Add(definition.Number))
                throw new InvalidDataException("Invalid or duplicate patch definition for " + type.FullName);
            _entries.Add(new Entry(patch, LiveJson.Deserialize<PatchDefinition>(LiveJson.Serialize(definition))));
        }
        if (_entries.Count == 0) throw new InvalidDataException("No patches found in this pack.");
        AppDomain.CurrentDomain.AssemblyLoad += OnAssemblyLoad;
        return true;
    }

    private void OnAssemblyLoad(object? sender, AssemblyLoadEventArgs args) => Interlocked.Exchange(ref _assembliesChanged, 1);

    public void Dispose()
    {
        AppDomain.CurrentDomain.AssemblyLoad -= OnAssemblyLoad;
        for (int i = _entries.Count - 1; i >= 0; i--) _entries[i].Remove(warn);
        _entries.Clear();
    }

    private sealed class Entry(IModPatch patch, PatchDefinition definition)
    {
        private IDisposable? _handle;
        public PatchDefinition Definition => definition;
        public ModPatchStatus Status { get; private set; } = new() { Definition = definition };

        public void Update(bool enabled, bool disabled, IEnumerable<Assembly> candidates, Action<string> log)
        {
            if (Status.State == "failed") return;
            if (disabled) Set("disabled", "Disabled for this installation.");
            else if (definition.Scope != "local") Set("skipped", "Requires multiplayer support.");
            else if (!enabled) Set("skipped", "Target mod is not enabled.");
            else
            {
                try
                {
                    var matches = candidates.Take(2).ToArray();
                    if (matches.Length == 0) Set("skipped", "Target assembly is not loaded.");
                    else if (matches.Length > 1) Set("skipped", "Multiple target assemblies are loaded.");
                    else if (!definition.ModuleIds.Any(id => Guid.TryParse(id, out var expected)
                        && expected == matches[0].ManifestModule.ModuleVersionId))
                        Set("skipped", "Unsupported mod build.");
                    else
                    {
                        _handle ??= patch.Apply(matches[0]) ?? throw new InvalidOperationException("Missing patch handle.");
                        Set("active", "");
                        return;
                    }
                }
                catch (Exception error)
                {
                    log("Could not apply " + definition.Id + ": " + error.GetBaseException().Message);
                    Set("failed", "Could not apply patch. Check the Game Hook log.");
                }
            }
            Remove(log);
        }

        public void Remove(Action<string> log)
        {
            var handle = _handle;
            _handle = null;
            try { handle?.Dispose(); }
            catch (Exception error)
            {
                log("Could not remove " + definition.Id + ": " + error.GetBaseException().Message);
                Set("failed", "Could not remove patch. Restart Rain World.");
            }
        }

        private void Set(string state, string reason) =>
            Status = new ModPatchStatus { Definition = definition, State = state, Reason = reason };
    }
}
