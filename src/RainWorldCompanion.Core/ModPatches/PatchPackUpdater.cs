using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using RainWorldCompanion.Core.System;
using RainWorldCompanion.LiveProtocol;

namespace RainWorldCompanion.Core.ModPatches;

public sealed class PatchPackUpdater(HttpClient client, RSAParameters key, string directory, Func<string, PatchPackStore?> open)
{
    private static readonly Uri Feed = new("https://github.com/mkiera/RainWorldCompanion/releases/download/mod-patches/");

    public async Task<int> CheckAsync(IEnumerable<string> enabledModIds, CancellationToken cancellationToken)
    {
        var enabled = new HashSet<string>(enabledModIds, StringComparer.OrdinalIgnoreCase);
        if (enabled.Count == 0) return 0;
        var bytes = await DownloadAsync("catalog.rwcatalog", PatchCatalog.MaximumBytes, cancellationToken);
        if (bytes == null) return 0;
        var catalog = PatchCatalog.Verify(bytes, key);
        RememberCatalog(catalog, bytes);
        int staged = 0;
        var errors = new List<Exception>();
        foreach (var entry in catalog.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!enabled.Contains(entry.ModId) || entry.MinimumLoaderApi > PatchPackInstallation.LoaderApi) continue;
            try
            {
                var store = open(entry.ModId);
                if (store == null || store.Pinned || entry.Revision <= store.HighestRevision) continue;
                var package = await DownloadAsync(entry.FileName, PatchPackStore.MaximumPackageBytes, cancellationToken);
                if (package == null || PatchCatalogEntry.Hash(package) != entry.Sha256)
                    throw new InvalidDataException("The patch download does not match the catalog.");
                var verified = PatchPackStore.Verify(package, key, PatchPackInstallation.LoaderApi);
                if (verified.Revision != entry.Revision || verified.MinimumLoaderApi != entry.MinimumLoaderApi ||
                    !string.Equals(verified.ModId, entry.ModId, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The patch target or revision does not match the catalog.");
                if (store.Stage(package)) staged++;
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested &&
                error is IOException or InvalidDataException or HttpRequestException or OperationCanceledException or UnauthorizedAccessException)
            {
                errors.Add(error);
            }
        }
        if (errors.Count == 1) throw errors[0];
        if (errors.Count > 1) throw new AggregateException(errors);
        return staged;
    }

    private void RememberCatalog(PatchCatalog catalog, byte[] bytes)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "catalog.txt");
        if (File.Exists(path))
        {
            if (new FileInfo(path).Length > PatchCatalog.MaximumBytes * 2)
                throw new InvalidDataException("The saved patch catalog is too large.");
            var saved = Convert.FromBase64String(File.ReadAllText(path));
            if (saved.AsSpan().SequenceEqual(bytes)) return;
            if (PatchCatalog.Verify(saved, key).Revision >= catalog.Revision)
                throw new InvalidDataException("The patch catalog revision is stale or already in use.");
        }
        DurableFile.ReplaceText(path, Convert.ToBase64String(bytes));
    }

    private async Task<byte[]?> DownloadAsync(string name, int limit, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var response = await client.GetAsync(new Uri(Feed, name), HttpCompletionOption.ResponseHeadersRead, timeout.Token)
            .ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > limit)
            throw new InvalidDataException("The mod patch download is too large.");
        await response.Content.LoadIntoBufferAsync(limit, timeout.Token).ConfigureAwait(false);
        return await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
    }
}
