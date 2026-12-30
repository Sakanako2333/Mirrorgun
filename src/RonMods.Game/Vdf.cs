using System.Text;

namespace RonMods.Game;

/// <summary>One value in Valve's text key/value format: either a text, or a block of named children.</summary>
internal sealed class VdfNode
{
    private readonly List<KeyValuePair<string, VdfNode>>? _children;

    private VdfNode(string? value, List<KeyValuePair<string, VdfNode>>? children) => (Value, _children) = (value, children);

    /// <summary>Null for a block.</summary>
    public string? Value { get; }

    public bool IsBlock => _children is not null;

    /// <summary>In file order. Keys may repeat.</summary>
    public IReadOnlyList<KeyValuePair<string, VdfNode>> Children => _children ?? (IReadOnlyList<KeyValuePair<string, VdfNode>>)[];

    public static VdfNode Text(string value) => new(value, null);

    public static VdfNode Block() => new(null, []);

    public void Add(string key, VdfNode child) => _children?.Add(new(key, child));

    /// <summary>First child with that name. Steam changed the capitalisation of several keys over the years.</summary>
    public VdfNode? Child(string key)
    {
        foreach (var (name, node) in Children)
            if (string.Equals(name, key, StringComparison.OrdinalIgnoreCase)) return node;
        return null;
    }

    /// <summary>The file ended inside of a block: somebody was still writing it.</summary>
    public bool IsCut { get; set; }

    public string? TextOf(string key) => Child(key)?.Value;
}

/// <summary>
/// Reader for libraryfolders.vdf and appmanifest_*.acf. It never fails: Steam rewrites these files while it runs and
/// other tools edit them, so whatever can be understood is returned and the rest is skipped.
/// </summary>
internal static class Vdf
{
    private const int MaxDepth = 64;
    private const int MaxFileBytes = 8 * 1024 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private enum Token
    {
        Open,
        Close,
        Quoted,
        Bare,
    }

    /// <summary>Null when the file is missing, locked, unreadable or absurdly large.</summary>
    public static VdfNode? Load(string path, int ansiCodePage)
    {
        try
        {
            // Steam may be writing the file at this moment; do not make either side fail.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > MaxFileBytes) return null;
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            return Parse(Decode(bytes, ansiCodePage));
        }
        catch (Exception e) when (PathText.IsExpectedError(e))
        {
            return null;
        }
    }

    /// <summary>Steam writes UTF-8. Anything else is read with the given code page so that the ASCII parts still survive.</summary>
    public static string Decode(ReadOnlySpan<byte> bytes, int ansiCodePage)
    {
        if (bytes.StartsWith<byte>([0xEF, 0xBB, 0xBF])) bytes = bytes[3..];
        else if (bytes.StartsWith<byte>([0xFF, 0xFE])) return Encoding.Unicode.GetString(bytes[2..]);
        else if (bytes.StartsWith<byte>([0xFE, 0xFF])) return Encoding.BigEndianUnicode.GetString(bytes[2..]);

        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return (AnsiEncoding(ansiCodePage) ?? Encoding.Latin1).GetString(bytes);
        }
    }

    private static Encoding? AnsiEncoding(int codePage)
    {
        if (codePage is <= 0 or 65001) return null;
        try
        {
            return CodePagesEncodingProvider.Instance.GetEncoding(codePage);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Returns a block that holds the top-level keys of the text.</summary>
    public static VdfNode Parse(string text)
    {
        var root = VdfNode.Block();
        var open = new Stack<VdfNode>();
        var current = root;
        string? key = null;
        var position = 0;
        while (Next(text, ref position, out var kind, out var token))
        {
            switch (kind)
            {
                case Token.Open:
                    if (open.Count >= MaxDepth) { root.IsCut = true; return root; }
                    var block = VdfNode.Block();
                    current.Add(key ?? string.Empty, block);
                    key = null;
                    open.Push(current);
                    current = block;
                    break;

                case Token.Close:
                    if (key is not null) current.Add(key, VdfNode.Text(string.Empty));
                    key = null;
                    if (open.Count > 0) current = open.Pop();
                    break;

                case Token.Bare when token.Length > 1 && token[0] == '[' && token[^1] == ']':
                    // A platform condition such as [$WIN32].
                    break;

                default:
                    if (key is null)
                    {
                        key = token;
                    }
                    else
                    {
                        current.Add(key, VdfNode.Text(token));
                        key = null;
                    }

                    break;
            }
        }

        if (key is not null) current.Add(key, VdfNode.Text(string.Empty));
        root.IsCut = open.Count > 0;
        return root;
    }

    private static bool Next(string text, ref int position, out Token kind, out string token)
    {
        kind = Token.Bare;
        token = string.Empty;
        while (true)
        {
            while (position < text.Length && (char.IsWhiteSpace(text[position]) || text[position] is '\0' or '\uFEFF')) position++;
            if (position + 1 >= text.Length || text[position] != '/' || text[position + 1] != '/') break;
            var lineEnd = text.IndexOf('\n', position);
            position = lineEnd < 0 ? text.Length : lineEnd + 1;
        }

        if (position >= text.Length) return false;
        switch (text[position])
        {
            case '{':
                position++;
                kind = Token.Open;
                return true;
            case '}':
                position++;
                kind = Token.Close;
                return true;
            case '"':
                position++;
                kind = Token.Quoted;
                token = ReadQuoted(text, ref position);
                return true;
        }

        var start = position;
        while (position < text.Length && !char.IsWhiteSpace(text[position]) && text[position] is not ('{' or '}' or '"')) position++;
        token = text[start..position];
        return true;
    }

    private static string ReadQuoted(string text, ref int position)
    {
        var builder = new StringBuilder();
        while (position < text.Length)
        {
            var c = text[position++];
            if (c == '"') break;

            // Steam doubles every backslash. Only \\ and \" are decoded: a path that some other tool wrote with
            // single backslashes ("D:\new") then still reads correctly instead of gaining a line break.
            if (c == '\\' && position < text.Length && text[position] is ('\\' or '"')) c = text[position++];
            builder.Append(c);
        }

        return builder.ToString();
    }
}
