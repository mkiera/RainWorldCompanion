using System.Net;
using System.Security.Cryptography;
using RainWorldCompanion.Core.ModPatches;
using RainWorldCompanion.LiveProtocol;

namespace RainWorldCompanion.Tests;

public sealed class PatchPackUpdaterTests
{
    [Fact]
    public async Task Download_stages_verified_bytes_and_preserves_the_active_pack_on_failure()
    {
        using var temp = new TempDirectory();
        using var signer = RSA.Create(2048);
        var store = new PatchPackStore(temp.Path, signer.ExportParameters(false), 1);
        var release = PatchPackStore.CreatePackage([1, 2], 5, 1, signer);
        var feed = new Feed { Package = release };
        using var client = new HttpClient(feed);
        var updater = new PatchPackUpdater(client, store);

        Assert.True(await updater.CheckAsync(default));
        Assert.Equal(5, store.PendingRevision);
        Assert.Equal(0, store.ActiveRevision);
        Assert.Equal(5, store.Load()!.Revision);
        store.Confirm(5);
        Assert.False(await updater.CheckAsync(default));

        using var other = RSA.Create(2048);
        feed.Package = PatchPackStore.CreatePackage([3], 6, 1, other);
        await Assert.ThrowsAsync<InvalidDataException>(() => updater.CheckAsync(default));
        feed.Package = new byte[PatchPackStore.MaximumPackageBytes + 1];
        await Assert.ThrowsAsync<InvalidDataException>(() => updater.CheckAsync(default));
        feed.Package = null;
        Assert.False(await updater.CheckAsync(default));
        Assert.Equal(0, store.PendingRevision);
        Assert.Equal(5, store.Load()!.Revision);
    }

    private sealed class Feed : HttpMessageHandler
    {
        public byte[]? Package { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("https://github.com/mkiera/RainWorldCompanion/releases/download/mod-patches/current.rwpack",
                request.RequestUri!.AbsoluteUri);
            return Task.FromResult(Package is null ? new HttpResponseMessage(HttpStatusCode.NotFound) :
                new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Package) });
        }
    }
}
