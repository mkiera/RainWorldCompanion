using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using RainWorldCompanion.LiveProtocol;

namespace RainWorldCompanion.Tests;

public sealed class PatchPackStoreTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly RSA _signer = RSA.Create(2048);
    private PatchPackStore Store => new(_temp.Path, _signer.ExportParameters(false), 2);
    private byte[] Pack(int revision, int minimumApi = 1) =>
        PatchPackStore.CreatePackage(Encoding.UTF8.GetBytes("assembly " + revision), revision, minimumApi, _signer);

    private static PatchCatalogEntry Entry(string modId, byte[] package) => new()
    {
        ModId = modId, Revision = 4, MinimumLoaderApi = 1, Sha256 = PatchCatalogEntry.Hash(package)
    };

    [Fact]
    public void Catalog_signature_covers_each_target_file_and_requirement()
    {
        var file = PatchPackStore.CreatePackage([1, 2, 3], 4, 1, _signer, "Example.A");
        var second = PatchPackStore.CreateWithdrawal(4, _signer, "example.b");
        var catalog = new PatchCatalog { Revision = 19, Entries = [Entry("Example.A", file), Entry("example.b", second)] };
        var data = PatchCatalog.Sign(catalog, _signer);
        var key = _signer.ExportParameters(false);
        var read = PatchCatalog.Verify(data, key);
        Assert.Equal(19, read.Revision);
        Assert.Equal(["example.a", "example.b"], read.Entries.Select(entry => entry.ModId));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(file)) + ".rwpack", read.Entries[0].FileName);
        using var foreign = RSA.Create(2048);
        Assert.Throws<InvalidDataException>(() => PatchCatalog.Verify(data, foreign.ExportParameters(false)));
        Assert.Throws<InvalidDataException>(() => PatchCatalog.Verify(file, key));
        Assert.Throws<InvalidDataException>(() => PatchCatalog.Verify(new byte[PatchCatalog.MaximumBytes + 1], key));
        foreach (var field in new[] { "Revision", "MinimumLoaderApi", "ModId", "Sha256", "CatalogRevision", "Drop" })
        {
            var changed = JsonNode.Parse(data)!;
            var entries = changed["Entries"]!.AsArray();
            if (field == "CatalogRevision") changed["Revision"] = 20;
            else if (field == "Drop") entries.RemoveAt(0);
            else if (field == "ModId") entries[1]![field] = "another";
            else if (field == "Sha256") entries[1]![field] = read.Entries[0].Sha256;
            else entries[1]![field] = 5;
            Assert.Throws<InvalidDataException>(() => PatchCatalog.Verify(Encoding.UTF8.GetBytes(changed.ToJsonString()), key));
        }
    }

    [Fact]
    public void Invalid_catalog_targets_and_unsafe_download_names_are_not_signed()
    {
        var item = Entry("example", [1]);
        var catalog = new PatchCatalog { Revision = 1, Entries = [item, Entry("Example", [2])] };
        Assert.Throws<InvalidDataException>(() => PatchCatalog.Sign(catalog, _signer));
        catalog.Entries = [item];
        foreach (var invalid in new[] { "", "..", "../outside", "mod\nsecond", "trailing ", new string('a', 65) })
        {
            item.ModId = invalid;
            Assert.Throws<InvalidDataException>(() => PatchCatalog.Sign(catalog, _signer));
            Assert.Throws<InvalidDataException>(() => PatchPackInstallation.FolderFor(invalid));
        }
        item.ModId = "example";
        item.Sha256 = "../" + new string('a', 61);
        Assert.Throws<InvalidDataException>(() => PatchCatalog.Sign(catalog, _signer));
    }

    [Fact]
    public void Packages_and_withdrawals_cannot_move_between_mods_or_share_rollback_state()
    {
        var key = _signer.ExportParameters(false);
        var a = new PatchPackStore(_temp.Resolve("a"), key, 1, "Example.A");
        var b = new PatchPackStore(_temp.Resolve("b"), key, 1, "example.b");
        Assert.Equal(PatchPackInstallation.FolderFor("Example.A"), PatchPackInstallation.FolderFor("example.a"));
        Assert.NotEqual(PatchPackInstallation.FolderFor("Example.A"), PatchPackInstallation.FolderFor("example.b"));
        Assert.Null(a.Load());
        Assert.False(Directory.Exists(_temp.Resolve("a")));
        var pack = PatchPackStore.CreatePackage([1], 1, 1, _signer, "example.a");
        var other = PatchPackStore.CreatePackage([2], 1, 1, _signer, "example.b");
        var withdrawal = PatchPackStore.CreateWithdrawal(2, _signer, "Example.A");
        Assert.Throws<InvalidDataException>(() => b.Stage(withdrawal));
        Assert.Throws<InvalidDataException>(() => b.Stage(pack));
        Assert.Throws<InvalidDataException>(() => b.Stage(Pack(1)));
        var relabeled = JsonNode.Parse(pack)!;
        relabeled["ModId"] = "example.b";
        Assert.Throws<InvalidDataException>(() => b.Stage(Encoding.UTF8.GetBytes(relabeled.ToJsonString())));
        Assert.True(a.Stage(pack));
        Assert.True(b.Stage(other));
        Assert.Equal("example.a", a.Load()!.ModId);
        a.Confirm(1);
        Assert.True(a.Stage(withdrawal));
        Assert.True(a.Load()!.Withdrawn);
        a.Confirm(2);
        Assert.Equal(1, a.PreviousRevision);
        Assert.True(a.Rollback());
        Assert.Equal(2, a.HighestRevision);
        Assert.True(a.Pinned);
        Assert.False(b.Pinned);
        Assert.Equal(1, b.HighestRevision);
        _temp.WriteBytes("b/1.pack", pack);
        Assert.Throws<InvalidDataException>(() => b.Load());
        Assert.Equal(1, a.Load()!.Revision);
    }

    [Fact]
    public void Only_the_trusted_signer_can_authorize_the_assembly_revision_and_minimum_loader()
    {
        Assert.True(Store.Stage(Pack(1)));
        var signed = Pack(2);
        using var otherKey = RSA.Create(2048);
        var foreign = PatchPackStore.CreatePackage([1, 2, 3], 3, 1, otherKey);
        Assert.Throws<InvalidDataException>(() => Store.Stage(foreign));
        Assert.Throws<InvalidDataException>(() => Store.Stage(Pack(2, 3)));
        Assert.Throws<InvalidDataException>(() => Store.Stage([0]));
        Assert.Throws<InvalidDataException>(() => Store.Stage(new byte[PatchPackStore.MaximumPackageBytes + 1]));
        foreach (var field in new[] { "Revision", "MinimumLoaderApi", "Assembly", "Signature", "Sha256", "AssemblyAndHash" })
        {
            var envelope = JsonNode.Parse(signed)!.AsObject();
            if (field == "Revision") envelope[field] = 3;
            else if (field == "MinimumLoaderApi") envelope[field] = 2;
            else if (field == "AssemblyAndHash")
            {
                var replacement = JsonNode.Parse(foreign)!;
                envelope["Assembly"] = replacement["Assembly"]!.GetValue<string>();
                envelope["Sha256"] = replacement["Sha256"]!.GetValue<string>();
            }
            else envelope[field] = JsonNode.Parse(foreign)![field]!.GetValue<string>();
            Assert.Throws<InvalidDataException>(() => Store.Stage(Encoding.UTF8.GetBytes(envelope.ToJsonString())));
        }
        Assert.Equal(1, Store.PendingRevision);
        Assert.Equal("assembly 1"u8.ToArray(), Store.Load()!.AssemblyBytes);
    }

    [Fact]
    public void Failed_revisions_remain_blocked_and_an_older_game_cannot_confirm_a_newer_download()
    {
        Assert.Null(Store.Load());
        Assert.True(Store.Stage(Pack(3)));
        var running = Store.Load()!;
        Store.Confirm(running.Revision);
        Assert.True(Store.Stage(Pack(4)));
        Assert.Equal(4, Store.Load()!.Revision);
        Assert.True(Store.Stage(Pack(5)));
        Store.Confirm(5);
        Assert.Equal(3, Store.ActiveRevision);
        Store.Confirm(4);
        Assert.Equal(4, Store.ActiveRevision);
        Assert.Equal(5, Store.PendingRevision);
        Store.Reject(5);
        Assert.Equal(4, Store.Load()!.Revision);
        Assert.False(Store.Stage(Pack(5)));
        Assert.False(Store.Stage(Pack(4)));
        Assert.False(Store.Pinned);
        Assert.True(Store.Stage(Pack(6)));
    }

    [Fact]
    public void A_trial_interrupted_before_confirmation_rolls_back_on_the_next_launch()
    {
        Store.Stage(Pack(1));
        Store.Confirm(Store.Load()!.Revision);
        Store.Stage(Pack(2));
        Assert.Equal(2, Store.Load()!.Revision);
        Assert.Equal(2, Store.PendingRevision);
        Assert.Equal(1, Store.Load()!.Revision);
        Assert.False(Store.Stage(Pack(2)));
        Assert.Equal(0, Store.PendingRevision);
        Assert.True(Store.Stage(Pack(3)));
        Assert.Equal(3, Store.Load()!.Revision);
    }

    [Fact]
    public void An_older_hook_skips_a_newer_api_without_quarantining_a_valid_pack()
    {
        var olderHook = new PatchPackStore(_temp.Path, _signer.ExportParameters(false), 1);
        Store.Stage(Pack(1));
        Store.Confirm(Store.Load()!.Revision);
        Store.Stage(Pack(2, 2));
        Assert.Equal(1, olderHook.Load()!.Revision);
        Assert.Equal(2, Store.PendingRevision);
        Store.Confirm(Store.Load()!.Revision);
        Assert.Equal(1, olderHook.Load()!.Revision);
        Assert.Equal(2, Store.ActiveRevision);
        Assert.Equal(2, Store.Load()!.Revision);
    }

    [Fact]
    public void Switching_packs_keeps_a_verified_fallback_and_manual_rollback_pins_it_across_restarts()
    {
        Assert.False(Store.Rollback());
        for (int revision = 1; revision <= 3; revision++)
        {
            Store.Stage(Pack(revision));
            Store.Confirm(Store.Load()!.Revision);
        }
        Assert.False(_temp.FileExists("1.pack"));
        Assert.True(Store.Rollback());
        Assert.True(Store.Pinned);
        Assert.Equal(2, Store.Load()!.Revision);
        Assert.False(Store.Stage(Pack(4)));
        Store.Unpin();
        Assert.False(Store.Stage(Pack(1)));
        Assert.True(Store.Stage(Pack(4)));
        Store.Confirm(Store.Load()!.Revision);
        Store.Reject(4);
        Assert.Equal(2, Store.Load()!.Revision);
    }

    [Fact]
    public void The_hook_rechecks_both_the_signed_bytes_and_the_selected_revision_before_loading()
    {
        Store.Stage(Pack(1));
        Store.Confirm(Store.Load()!.Revision);
        Store.Stage(Pack(2));
        Store.Confirm(Store.Load()!.Revision);
        Store.Stage(Pack(3));
        _temp.WriteBytes("3.pack", Pack(1));
        _temp.WriteText("2.pack", "bad package");
        var pack = Store.Load()!;
        Assert.Equal(1, pack.Revision);
        Assert.Equal("assembly 1"u8.ToArray(), pack.AssemblyBytes);
        Assert.Equal(1, Store.ActiveRevision);
        Assert.Equal(0, Store.PendingRevision);
        Assert.False(Store.Stage(Pack(3)));
        _temp.WriteBytes("1.pack", Pack(2));
        Assert.Throws<InvalidDataException>(() => Store.Load());
        Assert.Null(Store.Load());
    }

    [Fact]
    public void A_signed_withdrawal_suppresses_the_bundle_until_a_newer_revision_arrives()
    {
        Store.Stage(Pack(2));
        Store.Confirm(Store.Load()!.Revision);
        var withdrawal = PatchPackStore.CreateWithdrawal(3, _signer);
        Assert.True(Store.Stage(withdrawal));
        Assert.True(Store.Load()!.Withdrawn);
        Store.Confirm(3);
        Assert.True(Store.Load()!.Withdrawn);
        Assert.False(Store.Stage(Pack(2)));
        Assert.True(Store.Stage(Pack(4)));
        Assert.False(Store.Load()!.Withdrawn);
    }

    [Fact]
    public void Rollback_cancels_an_update_before_falling_back_to_the_bundle()
    {
        Store.Stage(Pack(2));
        Store.Confirm(Store.Load()!.Revision);
        Store.Stage(Pack(3));
        Assert.True(Store.Rollback());
        Assert.Equal(2, Store.Load()!.Revision);
        Assert.True(Store.Rollback());
        Assert.Null(Store.Load());
        Assert.True(Store.Pinned);
        Store.Unpin();
        Assert.False(Store.Stage(Pack(3)));
        Assert.True(Store.Stage(Pack(4)));
    }

    public void Dispose()
    {
        _signer.Dispose();
        _temp.Dispose();
    }
}
