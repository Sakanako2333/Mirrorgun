using System.Text;

namespace RonMods.EndToEnd.Tests;

/// <summary>
/// Small file contents that are random but reproducible, and that carry a readable label so a person (or a failing
/// assertion) can tell which variant of a file is lying in the game folder.
/// </summary>
internal static class Content
{
    public const string Tag = "|ronmods-sandbox|";

    private static readonly string[] TextExtensions = [".ini", ".txt", ".lua", ".md", ".log", ".json", ".xml", ".csv"];

    /// <param name="label">Unique description of this file; part of the bytes.</param>
    /// <param name="size">Exact size in bytes, or null for a size derived from the label (roughly 300 to 1900 bytes).</param>
    public static byte[] Bytes(string fileName, string label, int seed, int? size = null)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        var random = new SplitMix64(Fnv1a(label) ^ ((ulong)(uint)seed * 0x9E3779B97F4A7C15UL));
        var total = size ?? 300 + (int)(random.Next() % 1600);
        return TextExtensions.Contains(extension) ? Text(label, random, total) : Binary(extension, label, random, total);
    }

    /// <summary>The label inside generated content, or a short hex dump for anything else.</summary>
    public static string Describe(ReadOnlySpan<byte> content)
    {
        var head = content[..Math.Min(content.Length, 4096)];
        var tag = Encoding.ASCII.GetBytes(Tag);
        var start = head.IndexOf(tag);
        if (start >= 0)
        {
            var rest = head[(start + tag.Length)..];
            var end = rest.IndexOf((byte)'|');
            if (end > 0) return Encoding.UTF8.GetString(rest[..end]);
        }
        return content.Length == 0 ? "(empty)" : "hex " + Convert.ToHexString(content[..Math.Min(content.Length, 12)]);
    }

    private static byte[] Binary(string extension, string label, SplitMix64 random, int total)
    {
        byte[] magic = extension switch
        {
            ".bank" => [.. "RIFF"u8, 0x40, 0x1F, 0x00, 0x00, .. "FEV FMT "u8],
            ".mp4" => [0x00, 0x00, 0x00, 0x18, .. "ftypmp42"u8, 0x00, 0x00, 0x00, 0x00],
            ".ogg" => [.. "OggS"u8, 0x00, 0x02],
            ".wav" => [.. "RIFF"u8, 0x24, 0x08, 0x00, 0x00, .. "WAVEfmt "u8],
            ".sav" => [.. "GVAS"u8, 0x03, 0x00, 0x00, 0x00],
            ".uasset" or ".umap" => [0xC1, 0x83, 0x2A, 0x9E, 0xF8, 0xFF, 0xFF, 0xFF],
            ".exe" or ".dll" => [.. "MZ"u8, 0x90, 0x00],
            ".jpg" => [0xFF, 0xD8, 0xFF, 0xE0],
            ".png" => [0x89, .. "PNG"u8, 0x0D, 0x0A, 0x1A, 0x0A],
            _ => [],
        };
        var text = Encoding.UTF8.GetBytes(Tag + label + "|");
        var result = new byte[Math.Max(total, magic.Length + text.Length + 8)];
        magic.CopyTo(result, 0);
        text.CopyTo(result, magic.Length);
        for (var i = magic.Length + text.Length; i < result.Length; i++) result[i] = (byte)random.Next();
        return result;
    }

    private static byte[] Text(string label, SplitMix64 random, int total)
    {
        var builder = new StringBuilder();
        builder.Append("; ").Append(Tag).Append(label).Append("|\r\n[SandboxContent]\r\n");
        var line = 0;
        while (Encoding.UTF8.GetByteCount(builder.ToString()) < total)
            builder.Append("Key").Append(line++).Append('=').Append(random.Next().ToString("x16")).Append("\r\n");
        var bytes = Encoding.UTF8.GetBytes(builder.ToString());
        return bytes.Length == total ? bytes : bytes.AsSpan(0, Math.Max(total, Encoding.UTF8.GetByteCount(Tag + label) + 4)).ToArray();
    }

    public static ulong Fnv1a(string text)
    {
        var hash = 0xcbf29ce484222325UL;
        foreach (var b in Encoding.UTF8.GetBytes(text))
        {
            hash ^= b;
            hash *= 0x00000100000001b3UL;
        }
        return hash;
    }
}

/// <summary>Own generator so the content does not change with the runtime's Random implementation.</summary>
internal sealed class SplitMix64(ulong seed)
{
    private ulong _state = seed;

    public ulong Next()
    {
        var z = _state += 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    /// <summary>Uniform in [0, bound).</summary>
    public int Next(int bound) => (int)(Next() % (ulong)bound);

    public double NextDouble() => (Next() >> 11) * (1.0 / (1UL << 53));
}
