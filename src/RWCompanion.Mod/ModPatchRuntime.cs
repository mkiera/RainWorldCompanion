using System.Reflection;
using RainWorldCompanion.LiveProtocol;

namespace RWCompanion.Mod;

internal sealed class ModPatchRuntime(Action<string> warn, Action<string> info) : IDisposable
{
    private readonly Dictionary<string, Pack> _packs = new(StringComparer.Ordinal);
    private readonly HashSet<string> _disabled = new(StringComparer.OrdinalIgnoreCase);
    private string[] _betaOptIns = Array.Empty<string>();
    private string[]? _enabled;
    private int _assembliesChanged;

    internal ModPatchReport? Report { get; private set; }

    internal void Observe(string[] enabled)
    {
        var previous = Report;
        bool initial = _enabled == null && !_disabled.Contains("*");
        Refresh(enabled);
        if (!initial && ReferenceEquals(previous, Report)) return;
        try { LogChanges(previous, initial); }
        catch (Exception) { /* A log sink failure must not disable patches. */ }
    }

    private void LogChanges(ModPatchReport? previous, bool initial)
    {
        var before = (previous?.Patches ?? Array.Empty<ModPatchStatus>()).ToDictionary(p => p.Definition.Id);
        var current = Report?.Patches ?? Array.Empty<ModPatchStatus>();
        if (initial || previous?.Problem != Report?.Problem || current.Length == 0 && before.Count > 0)
            info($"Mod patches: {current.Length} reported. {Report?.Problem}".TrimEnd());

        foreach (var patch in current)
        {
            var id = patch.Definition.Id;
            before.TryGetValue(id, out var old);
            before.Remove(id);
            if (old != null && old.PackRevision == patch.PackRevision && old.Definition.Revision == patch.Definition.Revision
                && old.State == patch.State && old.Reason == patch.Reason) continue;
            Write(patch, patch.State, patch.Reason);
        }
        foreach (var removed in before.Values) Write(removed, "removed", "");

        void Write(ModPatchStatus patch, string state, string reason)
        {
            var d = patch.Definition;
            string detail = reason.Length == 0 ? "" : " " + reason.Replace('\r', ' ').Replace('\n', ' ');
            info($"Mod patch #{d.Number} {d.Id} mod={d.ModId} pack={patch.PackRevision} revision={d.Revision} state={state}{detail}");
        }
    }

    private void Refresh(string[] enabled)
    {
        if (_disabled.Contains("*")) return;
        if (_enabled != null && Interlocked.Exchange(ref _assembliesChanged, 0) == 0
            && enabled.SequenceEqual(_enabled, StringComparer.OrdinalIgnoreCase)
            && !_packs.Values.Any(pack => pack.PeerStatusChanged)) return;
        try
        {
            if (_enabled == null)
            {
                if (Unmanaged() is { } reason)
                {
                    _disabled.Add("*");
                    Report = new ModPatchReport { Problem = reason };
                    return;
                }
                _disabled.UnionWith(PatchPackInstallation.DisabledIds());
                _betaOptIns = PatchPackInstallation.BetaOptIns();
                if (_disabled.Contains("*"))
                {
                    Report = new ModPatchReport { Problem = "Mod patches are disabled." };
                    return;
                }
                AppDomain.CurrentDomain.AssemblyLoad += OnAssemblyLoad;
            }
            _enabled = enabled;
            var active = new HashSet<string>(enabled.Where(PatchCatalogEntry.ValidModId).Select(id => id.ToLowerInvariant()));
            if (!active.Contains("rwcompanion")) active.Clear();
            foreach (var pair in _packs)
                if (!active.Contains(pair.Key)) pair.Value.Suspend();
            foreach (var id in active)
                if (!_packs.ContainsKey(id)) _packs.Add(id, new Pack(id, warn));

            var assemblies = AppDomain.CurrentDomain.GetAssemblies().Where(a => !a.IsDynamic)
                .ToLookup(a => a.GetName().Name ?? "", StringComparer.OrdinalIgnoreCase);
            var statuses = new List<ModPatchStatus>();
            var problems = new List<string>();
            int revision = 0;
            // Reserve report slots and IDs for patches already in use before adding newly enabled mods.
            foreach (var pack in active.Select(id => _packs[id]).OrderByDescending(p => p.Running))
            {
                pack.Observe(assemblies, _disabled, _betaOptIns, statuses);
                revision = Math.Max(revision, pack.Revision);
                if (pack.Problem.Length > 0) problems.Add(pack.Problem);
            }
            string problem = string.Join(" ", problems);
            // The transport serializes earlier snapshots on another thread.
            Report = revision == 0 && problem.Length == 0 ? null : new ModPatchReport
            {
                PackRevision = revision,
                Patches = statuses.ToArray(),
                Problem = problem.Length <= 240 ? problem : "Some mod patches could not start. Check the Game Hook log."
            };
        }
        catch (Exception error)
        {
            Dispose();
            _disabled.Add("*");
            warn("Mod patches unavailable: " + error.GetBaseException().Message);
            Report = new ModPatchReport { Problem = "Could not load mod patches. Check the Game Hook log." };
        }
    }

    // An older Companion can neither turn patches off nor receive a withdrawal.
    private string? Unmanaged()
    {
        var folder = PatchPackInstallation.Folder;
        if (PatchPackInstallation.CompanionManagesPatches(folder, out bool installed) != false) return null;
        if (!installed) return "Mod patches are off because Companion is not installed. Open Companion to turn them on again.";
        try { PatchPackInstallation.RemoveDownloads(folder); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            warn("Could not remove downloaded mod patches: " + error.Message);
        }
        return "Mod patches are off because the installed Companion version cannot manage them.";
    }

