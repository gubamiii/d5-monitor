using System.Buffers;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;

namespace D5Monitor.Core;

internal static class UpdateClient
{
    const string Releases = "https://github.com/gubamiii/d5-monitor/releases/";
    const string Downloads = "/gubamiii/d5-monitor/releases/download/";
    static readonly Uri Latest = new(Releases + "latest/download/" + UpdateRelease.Manifest);
    static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        Credentials = null,
        DefaultProxyCredentials = null,
        ActivityHeadersPropagator = null,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        ConnectTimeout = TimeSpan.FromSeconds(10),
        MaxResponseHeadersLength = 32
    }) { Timeout = Timeout.InfiniteTimeSpan };

    internal static async Task<UpdateRelease> CheckAsync(CancellationToken cancel)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(25));
        var data = await ReadManifestAsync(Http, limit.Token).ConfigureAwait(false);
        return UpdateRelease.Verify(data);
    }

    internal static async Task<byte[]> ReadManifestAsync(HttpClient client, CancellationToken token)
    {
        using var response = await OpenAsync(client, Latest, token).ConfigureAwait(false);
        if (response.Content.Headers.ContentLength is > UpdateRelease.MaxManifest) throw UpdateRelease.Invalid();
        await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        byte[] buffer = new byte[UpdateRelease.MaxManifest + 1];
        int length = await input.ReadAtLeastAsync(buffer, buffer.Length, false, token).ConfigureAwait(false);
        if (length is 0 or > UpdateRelease.MaxManifest) throw UpdateRelease.Invalid();
        return buffer[..length];
    }

    internal static bool Allowed(Uri uri)
    {
        if (!uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps || uri.Port != 443 ||
            uri.UserInfo.Length != 0 || uri.Fragment.Length != 0) return false;
        if (uri.Host is "release-assets.githubusercontent.com" or "objects.githubusercontent.com") return true;
        if (uri.Host != "github.com" || uri.Query.Length != 0) return false;
        if (uri == Latest) return true;
        if (!uri.AbsolutePath.StartsWith(Downloads + "v", StringComparison.Ordinal)) return false;
        var tail = uri.AbsolutePath[(Downloads.Length + 1)..].Split('/');
        return tail.Length == 2 && UpdateRelease.ValidVersion(tail[0], out _)
            && tail[1] is UpdateRelease.Manifest or UpdateRelease.Archive;
    }

    static async Task<HttpResponseMessage> OpenAsync(HttpClient client, Uri uri, CancellationToken token)
    {
        for (int step = 0; step < 5; step++)
        {
            if (!Allowed(uri)) throw UpdateRelease.Invalid();
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd("D5Monitor-Update");
            request.Headers.CacheControl = new() { NoCache = true };
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.OK) return response;
            using (response)
            {
                if (response.StatusCode is not (HttpStatusCode.Redirect or HttpStatusCode.MovedPermanently
                    or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
                    || response.Headers.Location is not Uri location)
                    throw new HttpRequestException("GitHub не вернул файл обновления.", null, response.StatusCode);
                uri = location.IsAbsoluteUri ? location : new Uri(uri, location);
            }
        }
        throw UpdateRelease.Invalid();
    }

    internal static async Task DownloadAsync(UpdateRelease release, string archive, string candidate,
        IProgress<int> progress, CancellationToken cancel)
    {
        if (release.Version <= UpdateRelease.Installed) throw UpdateRelease.Invalid();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromMinutes(10));
        var token = limit.Token;
        var uri = new Uri($"{Releases}download/v{release.Version}/{UpdateRelease.Archive}");
        using var response = await OpenAsync(Http, uri, token).ConfigureAwait(false);
        if (response.Content.Headers.ContentLength is long length && length != release.Size)
            throw UpdateRelease.Invalid();
        await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        await using var package = new FileStream(Paths.LocalOnly(archive), FileMode.CreateNew,
            FileAccess.ReadWrite, FileShare.None, 65536, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        await CopyCheckedAsync(input, package, release.Size, release.Sha256, progress, token).ConfigureAwait(false);
        package.Position = 0;
        await ExtractAsync(package, candidate, release, token).ConfigureAwait(false);
    }

    internal static async Task ExtractAsync(Stream package, string candidate, UpdateRelease release, CancellationToken token)
    {
        // Only one named file, written to our own fixed path. Never unpack arbitrary archive paths.
        using var zip = new ZipArchive(package, ZipArchiveMode.Read, leaveOpen: true);
        if (zip.Entries.Count is 0 or > 16 ||
            zip.Entries.Count(e => e.FullName.Equals(UpdateRelease.Executable, StringComparison.OrdinalIgnoreCase)) != 1
            || zip.GetEntry(UpdateRelease.Executable) is not { } entry || entry.Length != release.ExeSize)
            throw UpdateRelease.Invalid();
        await using var source = await entry.OpenAsync(token).ConfigureAwait(false);
        await using var output = new FileStream(Paths.LocalOnly(candidate), FileMode.CreateNew, FileAccess.Write,
            FileShare.None, 65536, FileOptions.Asynchronous);
        await CopyCheckedAsync(source, output, release.ExeSize, release.ExeSha256, null, token).ConfigureAwait(false);
        output.Flush(true);
    }

    internal static async Task CopyCheckedAsync(Stream source, Stream destination, int size, string expected,
        IProgress<int>? progress, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            int total = 0, last = -1;
            while (true)
            {
                int read = await source.ReadAsync(buffer, token).ConfigureAwait(false);
                if (read == 0) break;
                if (read > size - total) throw UpdateRelease.Invalid();
                hash.AppendData(buffer, 0, read);
                await destination.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                total += read;
                int percent = (int)(100L * total / size);
                if (percent != last) progress?.Report(last = percent);
            }
            if (total != size || Convert.ToHexString(hash.GetHashAndReset()) != expected) throw UpdateRelease.Invalid();
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }
}
