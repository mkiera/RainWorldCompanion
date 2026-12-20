using System.Text;
using System.Xml.Linq;
using RWCompanion.Mod;
using RainWorldCompanion.Core.Backups;
using RainWorldCompanion.Core.Editing;
using RainWorldCompanion.Core.Library;
using RainWorldCompanion.Core.Saves;
using RainWorldCompanion.Core.System;

namespace RainWorldCompanion.Tests;

public class SaveRecoveryTests
{
    private static readonly XNamespace Z = "http://schemas.microsoft.com/2003/10/Serialization/";
    private static readonly XNamespace I = "http://www.w3.org/2001/XMLSchema-instance";

    private static byte[] Referenced(string id = "9", string? backup = null)
    {
        var root = XElement.Parse(FixtureFiles.DecodeText(FixtureFiles.Bytes(FixtureFiles.Sav2)).TrimEnd('\0'));
        var values = root.Element("Values")!.Elements().ToArray();
        values[0].Value = backup ?? values[1].Value;
        values[1].Attribute(Z + "Id")!.Remove();
        values[1].SetAttributeValue(Z + "Ref", id);
        values[1].SetAttributeValue(I + "nil", true);
        values[1].RemoveNodes();
        return Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(root.ToString(SaveOptions.DisableFormatting) + "\0\0")).ToArray();
    }

    [Theory]
    [InlineData("sav", true)]
    [InlineData("sav2", true)]
    [InlineData("sav3", true)]
    [InlineData("online_sav", false)]
    [InlineData("online_sav2", false)]
    [InlineData("online_sav3", false)]
    [InlineData("sav_backup", false)]
    [InlineData("options", false)]
    public void Game_hook_only_handles_local_story_slots(string name, bool local)
    {
        Assert.Equal(local, LocalSaveProtection.IsLocal(name));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Game_hook_makes_both_values_readable_in_either_order(bool reverse)
    {
        var guard = new LocalSaveProtection(SaveChecksum.Compute);
        var file = new object();
        var bytes = Referenced();
        if (reverse)
        {
            var root = XElement.Parse(FixtureFiles.DecodeText(bytes).TrimEnd('\0'));
            var keys = root.Element("Keys")!.Elements().ToArray();
            (keys[0].Value, keys[1].Value) = (keys[1].Value, keys[0].Value);
            bytes = Encoding.UTF8.GetBytes(root.ToString(SaveOptions.DisableFormatting));
        }

        var original = bytes.ToArray();
        byte[] read = guard.BeginRead(file, bytes);
        guard.ReadSucceeded(file);
        Assert.Equal(original, bytes);
        Assert.Equal(read, guard.PrepareWrite(file, bytes));
        Assert.Same(read, guard.PrepareWrite(file, read));
        var expanded = XElement.Parse(FixtureFiles.DecodeText(read));
        var entries = expanded.Element("Values")!.Elements().ToArray();
        string expected = FixtureFiles.ReadEntries(FixtureFiles.Sav2)["save"];
        Assert.Equal(expected, entries[0].Value);
        Assert.Equal(expected, entries[1].Value);
        Assert.Null(entries[1].Attribute(Z + "Ref"));
        Assert.Null(entries[1].Attribute(I + "nil"));
    }

    [Fact]
    public void Game_hook_passes_an_intentional_reset_through_unchanged()
    {
        var guard = new LocalSaveProtection(SaveChecksum.Compute);
        var file = new object();
        var blank = ContainerText.Load(FixtureFiles.Bytes(FixtureFiles.Sav2))
            .WithValue("save", SaveChecksum.Wrap("")).ToBytes();
        Assert.Same(blank, guard.BeginRead(file, blank));
        guard.ReadSucceeded(file);
        Assert.Same(blank, guard.PrepareWrite(file, blank));
        var emptyReference = guard.BeginRead(file, Referenced(backup: SaveChecksum.Wrap("")));
        var values = XElement.Parse(FixtureFiles.DecodeText(emptyReference)).Element("Values")!;
        Assert.All(values.Elements().Take(2), value => Assert.Equal(SaveChecksum.Wrap(""), value.Value));
    }

    [Theory]
    [InlineData("11", null)]
    [InlineData("9", "00000000000000000000000000000000damaged")]
    public void Game_hook_blocks_only_the_failed_file_until_a_successful_read(string id, string? backup)
    {
        var guard = new LocalSaveProtection(SaveChecksum.Compute);
        var file = new object();
        var bad = Referenced(id, backup);
        var clean = FixtureFiles.Bytes(FixtureFiles.Sav2);
        Assert.Throws<InvalidDataException>(() => guard.BeginRead(file, bad));
        Assert.Throws<IOException>(() => guard.PrepareWrite(file, clean));
        Assert.Throws<InvalidDataException>(() => guard.PrepareWrite(new object(), bad));
        Assert.Same(clean, guard.PrepareWrite(new object(), clean));
        guard.BeginRead(file, clean);
        Assert.Throws<IOException>(() => guard.PrepareWrite(file, clean));
        guard.ReadSucceeded(file);
        Assert.Same(clean, guard.PrepareWrite(file, clean));
    }

    [Fact]
    public void A_reference_shows_the_original_campaigns_without_changing_the_file()
    {
        using var dir = new TempDirectory();
        var bytes = Referenced();
        var file = dir.WriteBytes("online_sav", bytes);
        var metadata = SaveMetadataExtractor.Extract(file, 1);
        Assert.Null(metadata.ParseError);
        Assert.NotEmpty(metadata.Campaigns);
        Assert.Equal(Hashing.ComputeSha256(bytes), metadata.RecoverySha256);
        Assert.Equal(File.ReadAllBytes(file), bytes);
    }

    [Theory]
    [InlineData("11", null)]
    [InlineData("9", "damaged")]
    public void A_missing_or_invalid_target_is_never_offered_as_a_repair(string id, string? backup)
    {
        using var dir = new TempDirectory();
        var file = dir.WriteBytes("sav", Referenced(id, backup));
        var metadata = SaveMetadataExtractor.Extract(file, 1);
        Assert.NotNull(metadata.ParseError);
        Assert.Null(metadata.RecoverySha256);
    }

    [Fact]
    public void An_intentionally_empty_slot_is_not_revived_from_a_backup()
    {
        using var dir = new TempDirectory();
        string file = dir.WriteBytes("sav", ContainerText.Load(FixtureFiles.Bytes(FixtureFiles.Sav2))
            .WithValue("save", SaveChecksum.Wrap("")).ToBytes());
        var metadata = SaveMetadataExtractor.Extract(file, 1);
        Assert.Empty(metadata.Campaigns);
        Assert.Null(metadata.RecoverySha256);
        Assert.Null(metadata.ParseError);
    }

    [Fact]
    public void Live_repair_preserves_the_backup_and_refuses_a_changed_file()
    {
        using var world = new LibraryWorld();
        byte[] bytes = Referenced();
        var file = world.Live.WriteBytes("online_sav", bytes);
        var target = new SaveSlotRef(SaveRealm.Online, 1);
        var plan = SaveReference.PlanRepair(file, Hashing.ComputeSha256(bytes));
        var result = world.Backups.SlotWriter.Write(plan, target);
        Assert.True(result.Success, string.Join(", ", result.Errors));
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(result.SafetySnapshot!.DirectoryPath, "online_sav")));
        var repaired = SaveContainer.Read(file);
        Assert.Equal(FixtureFiles.ReadEntries(FixtureFiles.Sav2)["save"], repaired.Entries["save"]);
        Assert.Equal(repaired.Entries["save"], repaired.Entries["save__Backup"]);
        Assert.Null(SaveMetadataExtractor.Extract(file, 1).RecoverySha256);
        Assert.NotEmpty(SaveEditSession.Open(file).Campaigns);
        Assert.False(world.Backups.SlotWriter.Write(plan, target).Success);
    }

    [Fact]
    public void Archives_offer_a_repaired_library_copy_and_keep_the_originals()
    {
        using var world = new LibraryWorld();
        var bytes = Referenced();
        string file = world.Live.WriteBytes("sav2", bytes);
        var slot = new SaveSlotRef(SaveRealm.Local, 2);
        var backup = world.Backups.CreateBackup("Recovery", null);
        var entry = world.Library.StoreSlot(slot, "Original", null);
        Assert.NotNull(backup.Manifest!.Slots.Single(s => s.FileName == "sav2").RecoverySha256);
        Assert.False(world.Library.PlanLoad(entry, slot).CanLoad);
        foreach (var source in new[] { Path.Combine(backup.DirectoryPath, "sav2"), entry.ContentPath })
        {
            var copy = world.Library.StoreRepairedSlot(source, entry.Manifest!.Metadata!, "sav2", "Repaired");
            Assert.Equal(bytes, File.ReadAllBytes(source));
            Assert.Equal(bytes, File.ReadAllBytes(file));
            Assert.Null(copy.Manifest!.Metadata!.RecoverySha256);
            Assert.NotEmpty(copy.Manifest.Metadata.Campaigns);
            Assert.True(world.Library.PlanLoad(copy, slot).CanLoad);
        }
    }

    [Fact]
    public void Autosync_refuses_to_spread_or_replace_a_recoverable_slot()
    {
        using var world = new LibraryWorld();
        var bytes = Referenced();
        string damaged = world.Live.WriteBytes("online_sav2", bytes);
        string good = world.Live.Resolve("sav2");
        string hash = Hashing.ComputeFileSha256(good);
        string damagedHash = Hashing.ComputeSha256(bytes);
        var local = new SaveSlotRef(SaveRealm.Local, 2);
        var online = new SaveSlotRef(SaveRealm.Online, 2);
        var copies = world.Backups.SlotCopies;
        Assert.False(copies.SyncSlot(online, local, damagedHash, hash).Success);
        Assert.False(copies.SyncSlot(local, online, hash, damagedHash).Success);
        Assert.Equal(hash, Hashing.ComputeFileSha256(good));
        Assert.Equal(bytes, File.ReadAllBytes(damaged));
    }
}
