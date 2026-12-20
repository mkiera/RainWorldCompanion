using System.Net;
using System.Security.Cryptography;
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

    private PatchCatalogEntry Pack(string mod, int revision, int api = 1, bool withdraw = false)
    {
        var bytes = withdraw ? PatchPackStore.CreateWithdrawal(revision, _signer, mod)
            : PatchPackStore.CreatePackage([1, 2], revision, api, _signer, mod);
        var entry = new PatchCatalogEntry
        {
            ModId = mod, Revision = revision, MinimumLoaderApi = api, Sha256 = PatchCatalogEntry.Hash(bytes)
        };
        _feed.Assets[entry.FileName] = bytes;
        return entry;
    }

    private void Publish(int revision, params PatchCatalogEntry[] entries) =>
        _feed.Assets[Catalog] = PatchCatalog.Sign(new() { Revision = revision, Entries = entries }, _signer);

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
            const string root = "https://github.com/mkiera/RainWorldCompanion/releases/download/mod-patches/";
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
