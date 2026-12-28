namespace RonMods.Nexus;

/// <summary>A command line as Windows keeps it for a kind of link: "C:\Program Files\Vortex\Vortex.exe" "-d" "%1".</summary>
internal sealed record OpenCommand(string Program, IReadOnlyList<string> Arguments)
{
    /// <summary>Null when it does not name a program or has no place for the link.</summary>
    public static OpenCommand? Parse(string? text)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        string program, rest;
        if (text[0] == '"')
        {
            var end = text.IndexOf('"', 1);
            if (end < 2) return null;
            (program, rest) = (text[1..end], text[(end + 1)..]);
        }
        else
        {
            // Without quotes the folder may still contain spaces.
            var end = text.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (end < 1) return null;
            (program, rest) = (text[..(end + 4)], text[(end + 4)..]);
        }
        var arguments = Split(rest);
        return arguments.Any(HasPlace) ? new OpenCommand(program, arguments) : null;
    }

    public IReadOnlyList<string> For(string link) => [.. Arguments.Select(a => a.Replace("%1", link, StringComparison.Ordinal).Replace("%L", link, StringComparison.OrdinalIgnoreCase))];

    private static bool HasPlace(string argument) => argument.Contains("%1", StringComparison.Ordinal) || argument.Contains("%L", StringComparison.OrdinalIgnoreCase);

    private static List<string> Split(string text)
    {
        var result = new List<string>();
        for (var i = 0; i < text.Length;)
        {
            if (text[i] == ' ') { i++; continue; }
            var quoted = text[i] == '"';
            var start = quoted ? i + 1 : i;
            var end = text.IndexOf(quoted ? '"' : ' ', start);
            if (end < 0) end = text.Length;
            result.Add(text[start..end]);
            i = end + 1;
        }
        return result;
    }
}
