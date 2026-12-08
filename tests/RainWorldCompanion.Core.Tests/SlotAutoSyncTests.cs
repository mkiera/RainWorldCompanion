using RainWorldCompanion.Core.Backups;

namespace RainWorldCompanion.Tests;

public class SlotAutoSyncTests
{
    private static byte[] Save(int cycle, string slugcat = "White")
        => SyntheticSave.SaveFile(SyntheticSave.SavePayload(slugcat: slugcat, cycle: cycle));

    [Fact]
    public void A_new_online_save_reaches_the_local_file_while_the_game_runs()
    {
        using var world = new SyncWorld();
        world.Write("sav3", Save(10));
        world.Write("online_sav3", Save(10));
        world.Sync.SetEnabled(3, true);
        world.Settle();

        world.Write("online_sav3", Save(11));
        world.Settle();

        Assert.Equal(world.Read("online_sav3"), world.Read("sav3"));
        Assert.Equal(SlotAutoSyncState.Synced, world.Sync.StatusFor(3).State);
    }

    [Fact]
    public void A_new_local_save_reaches_the_online_file()
    {
        using var world = new SyncWorld();
        world.Write("sav3", Save(10));
        world.Write("online_sav3", Save(10));
        world.Sync.SetEnabled(3, true);
        world.Settle();

        world.Write("sav3", Save(12));
        world.Settle();

        Assert.Equal(world.Read("sav3"), world.Read("online_sav3"));
    }

