using System.Text;

namespace RonMods.EndToEnd.Tests;

/// <summary>Writes a list of files the way Steam keeps them in depotcache.</summary>
public static class DepotLists
{
    public static byte[] Build(uint depot, ulong version, IEnumerable<(string Path, long Size)> files, bool encrypted = false, bool ends = true)
    {
        var payload = new MemoryStream();
        var folders = new HashSet<string>();
        foreach (var (path, size) in files)
        {
            var windows = path.Replace('/', '\\');
            if (windows.LastIndexOf('\\') is > 0 and var at && folders.Add(windows[..at])) Message(payload, 1, m => { Text(m, 1, windows[..at]); Number(m, 2, 0); Number(m, 3, 64); });
            Message(payload, 1, m =>
            {
                Text(m, 1, windows);
                Number(m, 2, (ulong)size);
                Number(m, 3, 0);
                Bytes(m, 4, new byte[20]);
                Bytes(m, 5, new byte[20]);
                // One chunk: its hash, a fixed checksum, an offset and two sizes.
                Message(m, 6, c => { Bytes(c, 1, new byte[20]); Varint(c, (2 << 3) | 5); c.Write(new byte[4]); Number(c, 3, 0); Number(c, 4, (ulong)size); Number(c, 5, (ulong)size); });
            });
        }
        var about = new MemoryStream();
        Number(about, 1, depot);
        Number(about, 2, version);
        Number(about, 3, 1_796_000_000);
        Number(about, 4, encrypted ? 1u : 0u);

        var all = new MemoryStream();
        Block(all, 0x71F617D0, payload.ToArray());
        Block(all, 0x1F4812BE, about.ToArray());
        Block(all, 0x1B81B817, [10, 2, 1, 2]);
        if (ends) all.Write(BitConverter.GetBytes(0x32C415ABu));
        return all.ToArray();
    }

    private static void Block(Stream to, uint kind, byte[] data)
    {
        to.Write(BitConverter.GetBytes(kind));
        to.Write(BitConverter.GetBytes(data.Length));
        to.Write(data);
    }

    private static void Varint(Stream to, ulong value)
    {
        for (; value >= 0x80; value >>= 7) to.WriteByte((byte)(value | 0x80));
        to.WriteByte((byte)value);
    }

    private static void Number(Stream to, int field, ulong value) { Varint(to, (ulong)field << 3); Varint(to, value); }
    private static void Bytes(Stream to, int field, byte[] value) { Varint(to, ((ulong)field << 3) | 2); Varint(to, (ulong)value.Length); to.Write(value); }
    private static void Text(Stream to, int field, string value) => Bytes(to, field, Encoding.UTF8.GetBytes(value));

    private static void Message(Stream to, int field, Action<Stream> write)
    {
        var inside = new MemoryStream();
        write(inside);
        Bytes(to, field, inside.ToArray());
    }
}
