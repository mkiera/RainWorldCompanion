using RainWorldCompanion.Core.Settings;
using RainWorldCompanion.Core.Telemetry;
using RainWorldCompanion.LiveProtocol;

namespace RainWorldCompanion.Tests;

public class PatchCountsTests
{
    [Fact]
    public void Only_active_numbered_patches_leave_the_app_and_only_once_per_revision()
    {
        var counts = new PatchCounts();
        var report = new ModPatchReport
        {
            PackRevision = 7,
            Patches = [Patch(1, "active"), Patch(2, "failed"), Patch(3, "disabled"), Patch(4, "skipped"), Patch(0, "active")]
        };
        var seed = Guid.NewGuid();
        Assert.Empty(counts.Observe(report, Guid.Empty));
        var first = Assert.Single(counts.Observe(report, seed));
        Assert.Equal(24, first.Length);
        Assert.Equal("0000000100000001", Convert.ToHexString(first[..8]));
        Assert.NotEqual(seed.ToByteArray(), first[8..]);
        Assert.Empty(counts.Observe(report, seed));

        report.Patches[0].Definition.Revision++;
        var second = Assert.Single(counts.Observe(report, seed));
        Assert.Equal("0000000100000002", Convert.ToHexString(second[..8]));
        Assert.Equal(first[8..], second[8..]);
        report.Patches[1].State = "active";
        var other = Assert.Single(counts.Observe(report, seed));
        Assert.NotEqual(first[8..], other[8..]);
        Assert.NotEqual(first[8..], new PatchCounts().Observe(report, Guid.NewGuid()).First()[8..]);
    }

    [Fact]
    public void Patch_reporting_is_off_by_default_and_local_identity_survives_settings_reload()
    {
        var folder = Directory.CreateTempSubdirectory();
        var store = new SettingsStore(Path.Combine(folder.FullName, "settings.json"));
        try
        {
            var settings = AppSettings.CreateDefault();
            Assert.False(settings.PatchCountsEnabled);
            settings.PatchCountsEnabled = true;
            settings.PatchCountSeed = Guid.NewGuid().ToString("N");
            store.Save(settings.Clone());
            var saved = store.Load();
            Assert.True(saved.PatchCountsEnabled);
            Assert.Equal(settings.PatchCountSeed, saved.PatchCountSeed);
        }
        finally { folder.Delete(true); }
    }

    private static ModPatchStatus Patch(int number, string state) => new()
    {
        Definition = new PatchDefinition { Number = number, Id = "private.name", Revision = 1, ModId = "private.mod" },
        State = state, Reason = "private diagnostic"
    };
}