    [Fact]
    public void Every_sync_takes_a_backup_holding_the_file_it_overwrote()
    {
        using var world = new SyncWorld();
        byte[] before = Save(10);
        world.Write("sav3", before);
        world.Write("online_sav3", before);
        world.Sync.SetEnabled(3, true);
        world.Settle();

        world.Write("online_sav3", Save(11));
        world.Settle();

        BackupSnapshot backup = Assert.Single(world.Backups.ListBackups());
        Assert.Equal(BackupManifest.AutoSyncOrigin, backup.Manifest!.Origin);
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(backup.DirectoryPath, "sav3")));
    }

    [Fact]
    public void A_slot_that_is_off_is_left_alone()
    {
        using var world = new SyncWorld();
        world.Write("sav3", Save(10));
        world.Write("online_sav3", Save(14));
        world.Settle();

        Assert.NotEqual(world.Read("sav3"), world.Read("online_sav3"));
        Assert.Empty(world.Backups.ListBackups());
    }

    [Fact]
    public void Turning_a_slot_on_copies_the_newer_file_onto_the_older_one()
    {
        using var world = new SyncWorld();
        world.Write("sav3", Save(10));
        world.Write("online_sav3", Save(14));
        File.SetLastWriteTimeUtc(world.Live.Resolve("sav3"), DateTime.UtcNow.AddHours(-1));
        world.Sync.SetEnabled(3, true);
        world.Settle();

        Assert.Equal(world.Read("online_sav3"), world.Read("sav3"));
    }

    [Fact]
    public void Both_files_changed_since_the_last_sync_is_a_conflict_and_nothing_is_written()
    {
        using var world = new SyncWorld();
        world.Write("sav3", Save(10));
        world.Write("online_sav3", Save(10));
        world.Sync.SetEnabled(3, true);
        world.Settle();

        byte[] local = Save(11);
        byte[] online = Save(12);
        world.Write("sav3", local);
        world.Write("online_sav3", online);
        world.Settle();

        Assert.Equal(local, world.Read("sav3"));
        Assert.Equal(online, world.Read("online_sav3"));
        Assert.Equal(SlotAutoSyncState.Conflict, world.Sync.StatusFor(3).State);
    }

    /// <summary>The game loaded sav3 before autosync updated it and then saved, so sav3 changed
    /// but is behind online_sav3. Copying it would undo the online session.</summary>
    [Fact]
    public void An_older_save_is_not_copied_over_a_newer_one()
    {
        using var world = new SyncWorld();
        world.Write("sav3", Save(10));
        world.Write("online_sav3", Save(10));
        world.Sync.SetEnabled(3, true);
        world.Settle();

        world.Write("online_sav3", Save(15));
        world.Settle();
        world.Write("sav3", Save(11));
        world.Settle();

        Assert.Equal(SlotAutoSyncState.Conflict, world.Sync.StatusFor(3).State);
        Assert.Equal(Save(15), world.Read("online_sav3"));
    }

    [Fact]
    public void A_campaign_only_the_target_has_is_not_overwritten()
    {
        using var world = new SyncWorld();
        world.Write("sav3", Save(10, "Yellow"));
        world.Write("online_sav3", Save(4, "White"));
        world.Sync.SetEnabled(3, true);
        world.Settle();

        Assert.Equal(SlotAutoSyncState.Conflict, world.Sync.StatusFor(3).State);
        Assert.NotEqual(world.Read("sav3"), world.Read("online_sav3"));
    }

    [Fact]
    public void A_file_still_being_written_is_not_copied()
    {
        using var world = new SyncWorld();
        world.Write("sav3", Save(10));
        world.Write("online_sav3", Save(10));
        world.Sync.SetEnabled(3, true);
        world.Settle();

        world.Write("online_sav3", Save(11));
        world.Sync.Check();

        Assert.Equal(Save(10), world.Read("sav3"));
    }

    [Fact]
    public void The_setting_and_the_last_sync_survive_a_restart()
    {
        using var world = new SyncWorld();
        world.Write("sav3", Save(10));
        world.Write("online_sav3", Save(10));
        world.Sync.SetEnabled(3, true);
        world.Settle();

        var reopened = new SlotAutoSync(world.Backups.SlotCopies, world.StatePath);
        Assert.True(reopened.IsEnabled(3));
        Assert.False(reopened.IsEnabled(2));

        // Written while the app was closed, and older on disk than sav3. With the last sync
        // remembered it still wins, because it is the only file that changed.
        world.Write("online_sav3", Save(11));
        File.SetLastWriteTimeUtc(world.Live.Resolve("online_sav3"), DateTime.UtcNow.AddHours(-1));
        reopened.Check();
        reopened.Check();

        Assert.Equal(world.Read("online_sav3"), world.Read("sav3"));
    }

    [Fact]
    public void A_sync_turned_off_while_its_backup_was_taken_writes_nothing()
    {
        using var world = new SyncWorld();
        byte[] local = Save(10);
        world.Write("sav3", local);
        world.Write("online_sav3", Save(11));
        string sourceHash = Hashing.ComputeFileSha256(world.Live.Resolve("online_sav3"));
        string targetHash = Hashing.ComputeFileSha256(world.Live.Resolve("sav3"));

        SlotCopyResult result = world.Backups.SlotCopies.SyncSlot(
            new(Core.Saves.SaveRealm.Online, 3),
            new(Core.Saves.SaveRealm.Local, 3),
            sourceHash,
            targetHash,
            stillWanted: () => false);

        Assert.False(result.Success);
        Assert.Equal(local, world.Read("sav3"));
    }

    private static byte[] NoCampaigns() => FixtureFiles.Bytes("online_sav.bin");

    [Fact]
    public void Turning_on_with_an_empty_local_file_suggests_keeping_online_and_then_syncs_both_ways()
    {
        using var world = new SyncWorld();
        byte[] empty = NoCampaigns();
        world.Write("sav3", empty);
        world.Write("online_sav3", Save(7));
        // The empty file is the newer one, which is what made the older rule pick the wrong side.
        File.SetLastWriteTimeUtc(world.Live.Resolve("online_sav3"), DateTime.UtcNow.AddHours(-2));

        SlotAutoSyncStart plan = world.Sync.PlanStart(3);

        Assert.True(plan.NeedsChoice);
        Assert.Equal(SlotAutoSync.SyncDirection.OnlineToLocal, plan.Suggested);
        Assert.False(world.Sync.IsEnabled(3));
        Assert.Equal(empty, world.Read("sav3"));

        SlotAutoSyncStatus status = world.Sync.Start(plan, plan.Suggested, out bool wrote);

        Assert.True(wrote);
        Assert.Equal(SlotAutoSyncState.Synced, status.State);
        Assert.True(world.Sync.IsEnabled(3));
        Assert.Equal(Save(7), world.Read("sav3"));
        BackupSnapshot backup = Assert.Single(world.Backups.ListBackups());
        Assert.Equal(empty, File.ReadAllBytes(Path.Combine(backup.DirectoryPath, "sav3")));

        world.Write("sav3", Save(8));
        world.Settle();
        Assert.Equal(Save(8), world.Read("online_sav3"));

        world.Write("online_sav3", Save(9));
        world.Settle();
        Assert.Equal(Save(9), world.Read("sav3"));
    }

    [Fact]
    public void The_side_the_user_keeps_replaces_the_other_even_when_it_is_behind()
    {
        using var world = new SyncWorld();
        world.Write("sav3", Save(3));
        world.Write("online_sav3", Save(20, "Yellow"));

        SlotAutoSyncStart plan = world.Sync.PlanStart(3);
        SlotAutoSyncStatus status = world.Sync.Start(plan, SlotAutoSync.SyncDirection.LocalToOnline, out _);

        Assert.Equal(SlotAutoSyncState.Synced, status.State);
        Assert.Equal(Save(3), world.Read("online_sav3"));
        world.Settle();
        Assert.NotEqual(SlotAutoSyncState.Conflict, world.Sync.StatusFor(3).State);
    }

    [Fact]
    public void A_file_saved_after_the_choice_was_shown_is_not_replaced_and_the_slot_stays_off()
    {
        using var world = new SyncWorld();
        world.Write("sav3", Save(3));
        world.Write("online_sav3", Save(5));
        SlotAutoSyncStart plan = world.Sync.PlanStart(3);

        world.Write("sav3", Save(6));
        SlotAutoSyncStatus status = world.Sync.Start(plan, SlotAutoSync.SyncDirection.OnlineToLocal, out _);

        Assert.Equal(SlotAutoSyncState.Failed, status.State);
        Assert.False(world.Sync.IsEnabled(3));
        Assert.Equal(Save(6), world.Read("sav3"));
    }

    [Fact]
    public void Only_a_file_that_exists_can_be_kept()
    {
        using var world = new SyncWorld();
        world.Write("sav3", Save(3));

        SlotAutoSyncStart plan = world.Sync.PlanStart(3);

        Assert.Equal(SlotAutoSync.SyncDirection.LocalToOnline, plan.Suggested);
        Assert.False(plan.CanKeepOnline);
        Assert.Equal(SlotAutoSyncState.Failed, world.Sync.Start(plan, SlotAutoSync.SyncDirection.OnlineToLocal, out _).State);
        Assert.False(File.Exists(world.Live.Resolve("online_sav3")));

        Assert.Equal(SlotAutoSyncState.Synced, world.Sync.Start(plan, SlotAutoSync.SyncDirection.LocalToOnline, out _).State);
        Assert.Equal(Save(3), world.Read("online_sav3"));
    }

    [Fact]
    public void Two_files_that_are_the_same_need_no_choice()
    {
        using var world = new SyncWorld();
        world.Write("sav3", Save(3));
        world.Write("online_sav3", Save(3));

        SlotAutoSyncStart plan = world.Sync.PlanStart(3);

        Assert.False(plan.NeedsChoice);
        Assert.Equal(SlotAutoSyncState.InSync, world.Sync.Start(plan, plan.Suggested, out bool wrote).State);
        Assert.False(wrote);
        Assert.True(world.Sync.IsEnabled(3));
        Assert.Empty(world.Backups.ListBackups());
    }

    [Theory]
    [InlineData("a", "b", "a", SlotAutoSync.SyncDirection.OnlineToLocal)]
    [InlineData("b", "a", "a", SlotAutoSync.SyncDirection.LocalToOnline)]
    [InlineData("b", "c", "a", SlotAutoSync.SyncDirection.Conflict)]
    [InlineData(null, "a", "a", SlotAutoSync.SyncDirection.SourceMissing)]
    [InlineData(null, "b", "a", SlotAutoSync.SyncDirection.Conflict)]
    [InlineData("a", null, "a", SlotAutoSync.SyncDirection.SourceMissing)]
    [InlineData("a", "a", "b", SlotAutoSync.SyncDirection.None)]
    public void The_file_that_changed_since_the_last_sync_wins(
        string? local, string? online, string last, SlotAutoSync.SyncDirection expected)
        => Assert.Equal(expected, SlotAutoSync.Decide(local, online, last, DateTime.UtcNow, DateTime.UtcNow));

    private sealed class SyncWorld : IDisposable
    {
        private readonly TempDirectory _backupRoot = new("backups");
        private readonly TempDirectory _state = new("autosync");

        public SyncWorld()
        {
            Live = new TempDirectory("live");
            Backups = new BackupService(Live.Path, _backupRoot.Path, FakeGameDetector.Running(), "1.0.0-test");
            StatePath = Path.Combine(_state.Path, "state.json");
            Sync = new SlotAutoSync(Backups.SlotCopies, StatePath);
        }

        public TempDirectory Live { get; }

        public BackupService Backups { get; }

        public string StatePath { get; }

        public SlotAutoSync Sync { get; }

        public void Write(string name, byte[] bytes)
        {
            string path = Live.Resolve(name);
            DateTime previous = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
            File.WriteAllBytes(path, bytes);

            // A write inside the file system's timestamp resolution would look like no write.
            if (File.GetLastWriteTimeUtc(path) <= previous)
            {
                File.SetLastWriteTimeUtc(path, previous.AddSeconds(1));
            }
        }

        public byte[] Read(string name) => File.ReadAllBytes(Live.Resolve(name));

        /// <summary>Enough checks for a changed file to settle, be copied, and the copy to settle.</summary>
        public void Settle()
        {
            for (int i = 0; i < 4; i++)
            {
                Sync.Check();
            }
        }

        public void Dispose()
        {
            Live.Dispose();
            _backupRoot.Dispose();
            _state.Dispose();
        }
    }
}
