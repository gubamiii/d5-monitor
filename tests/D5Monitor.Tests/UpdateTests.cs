using D5Monitor.Core;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace D5Monitor.Tests;

internal static partial class Program
{
    static string Digest(string path)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file));
    }

    static void VerifyRelease(string proof, string archive, string exe)
    {
        var release = UpdateRelease.Verify(File.ReadAllBytes(proof));
        Eq(UpdateRelease.Installed, release.Version);
        Eq((long)release.Size, new FileInfo(archive).Length);
        Eq((long)release.ExeSize, new FileInfo(exe).Length);
        Eq(release.Sha256, Digest(archive));
        Eq(release.ExeSha256, Digest(exe));
        string unpacked = Path.Combine(Folder("выпуск"), "test.exe");
        using var zip = File.OpenRead(archive);
        UpdateClient.ExtractAsync(zip, unpacked, release, default).GetAwaiter().GetResult();
        Eq(release.ExeSha256, Digest(unpacked));
        Console.WriteLine($"PASS Signed v{release.Version}, ZIP and extracted EXE verified");
    }

    // Explicit online integration check. Never runs as part of the ordinary test suite.
    static async Task VerifyGitHub(string proof, string exe)
    {
        var latest = await UpdateClient.CheckAsync(default);
        True(latest.Proof.Span.SequenceEqual(File.ReadAllBytes(proof)));
        Eq(UpdateRelease.Installed, latest.Version);
        Eq(Digest(exe), latest.ExeSha256);
        Console.WriteLine($"PASS Anonymous GitHub latest manifest for {latest.Version} matches the signed local release");
    }

    sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        internal int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Calls++;
            True(request.Method == HttpMethod.Get && request.Content == null);
            True(request.Headers.Authorization == null && !request.Headers.Contains("Cookie"));
            return Task.FromResult(respond(request));
        }
    }

    static void UpdateTests()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var exe = Encoding.UTF8.GetBytes("D5 Monitor test");
        var hash = Convert.ToHexString(SHA256.HashData(exe));
        var payload = new UpdateRelease.Payload(1, UpdateRelease.Product, "2.0.0", 12000, hash, exe.Length, hash);
        byte[] Sign(UpdateRelease.Payload data)
        {
            var bytes = JsonFile.Encode(data);
            return JsonFile.Encode(new UpdateRelease.Envelope(bytes, key.SignData(bytes, HashAlgorithmName.SHA256)));
        }
        byte[] signed = Sign(payload);
        var valid = UpdateRelease.Verify(signed, key);
        Run("Update signature covers all version, hash, product and size fields", () =>
        {
            Eq(new Version(2, 0, 0), valid.Version);
            Eq(hash, valid.ExeSha256);
            Eq(12000, valid.Size);
            var modified = JsonFile.Decode<UpdateRelease.Envelope>(signed);
            modified.Payload[0] ^= 8;
            Throws<InvalidDataException>(() => UpdateRelease.Verify(JsonFile.Encode(modified), key));
            var changed = JsonFile.Decode<UpdateRelease.Envelope>(signed);
            changed.Signature[10] ^= 16;
            Throws<InvalidDataException>(() => UpdateRelease.Verify(JsonFile.Encode(changed), key));
        });
        Run("Production trust root rejects a correctly signed third-party build", () =>
            Throws<InvalidDataException>(() => UpdateRelease.Verify(signed)));
        Run("Unrecognized product or payload schema and excessive lengths rejected", () =>
        {
            foreach (var bad in new[] { payload with { Format = 2 }, payload with { Product = "Other" },
                payload with { Sha256 = "bad" }, payload with { ExeSha256 = new string('Z',64) },
                payload with { Size = 0 }, payload with { ExeSize = -1 },
                payload with { Size = UpdateRelease.MaxArchive + 1 }, payload with { ExeSize = UpdateRelease.MaxExecutable + 1 } })
                Throws<InvalidDataException>(() => UpdateRelease.Verify(Sign(bad), key));
        });
        Run("Only canonical stable three-part release versions are accepted", () =>
        {
            foreach (var invalid in new[] { "v1.2.3", "1.2", "1.2.3.4", "1.02.3", "1.2.3-beta", " 1.2.3", "1.2.3/..",
                "1.65535.10", "-1.0.0", "1.+2.3", "1.2.3\n" })
                Throws<InvalidDataException>(() => UpdateRelease.Verify(Sign(payload with { Version = invalid }), key));
            True(UpdateRelease.Verify(Sign(payload with { Version = "1.10.0" }), key).Version > new Version(1, 9, 9));
        });
        Run("Manifest size, duplicate and unknown fields and malformed base64 rejected", () =>
        {
            foreach (byte[] bad in new byte[][] { [], new byte[UpdateRelease.MaxManifest+1], "null"u8.ToArray(),
                "{\"payload\":\"*\",\"signature\":\"bad\"}"u8.ToArray(),
                "{\"payload\":\"\",\"signature\":null}"u8.ToArray(),
                Encoding.UTF8.GetBytes("{\"url\":\"file:///bad\"," + Encoding.UTF8.GetString(signed)[1..]),
                Encoding.UTF8.GetBytes("{\"signature\":\"\"," + Encoding.UTF8.GetString(signed)[1..]) })
                Throws<InvalidDataException>(() => UpdateRelease.Verify(bad, key));
        });
        Run("Manual download refuses reinstall or downgrade before HTTP and file I/O", () =>
        {
            foreach (var version in new[] { "0.1.0", UpdateRelease.Installed.ToString() })
            {
                var old = UpdateRelease.Verify(Sign(payload with { Version = version }), key);
                Throws<InvalidDataException>(() => UpdateClient.DownloadAsync(old, "", "", new Progress<int>(), default)
                    .GetAwaiter().GetResult());
            }
        });
        Run("Fixed repository, exact GitHub hosts, HTTPS only, no userinfo, repo escapes or alternate ports", () =>
        {
            const string uri = "https://github.com/gubamiii/d5-monitor/releases/download/v1.2.0/D5Monitor-win-x64.zip";
            True(UpdateClient.Allowed(new Uri(uri)));
            True(UpdateClient.Allowed(new Uri("https://release-assets.githubusercontent.com/github-production-release-asset/x?sig=example")));
            foreach (string bad in new[] { "http://github.com/", uri.Replace("https://","http://"),
                uri.Replace("github.com","user@github.com"), uri.Replace("github.com","github.com:123"),
                uri.Replace("gubamiii", "different"), uri.Replace("v1.2.0","v4.0"), uri + "?next=evil",
                "https://release-assets.githubusercontent.com.example.invalid/path", "https://localhost/",
                "https://objects.githubusercontent.com:4443/", "file:///C:/test", "https://github.com/other/action" })
                True(!UpdateClient.Allowed(new Uri(bad)), bad);
        });
        static HttpResponseMessage Redirect(string to) =>
            new(HttpStatusCode.Redirect) { Headers = { Location = new Uri(to, UriKind.RelativeOrAbsolute) } };
        static byte[] Read(FakeHandler handler, CancellationToken token = default)
        {
            using var client = new HttpClient(handler);
            return UpdateClient.ReadManifestAsync(client, token).GetAwaiter().GetResult();
        }
        Run("Anonymous GitHub latest redirect to versioned path and CDN", () =>
        {
            var handler = new FakeHandler(req => req.RequestUri!.Host switch
            {
                "github.com" when req.RequestUri.AbsolutePath.EndsWith("/latest/download/" + UpdateRelease.Manifest) =>
                    Redirect("/gubamiii/d5-monitor/releases/download/v1.2.0/D5Monitor-update.json"),
                "github.com" => Redirect("https://release-assets.githubusercontent.com/asset?dummy=1"),
                _ => new(HttpStatusCode.OK) { Content = new ByteArrayContent(signed) }
            });
            True(Read(handler).SequenceEqual(signed));
            Eq(3, handler.Calls);
        });
        Run("Redirects are rejected before contacting untrusted hosts and capped on loops", () =>
        {
            var handler = new FakeHandler(_ => Redirect("https://example.invalid/evil"));
            Throws<InvalidDataException>(() => Read(handler));
            Eq(1,handler.Calls);
            var loop = new FakeHandler(req => Redirect(req.RequestUri!.AbsoluteUri));
            Throws<InvalidDataException>(() => Read(loop));
            Eq(5,loop.Calls);
        });
        Run("Empty, large, partial and missing responses and cancellation", () =>
        {
            foreach (var size in new[] { 0, UpdateRelease.MaxManifest + 1 })
                Throws<InvalidDataException>(() => Read(new FakeHandler(_ =>
                    new(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[size]) })));
            foreach (var status in new[] { HttpStatusCode.PartialContent, HttpStatusCode.NotFound, HttpStatusCode.Forbidden })
                Throws<HttpRequestException>(() => Read(new FakeHandler(_ => new(status))));
            Throws<OperationCanceledException>(() => Read(new FakeHandler(_ => throw new Exception()), new CancellationToken(true)));
        });
        Run("Streaming checks reject truncation, surplus, hash tampering and interrupted reads", () =>
        {
            byte[] Copy(int size, string digest, CancellationToken token = default)
            {
                using var input = new MemoryStream(exe);
                using var output = new MemoryStream();
                UpdateClient.CopyCheckedAsync(input, output, size, digest, null, token).GetAwaiter().GetResult();
                return output.ToArray();
            }
            True(Copy(exe.Length,hash).SequenceEqual(exe));
            Throws<InvalidDataException>(() => Copy(exe.Length-1, hash));
            Throws<InvalidDataException>(() => Copy(exe.Length+1, hash));
            Throws<InvalidDataException>(() => Copy(exe.Length, new string('0',64)));
            Throws<OperationCanceledException>(() => Copy(exe.Length, hash, new CancellationToken(true)));
        });
        string Unpack(UpdateRelease release, params string[] entries)
        {
            string dir = Folder("unpack");
            var file = Path.Combine(dir, "next.exe");
            using var data = new MemoryStream();
            using (var zip = new ZipArchive(data, ZipArchiveMode.Create, true))
                foreach (var name in entries) { using var stream = zip.CreateEntry(name).Open(); stream.Write(exe); }
            data.Position = 0;
            UpdateClient.ExtractAsync(data, file, release, default).GetAwaiter().GetResult();
            return file;
        }
        Run("Only the expected EXE is extracted, never a path from the archive", () =>
        {
            var path = Unpack(valid, UpdateRelease.Executable, "../escape.txt", "a/side.dll", "profile.json");
            Eq(hash, Digest(path));
            Eq(1, Directory.GetFiles(Path.GetDirectoryName(path)!).Length);
            True(!File.Exists(Path.Combine(Sandbox, "escape.txt")));
        });
        Run("Ambiguous, missing, oversized or altered executable rejected", () =>
        {
            Throws<InvalidDataException>(() => Unpack(valid, "helper.exe"));
            Throws<InvalidDataException>(() => Unpack(valid, UpdateRelease.Executable, "d5monitor.EXE"));
            foreach (var invalid in new[] { payload with { ExeSha256 = new string('F',64) }, payload with { ExeSize = 1 } })
                Throws<InvalidDataException>(() => Unpack(UpdateRelease.Verify(Sign(invalid), key), UpdateRelease.Executable));
        });
    }
}
