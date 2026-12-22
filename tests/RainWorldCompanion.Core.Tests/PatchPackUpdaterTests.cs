using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using RainWorldCompanion.Core.ModPatches;
using RainWorldCompanion.LiveProtocol;

namespace RainWorldCompanion.Tests;

public sealed class PatchPackUpdaterTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly RSA _signer = RSA.Create(2048);
    private readonly Feed _feed = new();
    private readonly HttpClient _client;
    private readonly PatchPackUpdater _updater;
    private const string Catalog = "catalog.rwcatalog";

    public PatchPackUpdaterTests()
    {
        _client = new(_feed);
        _updater = new(_client, _signer.ExportParameters(false), _temp.Path, Store);
    }

    private PatchPackStore Store(string mod) => new(_temp.Resolve(mod), _signer.ExportParameters(false), PatchPackInstallation.LoaderApi, mod);

    private PatchCatalogEntry Pack(string mod, int revision, int api = PatchPackInstallation.LoaderApi, bool withdraw = false)
    {
        var bytes = withdraw ? PatchPackStore.CreateWithdrawal(revision, _signer, mod)
            : PatchPackStore.CreatePackage([1, 2], revision, api, _signer, mod, [PatchPackStoreTests.Definition(mod, revision)]);
        var entry = new PatchCatalogEntry
        {
            ModId = mod, Revision = revision, MinimumLoaderApi = withdraw ? 3 : api, Sha256 = PatchCatalogEntry.Hash(bytes)
        };
        _feed.Assets[entry.FileName] = bytes;
        return entry;
    }

    private void Publish(int revision, params PatchCatalogEntry[] entries) =>
        _feed.Assets[Catalog] = PatchCatalog.Sign(new() { Revision = revision, Entries = entries }, _signer);

    private IReadOnlyDictionary<string, PatchPackMetadata?> Offline() =>
        KnownPatchList.ReadPacks(_temp.Path, _signer.ExportParameters(false), Store);

    [Fact]
    public void Beta_requires_a_signed_flag_a_capable_hook_and_an_individual_opt_in()
    {
        var stable = PatchPackStoreTests.Definition("demo");
        var beta = PatchPackStoreTests.Definition("demo");
        beta.Beta = true;
        Assert.False(stable.Matches(beta));
        Assert.Throws<InvalidDataException>(() =>
            PatchPackStore.CreatePackage([1], 1, 3, _signer, "demo", [beta]));
        var bytes = PatchPackStore.CreatePackage([1], 1, 4, _signer, "demo", [beta]);
        var key = _signer.ExportParameters(false);
        Assert.Throws<InvalidDataException>(() => PatchPackStore.Verify(bytes, key, 3));
        var signed = Assert.Single(PatchPackStore.Verify(bytes, key, 4).Definitions);
        Assert.True(signed.Beta);
        bool Off(PatchDefinition patch) => PatchPackInstallation.TurnedOff(patch,
            PatchPackInstallation.ReadIds(_temp.Path, false), PatchPackInstallation.ReadIds(_temp.Path, true));
        Assert.False(Off(stable));
        Assert.True(Off(signed));
        PatchPreferences.Save(_temp.Path, signed.Id, false, true);
        Assert.False(Off(signed));
        var other = PatchPackStoreTests.Definition("other");
        other.Beta = true;
        Assert.True(Off(other));
        PatchPreferences.Save(_temp.Path, "*", true, false);
        PatchPreferences.Save(_temp.Path, "*", false, false);
        Assert.False(Off(signed));
        Assert.True(Off(other));
        PatchPreferences.Save(_temp.Path, signed.Id, true, true);
        Assert.True(Off(signed));
        Assert.True(Off(stable));
        File.WriteAllText(_temp.Resolve("beta.txt"), "*");
        Assert.Throws<InvalidDataException>(() => Off(other));
    }

    [Fact]
    public async Task Offline_descriptions_follow_the_verified_selection_without_starting_or_consuming_a_trial()
    {
        _temp.WriteText("definitions.json", LiveJson.Serialize(new[] { PatchPackStoreTests.Definition("stale") }));
        Assert.Empty(Offline());
        Assert.Equal(0, await _updater.CheckAsync(["a"], default));
        Assert.False(_updater.CatalogAvailable);
        Assert.Empty(Offline());

        Publish(1, Pack("a", 1), Pack("b", 1));
        Assert.Equal(1, await _updater.CheckAsync(["A"], default));
        Assert.True(_updater.CatalogAvailable);
        Assert.Empty(KnownPatchList.ReadPacks(_temp.Path, null, Store));
        var a = Store("a");
        var beforeStart = Offline();
        Assert.True(PatchPackStoreTests.Definition("a").Matches(Assert.Single(beforeStart["A"]!.Definitions)));
        Assert.Null(beforeStart["b"]);
        Assert.Equal(0, a.TrialRevision);
        Assert.Equal(1, a.Load()!.Revision);
        Assert.Equal(1, Offline()["a"]!.Revision);
        Assert.Equal(1, a.TrialRevision);
        a.Confirm(1);

        Publish(2, Pack("a", 2));
        await _updater.CheckAsync(["a"], default);
        Assert.Equal(2, Assert.Single(Offline()["a"]!.Definitions).Revision);
        Assert.True(a.Rollback());
        Assert.Equal(1, Assert.Single(Offline()["a"]!.Definitions).Revision);
        Assert.Equal(0, await _updater.CheckAsync(["a"], default));
        a.Unpin();
        Assert.Equal(1, await _updater.CheckAsync(["a"], default));
        a.Confirm(a.Load()!.Revision);
        Publish(3, Pack("a", 3, withdraw: true));
        await _updater.CheckAsync(["a"], default);
        _feed.Assets.Clear();
        Assert.Equal(0, await _updater.CheckAsync(["a"], default));
        Assert.False(_updater.CatalogAvailable);
        Assert.True(Offline()["a"]!.Withdrawn);
        Assert.Empty(Offline()["a"]!.Definitions);
        a.Confirm(a.Load()!.Revision);
        Assert.True(a.Rollback());
        Assert.Equal(2, Offline()["a"]!.Revision);
    }

    [Fact]
    public async Task Tampered_metadata_never_reaches_the_list_or_displaces_a_valid_older_pack()
    {
        Publish(1, Pack("a", 1), Pack("b", 1));
        await _updater.CheckAsync(["a", "b"], default);
        var a = Store("a");
        a.Confirm(a.Load()!.Revision);
        var next = Pack("a", 2);
        Publish(2, next, Pack("b", 1));
        await _updater.CheckAsync(["a", "b"], default);

        byte[] Tamper(PatchCatalogEntry entry)
        {
            var envelope = JsonNode.Parse(_feed.Assets[entry.FileName])!;
            var fake = PatchPackStoreTests.Definition("a", entry.Revision);
            fake.Description = "Altered text.";
            envelope["Definitions"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(LiveJson.Serialize(new[] { fake })));
            return Encoding.UTF8.GetBytes(envelope.ToJsonString());
        }

        _temp.WriteBytes("a/2.pack", Tamper(next));
        Assert.Equal(1, Offline()["a"]!.Revision);
        Assert.Equal(2, a.PendingRevision);
        _temp.WriteText("a/1.pack", "broken");
        Assert.Null(Offline()["a"]);
        Assert.Equal(1, Offline()["b"]!.Revision);

        var poisoned = Pack("a", 3);
        var bytes = Tamper(poisoned);
        poisoned.Sha256 = PatchCatalogEntry.Hash(bytes);
        _feed.Assets[poisoned.FileName] = bytes;
        Publish(3, poisoned);
        await Assert.ThrowsAsync<InvalidDataException>(() => _updater.CheckAsync(["a"], default));
        Assert.Equal(2, a.HighestRevision);
        _temp.WriteText("catalog.txt", "invalid");
        Assert.Empty(Offline());
    }

    [Fact]
    public async Task A_cancelled_first_download_stays_resumable_without_showing_phantom_patches()
    {
        Publish(1, Pack("a", 1));
        await _updater.CheckAsync(["a"], default);
        var a = Store("a");
        Assert.True(a.Rollback());
        Assert.True(a.Pinned);
        Assert.Null(Offline()["a"]);
        a.Unpin();
        Assert.Equal(1, await _updater.CheckAsync(["a"], default));
        Assert.Equal(1, Offline()["a"]!.Revision);
    }

    [Fact]
    public async Task Only_changed_enabled_compatible_mods_download_and_newly_enabled_mods_can_join_the_same_release()
    {
        var meadow = Pack("meadow", 2, PatchPackInstallation.LoaderApi);
        var other = Pack("other", 1);
        Publish(1, meadow, other, Pack("future", 1, PatchPackInstallation.LoaderApi + 1));
        Assert.Equal(1, await _updater.CheckAsync(["OTHER", "future"], default));
        Assert.Equal([Catalog, other.FileName], _feed.Requests);
        Assert.False(Directory.Exists(_temp.Resolve("meadow")));
        _feed.Requests.Clear();
        var next = Pack("meadow", 3);
        Publish(2, next, other);
        Assert.Equal(0, await _updater.CheckAsync(["other"], default));
        Assert.Equal([Catalog], _feed.Requests);
        _feed.Requests.Clear();
        Assert.Equal(1, await _updater.CheckAsync(["other", "meadow"], default));
        Assert.Equal([Catalog, next.FileName], _feed.Requests);
        Assert.Equal(3, Store("meadow").PendingRevision);
        Assert.Equal(1, Store("other").PendingRevision);
        Assert.True(Store("meadow").Rollback());
        Publish(3, Pack("meadow", 4), Pack("other", 2, withdraw: true));
        _feed.Requests.Clear();
        Assert.Equal(1, await _updater.CheckAsync(["meadow", "other"], default));
        Assert.Equal(2, _feed.Requests.Count);
        Assert.True(Store("other").Load()!.Withdrawn);
        Assert.True(Store("meadow").Pinned);
    }

    [Fact]
    public async Task An_invalid_file_does_not_block_other_updates_or_replace_the_confirmed_file()
    {
        Publish(1, Pack("a", 1));
        await _updater.CheckAsync(["a"], default);
        var a = Store("a");
        a.Confirm(a.Load()!.Revision);
        var bad = Pack("a", 2);
        Publish(2, bad, Pack("b", 2));
        _feed.Assets[bad.FileName] = [99];
        await Assert.ThrowsAsync<InvalidDataException>(() => _updater.CheckAsync(["a", "b"], default));
        Assert.Equal(1, a.Load()!.Revision);
        Assert.Equal(2, Store("b").PendingRevision);
        _feed.Assets[bad.FileName] = new byte[PatchPackStore.MaximumPackageBytes + 1];
        await Assert.ThrowsAsync<InvalidDataException>(() => _updater.CheckAsync(["a"], default));
        var wrong = Pack("b", 3);
        wrong.ModId = "a";
        Publish(3, wrong);
        await Assert.ThrowsAsync<InvalidDataException>(() => _updater.CheckAsync(["a"], default));
        Assert.Equal(0, a.PendingRevision);
    }

    [Fact]
    public async Task An_unknown_or_stale_catalog_cannot_trigger_a_file_download()
    {
        Assert.Equal(0, await _updater.CheckAsync(["a"], default));
        Publish(4, Pack("a", 7));
        await _updater.CheckAsync(["b"], default);
        foreach (int revision in new[] { 3, 4, 5 })
        {
            Publish(revision, Pack("a", 8));
            if (revision == 5) _feed.Assets[Catalog][0] ^= 1;
            await Assert.ThrowsAsync<InvalidDataException>(() => _updater.CheckAsync(["a"], default));
        }
        Assert.All(_feed.Requests, request => Assert.Equal(Catalog, request));
    }

    [Theory]
    [InlineData("AAAA")]
    [InlineData("not base64!")]
    [InlineData("")]
    public async Task Damaged_patch_files_are_replaced_by_the_next_download(string damage)
    {
        Publish(4, Pack("a", 7));
        await _updater.CheckAsync(["a"], default);
        File.WriteAllText(_temp.Resolve("catalog.txt"), damage);
        Assert.Equal(0, await _updater.CheckAsync(["a"], default));
        Assert.Equal(7, Offline()["a"]!.Revision);
        File.WriteAllText(Path.Combine(_temp.Path, "a", "packs.json"), damage);
        Publish(5, Pack("a", 8, withdraw: true));
        Assert.Equal(1, await _updater.CheckAsync(["a"], default));
        Assert.True(Offline()["a"]!.Withdrawn);
    }

    [Fact]
    public void Master_switch_keeps_individual_choices_and_saves_the_previous_file()
    {
        PatchPreferences.SetDisabled(_temp.Path, [], "one", true);
        PatchPreferences.SetDisabled(_temp.Path, ["one"], "*", true);
        Assert.Equal("one", File.ReadAllText(_temp.Resolve("disabled.txt.bak")));
        var both = File.ReadAllLines(_temp.Resolve("disabled.txt"));
        Assert.Contains("*", both);
        PatchPreferences.SetDisabled(_temp.Path, both, "*", false);
        Assert.Equal("one", File.ReadAllText(_temp.Resolve("disabled.txt")));
        Assert.Throws<ArgumentException>(() => PatchPreferences.SetDisabled(_temp.Path, [], "one\n*", true));
    }

    private sealed class Feed : HttpMessageHandler
    {
        public Dictionary<string, byte[]> Assets { get; } = new();
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            const string root = "https://github.com/mkiera/RainWorldPatches/releases/download/mod-patches/";
            Assert.StartsWith(root, request.RequestUri!.AbsoluteUri);
            var name = request.RequestUri.AbsoluteUri[root.Length..];
            Requests.Add(name);
            return Task.FromResult(Assets.TryGetValue(name, out var bytes)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    public void Dispose()
    {
        _client.Dispose();
        _signer.Dispose();
        _temp.Dispose();
    }
}