    private void OnAssemblyLoad(object? sender, AssemblyLoadEventArgs args) => Interlocked.Exchange(ref _assembliesChanged, 1);

    public void Dispose()
    {
        AppDomain.CurrentDomain.AssemblyLoad -= OnAssemblyLoad;
        foreach (var pack in _packs.Values) pack.Suspend();
        _packs.Clear();
    }

    private sealed class Pack(string modId, Action<string> log)
    {
        private readonly List<Entry> _entries = new();
        private bool _loaded;
        public bool Running { get; private set; }
        public bool PeerStatusChanged => Running && _entries.Any(e => e.PeerStatusChanged);
        public int Revision { get; private set; }
        public string Problem { get; private set; } = "";

        public void Observe(ILookup<string, Assembly> assemblies, HashSet<string> disabled, string[] optIns, List<ModPatchStatus> statuses)
        {
            PatchPackStore? trial = null;
            try
            {
                if (!_loaded)
                {
                    _loaded = true;
                    var store = PatchPackInstallation.Open(modId);
                    if (store?.Load() is not { } pack) return;
                    Revision = pack.Revision;
                    if (store.TrialRevision == Revision) trial = store;
                    if (pack.Withdrawn)
                    {
                        trial?.Confirm(Revision);
                        return;
                    }
                    Load(pack);
                }
                if (_entries.Count == 0) return;
                if (statuses.Count + _entries.Count > ModPatchReport.MaximumPatches
                    || _entries.Any(e => statuses.Any(s => s.Definition.Id == e.Definition.Id
                        || e.Definition.Number > 0 && s.Definition.Number == e.Definition.Number)))
                    throw new InvalidDataException("Patch capacity exceeded or another mod already uses a patch ID or number.");

                if (Problem.Length == 0)
                {
                    foreach (var entry in _entries)
                        entry.Update(PatchPackInstallation.TurnedOff(entry.Definition, disabled, optIns), assemblies[entry.Definition.AssemblyName], log);
                    Running = true;
                }
                if (trial != null)
                {
                    if (_entries.Any(e => e.Status.State == "failed") && !_entries.Any(e => e.Status.State == "active"))
                    {
                        Suspend();
                        trial.Reject(Revision);
                        Problem = $"No applicable patches for {modId} could start. The update was rejected.";
                    }
                    else trial.Confirm(Revision);
                }
                statuses.AddRange(_entries.Select(e => e.Status));
            }
            catch (Exception error)
            {
                Suspend();
                _entries.Clear();
                log($"Patch pack for {modId} unavailable: " + error.GetBaseException().Message);
                Problem = $"Could not load patches for {modId}. Check the Game Hook log.";
                try { trial?.Reject(Revision); }
                catch (Exception recovery) { log($"Patch rollback for {modId} failed: " + recovery.GetBaseException().Message); }
                Revision = 0;
            }
        }

        private void Load(VerifiedPatchPack pack)
        {
            var assembly = Assembly.Load(pack.AssemblyBytes);
            var expected = pack.Definitions.ToDictionary(d => d.Id, StringComparer.OrdinalIgnoreCase);
            foreach (var type in assembly.GetTypes().Where(t => !t.IsAbstract && typeof(IModPatch).IsAssignableFrom(t)))
            {
                if (_entries.Count >= ModPatchReport.MaximumPatches)
                    throw new InvalidDataException("Too many patches in this pack.");
                var patch = (IModPatch)Activator.CreateInstance(type)!;
                var definition = patch.Definition;
                if (definition == null || !definition.IsValid() || !expected.TryGetValue(definition.Id, out var signed)
                    || !signed.Matches(definition) || !string.Equals(modId, signed.ModId, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Unexpected or duplicate patch definition for " + type.FullName);
                expected.Remove(definition.Id);
                _entries.Add(new Entry(patch, signed, Revision));
            }
            if (_entries.Count == 0 || expected.Count != 0) throw new InvalidDataException("Missing patch implementations.");
        }

        public void Suspend()
        {
            for (int i = _entries.Count - 1; i >= 0; i--) _entries[i].Remove(log);
            Running = false;
        }
    }

    private sealed class Entry(IModPatch patch, PatchDefinition definition, int revision)
    {
        private IDisposable? _handle;
        public PatchDefinition Definition => definition;
        public ModPatchStatus Status { get; private set; } = new() { Definition = definition, PackRevision = revision };

        public bool PeerStatusChanged
        {
            get
            {
                if (_handle == null || patch is not IPeerModPatch peer) return false;
                try { return peer.HasCompatiblePeers != (Status.State == "active"); }
                catch { return true; }
            }
        }

        public void Update(bool disabled, IEnumerable<Assembly> candidates, Action<string> log)
        {
            if (Status.State == "failed") return;
            if (disabled) Set("disabled", "Disabled for this installation.");
            else if (definition.Scope != "local" && !(definition.Scope == "shared" && patch is IPeerModPatch))
                Set("skipped", "Requires multiplayer support.");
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
                        // Leave the listener attached while players join, leave or change lobbies.
                        if (patch is IPeerModPatch { HasCompatiblePeers: false })
                            Set("skipped", ModPatchStatus.WaitingForPeers);
                        else Set("active", "");
                        return;
                    }
                }
                catch (NotSupportedException error) when (definition.Beta && error.Message.Length <= 240)
                {
                    Set("skipped", error.Message);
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
            Status = new ModPatchStatus { Definition = definition, PackRevision = revision, State = state, Reason = reason };
    }
}
