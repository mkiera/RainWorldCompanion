using RainWorldCompanion.Core.Editing;
using RainWorldCompanion.Core.Mods;

namespace RainWorldCompanion.Tests;

public class ActiveSlotSwitcherTests
{
    [Fact]
    public void Switching_the_real_options_file_changes_only_the_slot_record()
    {
        using var directory = new TempDirectory();
        byte[] before = FixtureFiles.Bytes(FixtureFiles.Options);
        directory.WriteBytes("options", before);
        int? was = OptionsFile.Read(directory.Path).SaveSlot;
        Assert.NotNull(was);
        int target = was == 2 ? 1 : 2;

        ActiveSlotResult result = new ActiveSlotSwitcher(directory.Path, FakeGameDetector.NotRunning()).Switch(target);

        Assert.True(result.Changed, result.Problem);
        byte[] after = File.ReadAllBytes(directory.Resolve("options"));
        Assert.Equal(target, OptionsFile.Read(directory.Path).SaveSlot);
        Assert.Equal(OtherRecords(before), OtherRecords(after));
        Assert.Single(Directory.GetFiles(directory.Path));
    }

    [Fact]
    public void A_running_game_leaves_the_file_untouched()
    {
        using var directory = new TempDirectory();
        byte[] before = OptionsFixture.Bytes(OptionsFixture.Payload(
            OptionsFixture.Record("SaveSlot", "0"),
            OptionsFixture.Enabled("moreslugcats")));
        directory.WriteBytes("options", before);

        ActiveSlotResult result = new ActiveSlotSwitcher(directory.Path, FakeGameDetector.Running()).Switch(1);

        Assert.False(result.Changed);
        Assert.Contains("Close the game", result.Problem);
        Assert.Equal(before, File.ReadAllBytes(directory.Resolve("options")));
    }

    [Fact]
    public void A_file_without_a_slot_record_gains_one_and_keeps_its_mods()
    {
        using var directory = new TempDirectory();
        directory.WriteBytes("options", OptionsFixture.Bytes(OptionsFixture.Payload(
            OptionsFixture.Enabled("moreslugcats", "devourment"),
            OptionsFixture.Record("ScreenResolution", "1"))));

        ActiveSlotResult result = new ActiveSlotSwitcher(directory.Path, FakeGameDetector.NotRunning()).Switch(2);

        Assert.True(result.Changed, result.Problem);
        OptionsRead read = OptionsFile.Read(directory.Path);
        Assert.Equal(2, read.SaveSlot);
        Assert.Equal(new[] { "moreslugcats", "devourment" }, read.EnabledModIds);
    }

    [Fact]
    public void Choosing_the_slot_already_active_writes_nothing()
    {
        using var directory = new TempDirectory();
        byte[] before = OptionsFixture.Bytes(OptionsFixture.Payload(OptionsFixture.Record("SaveSlot", "1")));
        directory.WriteBytes("options", before);
        DateTime written = File.GetLastWriteTimeUtc(directory.Resolve("options"));

        ActiveSlotResult result = new ActiveSlotSwitcher(directory.Path, FakeGameDetector.NotRunning()).Switch(1);

        Assert.Equal(ActiveSlotResult.Unchanged, result);
        Assert.Equal(written, File.GetLastWriteTimeUtc(directory.Resolve("options")));
    }

    private static List<string> OtherRecords(byte[] bytes)
        => ContainerText.Load(bytes).GetValue(OptionsFile.ContainerKey)
            .Split(OptionsFixture.RecordSeparator, StringSplitOptions.None)
            .Where(record => record.Length > 0)
            .Where(record => !record.StartsWith("SaveSlot" + OptionsFixture.KeyValueSeparator, StringComparison.Ordinal))
            .ToList();
}
