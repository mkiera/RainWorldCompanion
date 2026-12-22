using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using RainWorldCompanion.Core.ModPatches;
using RainWorldCompanion.LiveProtocol;

namespace RainWorldCompanion.Tests;

public sealed class PatchPackStoreTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly RSA _signer = RSA.Create(2048);
    private const string Target = "demo";
    private const int Api = PatchPackInstallation.LoaderApi;
    private PatchPackStore Store => new(_temp.Path, _signer.ExportParameters(false), Api, Target);

    internal static PatchDefinition Definition(string mod, int revision = 1) => new()
    {
        Id = mod.ToLowerInvariant() + ".fix", Name = $"Fix for {mod}", Description = "Stops a crash.",
        ModId = mod, AssemblyName = "Example", ModuleIds = ["1c4f132c-f5b6-4906-bcc8-ed137b505580"],
        Revision = revision, Number = 1
    };

    private byte[] Pack(int revision, int minimumApi = Api) =>
        PatchPackStore.CreatePackage(Encoding.UTF8.GetBytes("assembly " + revision), revision, minimumApi, _signer, Target, [Definition(Target, revision)]);

    private static PatchCatalogEntry Entry(string modId, byte[] package) => new()
    {
        ModId = modId, Revision = 4, MinimumLoaderApi = Api, Sha256 = PatchCatalogEntry.Hash(package)
    };

    [Fact]
    public void Only_peer_aware_loaders_can_stage_a_pack_with_shared_fixes()
    {
        var peer = Definition(Target);
        peer.Scope = "shared";
        peer.Beta = true;
        Assert.Throws<InvalidDataException>(() => PatchPackStore.CreatePackage([1], 1, 4, _signer, Target, [peer]));
        var key = _signer.ExportParameters(false);
        var legacy = new PatchPackStore(_temp.Path, key, 4, Target);
        Assert.True(legacy.Stage(Pack(1, 3)));
        Assert.Equal(1, legacy.Load()!.Revision);
        legacy.Confirm(1);
        var package = PatchPackStore.CreatePackage([2], 2, 5, _signer, Target, [peer]);
        Assert.Throws<InvalidDataException>(() => legacy.Stage(package));
        Assert.True(Store.Stage(package));
        Assert.Equal(1, legacy.Load()!.Revision);
        Assert.Equal(2, Store.PendingRevision);
        Assert.Equal("shared", Assert.Single(Store.Load()!.Definitions).Scope);
        Store.Confirm(2);
        Assert.Equal(1, legacy.Load()!.Revision);
    }

    [Fact]
    public void Catalog_signature_covers_each_target_file_and_requirement()
    {
        var file = PatchPackStore.CreatePackage([1, 2, 3], 4, Api, _signer, "Example.A", [Definition("example.a")]);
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
            else entries[1]![field] = entries[1]![field]!.GetValue<int>() + 1;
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
        var a = new PatchPackStore(_temp.Resolve("a"), key, Api, "Example.A");
        var b = new PatchPackStore(_temp.Resolve("b"), key, Api, "example.b");
        Assert.Equal(PatchPackInstallation.FolderFor("Example.A"), PatchPackInstallation.FolderFor("example.a"));
        Assert.NotEqual(PatchPackInstallation.FolderFor("Example.A"), PatchPackInstallation.FolderFor("example.b"));
        Assert.Null(a.Load());
        Assert.False(Directory.Exists(_temp.Resolve("a")));
        var pack = PatchPackStore.CreatePackage([1], 1, Api, _signer, "example.a", [Definition("example.a")]);
        var other = PatchPackStore.CreatePackage([2], 1, Api, _signer, "example.b", [Definition("example.b")]);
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
        var foreign = PatchPackStore.CreatePackage([1, 2, 3], 3, Api, otherKey, Target, [Definition(Target, 3)]);
        Assert.Throws<InvalidDataException>(() => Store.Stage(foreign));
        Assert.Throws<InvalidDataException>(() => Store.Stage(Pack(2, Api + 1)));
        Assert.Throws<InvalidDataException>(() => Store.Stage([0]));
        Assert.Throws<InvalidDataException>(() => Store.Stage(new byte[PatchPackStore.MaximumPackageBytes + 1]));
        foreach (var field in new[] { "Revision", "MinimumLoaderApi", "Assembly", "Signature", "Sha256", "Definitions", "AssemblyAndHash" })
        {
            var envelope = JsonNode.Parse(signed)!.AsObject();
            if (field == "Revision") envelope[field] = 3;
            else if (field == "MinimumLoaderApi") envelope[field] = Api + 1;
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
    public void Signed_definitions_are_bound_to_one_mod_and_one_unambiguous_set_of_patches()
    {
        byte[] Sign(params PatchDefinition[] definitions) =>
            PatchPackStore.CreatePackage([1], 1, Api, _signer, Target, definitions);
        var first = Definition(Target);
        var second = Definition(Target);
        Assert.Throws<InvalidDataException>(() => Sign());
        Assert.Throws<InvalidDataException>(() => Sign(null!));
        Assert.Throws<InvalidDataException>(() => Sign(Definition("other")));
        second.Number = 2;
        Assert.Throws<InvalidDataException>(() => Sign(first, second));
        second.Id = "demo.second";
        second.Number = 1;
        Assert.Throws<InvalidDataException>(() => Sign(first, second));
        second.Number = 2;
        second.Name = "Unsafe\nlabel";
        Assert.Throws<InvalidDataException>(() => Sign(first, second));
        second.Name = "Second";
        second.Description = new string('x', 321);
        Assert.Throws<InvalidDataException>(() => Sign(first, second));
        second.Description = "Second fix.";
        var data = Sign(first, second);
        var pack = PatchPackStore.Verify(data, _signer.ExportParameters(false), Api);
        Assert.Equal(2, pack.Definitions.Length);
        Assert.True(second.Matches(pack.Definitions[1]));
        second.ModuleIds = [Guid.NewGuid().ToString()];
        Assert.False(second.Matches(pack.Definitions[1]));
    }

    [Fact]
    public void Unpin_allows_only_the_identical_cancelled_release_and_never_a_rejected_trial()
    {
        var original = Pack(5);
        Store.Stage(original);
        Assert.True(Store.Rollback());
        Assert.False(Store.CanStage(5, PatchCatalogEntry.Hash(original)));
        Store.Unpin();
        var other = PatchPackStore.CreatePackage([42], 5, Api, _signer, Target, [Definition(Target)]);
        Assert.False(Store.Stage(other));
        Assert.True(Store.Stage(original));
        Store.Reject(Store.Load()!.Revision);
        Store.Unpin();
        Assert.False(Store.Stage(original));
        Assert.True(Store.Stage(Pack(6)));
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
    public void A_trial_interrupted_twice_before_confirmation_rolls_back()
    {
        Store.Stage(Pack(1));
        Store.Confirm(Store.Load()!.Revision);
        Store.Stage(Pack(2));
        Assert.Equal(2, Store.Load()!.Revision);
        Assert.Equal(2, Store.PendingRevision);
        Assert.Equal(2, Store.Load()!.Revision);
        Assert.Equal(1, Store.Load()!.Revision);
        Assert.False(Store.Stage(Pack(2)));
        Assert.Equal(0, Store.PendingRevision);
        Assert.True(Store.Stage(Pack(3)));
        Assert.Equal(3, Store.Load()!.Revision);
    }

    [Fact]
    public void A_first_pack_interrupted_once_loads_and_confirms_on_the_next_launch()
    {
        Store.Stage(Pack(1));
        Assert.Equal(1, Store.Load()!.Revision);
        Assert.Equal(1, Store.Load()!.Revision);
        Assert.Equal(1, Store.TrialRevision);
        Store.Confirm(1);
        Assert.Equal(1, Store.ActiveRevision);
        Store.Stage(Pack(2));
        Assert.Equal(2, Store.Load()!.Revision);
        Store.Stage(Pack(3));
        Assert.Equal(3, Store.Load()!.Revision);
    }

    [Theory]
    [InlineData("1.0.17", false)]
    [InlineData("1.3.9", false)]
    [InlineData("1.4.0", true)]
    [InlineData("1.10.0", true)]
    public void Game_hook_recognizes_a_companion_that_cannot_manage_patches(string bundled, bool manages)
    {
        var app = _temp.Resolve("app");
        Directory.CreateDirectory(Path.Combine(app, "CompanionMod"));
        Assert.Null(PatchPackInstallation.CompanionManagesPatches(_temp.Path, out _));
        File.WriteAllText(PatchPackInstallation.BundledHookPath(app), $$"""{"version":"{{bundled}}","protocolVersion":1}""");
        PatchPackUpdater.RecordCompanion(_temp.Path, app);
        Assert.Equal(manages, PatchPackInstallation.CompanionManagesPatches(_temp.Path, out bool installed));
        Assert.True(installed);
        Directory.Delete(app, true);
        Assert.False(PatchPackInstallation.CompanionManagesPatches(_temp.Path, out installed));
        Assert.False(installed);
    }

    [Fact]
    public void Removing_downloads_keeps_the_players_patch_choices()
    {
        foreach (var name in new[] { "disabled.txt", "beta.txt", "catalog.txt" }) File.WriteAllText(_temp.Resolve(name), "x");
        Directory.CreateDirectory(Path.Combine(_temp.Path, "mods", "one"));
        PatchPackInstallation.RemoveDownloads(_temp.Path);
        PatchPackInstallation.RemoveDownloads(_temp.Path);
        Assert.Equal(["beta.txt", "disabled.txt"], Directory.EnumerateFileSystemEntries(_temp.Path).Select(p => Path.GetFileName(p)).Order());
    }

    [Fact]
    public void An_older_hook_skips_a_newer_api_without_quarantining_a_valid_pack()
    {
        var olderHook = new PatchPackStore(_temp.Path, _signer.ExportParameters(false), Api, Target);
        var newer = new PatchPackStore(_temp.Path, _signer.ExportParameters(false), Api + 1, Target);
        newer.Stage(Pack(1));
        newer.Confirm(newer.Load()!.Revision);
        newer.Stage(Pack(2, Api + 1));
        Assert.Equal(1, olderHook.Load()!.Revision);
        Assert.Equal(2, newer.PendingRevision);
        newer.Confirm(newer.Load()!.Revision);
        Assert.Equal(1, olderHook.Load()!.Revision);
        Assert.Equal(2, newer.ActiveRevision);
        Assert.Equal(2, newer.Load()!.Revision);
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
    public void A_signed_withdrawal_disables_the_pack_until_a_newer_revision_arrives()
    {
        Store.Stage(Pack(2));
        Store.Confirm(Store.Load()!.Revision);
        var withdrawal = PatchPackStore.CreateWithdrawal(3, _signer, Target);
        Assert.True(Store.Stage(withdrawal));
        Assert.True(Store.Load()!.Withdrawn);
        Store.Confirm(3);
        Assert.True(Store.Load()!.Withdrawn);
        Assert.False(Store.Stage(Pack(2)));
        Assert.True(Store.Stage(Pack(4)));
        Assert.False(Store.Load()!.Withdrawn);
    }

    [Fact]
    public void Rollback_cancels_an_update_before_removing_the_last_pack()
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
        Assert.True(Store.Stage(Pack(3)));
        Assert.True(Store.Stage(Pack(4)));
    }

    public void Dispose()
    {
        _signer.Dispose();
        _temp.Dispose();
    }
}
