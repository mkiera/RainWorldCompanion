using System.Net;
using System.Net.Http;
using RainWorldCompanion.LiveProtocol;

namespace RainWorldCompanion.Core.ModPatches;

public sealed class PatchPackUpdater(HttpClient client, PatchPackStore store)
{
    private static readonly Uri Feed = new("https://github.com/mkiera/RainWorldCompanion/releases/download/mod-patches/current.rwpack");

    public async Task<bool> CheckAsync(CancellationToken cancellationToken)
    {
        if (store.Pinned) return false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var response = await client.GetAsync(Feed, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return false;
        response.EnsureSuccessStatusCode();
        const int limit = PatchPackStore.MaximumPackageBytes;
        if (response.Content.Headers.ContentLength > limit)
            throw new InvalidDataException("The mod patch download is too large.");
        await response.Content.LoadIntoBufferAsync(limit, timeout.Token).ConfigureAwait(false);
        var package = await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
        timeout.Token.ThrowIfCancellationRequested();
        return store.Stage(package);
    }
}
