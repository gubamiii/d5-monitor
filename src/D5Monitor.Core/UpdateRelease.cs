using System.Security.Cryptography;
using System.Text.Json;

namespace D5Monitor.Core;

// Only an authenticated release can decide which bytes may replace D5Monitor.exe.
// No executable names, commands, folders or URLs come from the network.
internal sealed class UpdateRelease
{
    internal const int MaxManifest = 8192;
    internal const int MaxArchive = 192 * 1024 * 1024;
    internal const int MaxExecutable = 256 * 1024 * 1024;
    internal const string Executable = "D5Monitor.exe";
    internal const string Archive = "D5Monitor-win-x64.zip";
    internal const string Manifest = "D5Monitor-update.json";
    internal const string Product = "D5Monitor-win-x64";
    internal sealed record Envelope(byte[] Payload, byte[] Signature);
    internal sealed record Payload(int Format, string Product, string Version,
        int Size, string Sha256, int ExeSize, string ExeSha256);

    internal static Version Installed { get; } = new(typeof(UpdateRelease).Assembly.GetName().Version!.ToString(3));
    internal Version Version { get; }
    internal int Size { get; }
    internal string Sha256 { get; }
    internal int ExeSize { get; }
    internal string ExeSha256 { get; }
    internal ReadOnlyMemory<byte> Proof { get; }

    UpdateRelease(Version version, Payload payload, ReadOnlySpan<byte> proof)
    {
        Version = version;
        Size = payload.Size;
        Sha256 = payload.Sha256;
        ExeSize = payload.ExeSize;
        ExeSha256 = payload.ExeSha256;
        Proof = proof.ToArray();
    }

    internal static UpdateRelease Verify(ReadOnlySpan<byte> data)
    {
        using var stream = typeof(UpdateRelease).Assembly.GetManifestResourceStream("D5Monitor.UpdatePublicKey")
            ?? throw Invalid();
        using var reader = new StreamReader(stream);
        var key = Convert.FromBase64String(reader.ReadToEnd().Trim());
        using var verifier = ECDsa.Create();
        verifier.ImportSubjectPublicKeyInfo(key, out int used);
        if (used != key.Length || verifier.KeySize != 256) throw Invalid();
        return Verify(data, verifier);
    }

    internal static UpdateRelease Verify(ReadOnlySpan<byte> data, ECDsa verifier)
    {
        if (data.Length is 0 or > MaxManifest) throw Invalid();
        try
        {
            var proof = JsonFile.Decode<Envelope>(data);
            if (proof.Signature.Length != 64 || !verifier.VerifyData(proof.Payload, proof.Signature,
                HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)) throw Invalid();
            var value = JsonFile.Decode<Payload>(proof.Payload);
            if (value.Format != 1 || value.Product != Product || !ValidVersion(value.Version, out var version)
                || value.Size is <= 0 or > MaxArchive || value.ExeSize is <= 0 or > MaxExecutable
                || !ValidHash(value.Sha256) || !ValidHash(value.ExeSha256)) throw Invalid();
            return new UpdateRelease(version!, value, data);
        }
        catch (Exception ex) when (ex is JsonException or CryptographicException or FormatException or InputException)
        { throw Invalid(); }
    }

    internal static bool ValidVersion(string text, out Version? version) =>
        Version.TryParse(text, out version) && version.Revision == -1 && version.Build >= 0
        && version.Major < 65535 && version.Minor < 65535 && version.Build < 65535
        && version.ToString() == text;

    static bool ValidHash(string hash) => hash.Length == 64 && hash.All(char.IsAsciiHexDigitUpper);

    internal static InvalidDataException Invalid() =>
        new("Не удалось подтвердить подлинность обновления.");
}
