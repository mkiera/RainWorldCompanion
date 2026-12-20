using RWCompanion.Patches.RainMeadow;

namespace RainWorldCompanion.Tests;

public class OnlineSlotWriterTests
{
    private const string Slot = "online_sav2";
    private const string Backup = "rwcompanion-backups/" + Slot;

    [Fact]
    public void Failed_read_cannot_replace_the_slot_or_its_backup()
    {
        using var dir = new TempDirectory();
        dir.WriteBytes(Slot, [2]);
        dir.WriteBytes(Backup, [1]);

        Assert.Throws<IOException>(() => OnlineSlotWriter.Write(dir.Path, Slot, [3], readFailed: true));
        Assert.Throws<InvalidDataException>(() => OnlineSlotWriter.Write(dir.Path, Slot, [], readFailed: false));
        Assert.Equal(new byte[] { 2 }, dir.ReadBytes(Slot));
        Assert.Equal(new byte[] { 1 }, dir.ReadBytes(Backup));
        Assert.Equal(2, dir.ReadTree().Count);
    }

    [Fact]
    public void A_missing_slot_can_be_created_and_each_replacement_keeps_the_previous_bytes()
    {
        using var dir = new TempDirectory();
        OnlineSlotWriter.Write(dir.Path, Slot, [1], readFailed: true);
        Assert.False(dir.FileExists(Backup));
        OnlineSlotWriter.Write(dir.Path, Slot, [2], readFailed: false);
        Assert.Equal(new byte[] { 1 }, dir.ReadBytes(Backup));
        OnlineSlotWriter.Write(dir.Path, Slot, [3], readFailed: false);
        Assert.Equal(new byte[] { 3 }, dir.ReadBytes(Slot));
        Assert.Equal(new byte[] { 2 }, dir.ReadBytes(Backup));
        Assert.Equal(2, dir.ReadTree().Count);
    }

    [Fact]
    public void Failed_backup_leaves_the_slot_intact_and_removes_the_temporary_file()
    {
        using var dir = new TempDirectory();
        dir.WriteBytes(Slot, [1]);
        dir.WriteBytes("rwcompanion-backups", [2]);

        Assert.Throws<IOException>(() => OnlineSlotWriter.Write(dir.Path, Slot, [3], readFailed: false));
        Assert.Equal(new byte[] { 1 }, dir.ReadBytes(Slot));
        Assert.Equal(new byte[] { 2 }, dir.ReadBytes("rwcompanion-backups"));
        Assert.Equal(2, dir.ReadTree().Count);
    }
}
