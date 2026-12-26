using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using RonMods.Contracts;

namespace RonMods.Updates;

/// <summary>
/// update.json, published beside each release and inside its zip, with the author's signature in update.json.sig. The
/// signature covers the bytes of the file, and the file has the hash of the program, so nothing else has to be trusted:
/// not the website, not a mirror, not whoever passed the zip on.
/// </summary>
internal sealed record ReleaseInfo(string Version, long Size, string Sha256, long PackageSize, string? NotesZh, string? NotesEn)
{
    public const string FileName = "update.json";
    public const string SignatureName = "update.json.sig";
    public const int MaxBytes = 64 * 1024;

    /// <summary>ECDSA P-256. The private key is not in this repository.</summary>
    public const string PublicKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEjqab1KBktXsE7jja5mcgEo5oOp1hcqh4xLV3JEdS31nAz1JVyuNGbSzAsqFr0is+Io18doLQUe2qmCbyQoUIBA==";

    [JsonIgnore] public Version Number => System.Version.Parse(Version);
    [JsonIgnore] public string Notes => (Language.IsEnglish ? NotesEn : NotesZh) ?? string.Empty;
    [JsonIgnore] public string PackageName => $"Mirrorgun-{Version}-win-x64.zip";

    public ProgramRelease ToRelease() => new(Version, Notes);

    /// <returns>Null when the signature is not the author's or the content makes no sense.</returns>
    public static ReleaseInfo? Read(byte[] json, byte[] signature, string publicKey)
    {
        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
            var sig = Convert.FromBase64String(System.Text.Encoding.ASCII.GetString(signature).Trim());
            if (!key.VerifyData(json, sig, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence)) return null;
            var info = JsonSerializer.Deserialize(json, ReleaseJson.Default.ReleaseInfo);
            return info is { Size: > 0 and <= 512L << 20, PackageSize: >= 0, Sha256.Length: 64 } && System.Version.TryParse(info.Version, out var v) && v.Build >= 0 && v.Revision < 0 ? info : null;
        }
        catch (Exception e) when (e is JsonException or FormatException or CryptographicException or ArgumentException) { return null; }
    }
}

/// <summary>What the last looks and starts led to. Losing it does no harm.</summary>
/// <param name="RollBack">The failed version could not be taken away yet, because something held its file. The old program is still beside it.</param>
internal sealed record UpdateMemory(DateTimeOffset? CheckedAt, string? Failed, bool FailedShown, string? Installed, bool RollBack = false);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(ReleaseInfo))]
[JsonSerializable(typeof(UpdateMemory))]
internal sealed partial class ReleaseJson : JsonSerializerContext;
