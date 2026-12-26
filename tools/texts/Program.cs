using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

// Finds the Chinese texts of the program and compares them with Texts/en/*.json. Run in the project folder:
//   check           texts without Tr/Trf, without a translation, or with a translation that does not fit; exit code 1 if any
//   wrap            puts Tr(...) / Trf(...) around texts in C# files and {l:Tr '...'} into XAML
//   joints          pieces of messages that seem to need a space in English; to be read by a person
//   export <file>   writes the texts without a translation, with the source line, grouped by project
// A line with the comment "zh only" is left alone: names on disk, texts of the log, words recognised in files of mods.

var command = args.FirstOrDefault() ?? "check";
var texts = new List<Found>();
var problems = new List<string>();
foreach (var file in Directory.EnumerateFiles("src", "*.*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
{
    var path = file.Replace('\\', '/');
    if (path.Contains("/obj/") || path.Contains("/bin/") || Source.Skipped.Contains(Path.GetFileName(path))) continue;
    if (path.EndsWith(".cs")) Source.CSharp(path, command == "wrap", texts, problems);
    else if (path.EndsWith(".axaml")) Source.Xaml(path, command == "wrap", texts, problems);
}
var english = new Dictionary<string, (string Text, string File)>();
foreach (var file in Directory.EnumerateFiles("src/RonMods.Contracts/Texts/en", "*.json").Order(StringComparer.Ordinal))
    foreach (var (key, value) in JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file))!)
    {
        if (english.TryGetValue(key, out var other) && other.Text != value) problems.Add($"{file}: other translation than in {other.File}: {key}");
        english[key] = (value, file);
    }
var used = texts.Select(t => t.Key).ToHashSet();
foreach (var (key, (text, file)) in english)
{
    if (!used.Contains(key)) problems.Add($"{file}: not used any more: {key}");
    if (Source.Zh(text)) problems.Add($"{file}: still Chinese: {text}");
    static HashSet<string> Holes(string s) => Regex.Matches(s.Replace("{{", "").Replace("}}", ""), @"\{(\d+)").Select(m => m.Groups[1].Value).ToHashSet();
    if (!Holes(text).IsSubsetOf(Holes(key))) problems.Add($"{file}: value that does not exist: {text}");
    foreach (var lost in Holes(key).Except(Holes(text))) problems.Add($"{file}: value {{{lost}}} is not shown: {key}  ->  {text}");
    if (Regex.IsMatch(text, @"\{\d+\|[^|}]*(\}|\|[^|}]*\|)")) problems.Add($"{file}: needs two words: {text}");
}
if (command == "joints")
{
    foreach (var file in Directory.EnumerateFiles("src", "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains("/obj/") && !f.Contains("Demo") && !Source.Skipped.Contains(Path.GetFileName(f))).Order(StringComparer.Ordinal))
        Source.Joints(file, key => english.TryGetValue(key, out var found) ? found.Text : key);
    return 0;
}
var missing = texts.Where(t => !english.ContainsKey(t.Key)).DistinctBy(t => t.Key).ToList();
if (command == "export")
{
    var groups = missing.GroupBy(t => t.File.Split('/')[1]["RonMods.".Length..]).ToDictionary(g => g.Key, g => g.Select(t => new { zh = t.Key, at = $"{t.File["src/RonMods.".Length..]}:{t.Line}", source = t.Context }).ToList());
    File.WriteAllText(args[1], JsonSerializer.Serialize(groups, new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
    foreach (var (name, list) in groups) Console.WriteLine($"{name}: {list.Count}, {list.Sum(t => t.zh.Length)} characters");
}
else foreach (var t in missing) problems.Add($"{t.File}:{t.Line}: no translation: {t.Key}");
foreach (var p in problems) Console.WriteLine(p);
Console.WriteLine($"{used.Count} texts, {missing.Count} without a translation, {problems.Count} problems");
return problems.Count == 0 ? 0 : 1;

internal sealed record Found(string Key, string File, int Line, string Context);

internal static class Source
{
    /// <summary>The log and the crash file are for the developer.</summary>
    public static readonly HashSet<string> Skipped = ["LogProxy.cs", "ActivityLog.cs", "CrashLog.cs"];
    private const string Mark = "zh only";

    public static bool Zh(string s) => Regex.IsMatch(s, @"[\u3400-\u9fff\u3000-\u303f\uff01-\uff5e]");

    public static void CSharp(string path, bool wrap, List<Found> texts, List<string> problems)
    {
        var code = File.ReadAllText(path);
        var tree = CSharpSyntaxTree.ParseText(code, new CSharpParseOptions(LanguageVersion.Preview));
        var source = tree.GetText();
        var seen = new HashSet<TextSpan>();
        var edits = new List<TextChange>();
        foreach (var leaf in tree.GetRoot().DescendantNodes().OfType<ExpressionSyntax>().Where(IsText))
        {
            var top = leaf;
            while (top.Parent is BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AddExpression } sum && OnlyTexts(sum) || top.Parent is ParenthesizedExpressionSyntax && top.Parent.Parent is BinaryExpressionSyntax) top = (ExpressionSyntax)top.Parent;
            if (!seen.Add(top.Span) || !Leaves(top).Any(l => Zh(Own(l)))) continue;
            var line = source.Lines.GetLineFromPosition(top.SpanStart);
            var where = $"{path}:{line.LineNumber + 1}";
            if (line.ToString().Contains(Mark)) continue;
            var (key, holes) = Key(top);
            if (top.Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.Text: "Tr" or "Trf" } call } })
            {
                if (call.Identifier.Text == "Tr" && Leaves(top).Any(l => l is InterpolatedStringExpressionSyntax)) problems.Add($"{where}: Tr needs to be Trf");
                texts.Add(new Found(key, path, line.LineNumber + 1, Context(source, top)));
                continue;
            }
            if (top.Ancestors().Any(a => a is AttributeSyntax)) continue;
            if (top.Ancestors().FirstOrDefault(a => a is ConstantPatternSyntax or CaseSwitchLabelSyntax or ParameterSyntax or StatementSyntax or MemberDeclarationSyntax) is ConstantPatternSyntax or CaseSwitchLabelSyntax or ParameterSyntax)
            { problems.Add($"{where}: a text in a pattern or default value: {key}"); continue; }
            if (!wrap) { problems.Add($"{where}: without Tr: {key}"); continue; }
            var formatted = Leaves(top).Any(l => l is InterpolatedStringExpressionSyntax);
            edits.Add(new TextChange(new TextSpan(top.SpanStart, 0), formatted ? "Trf(" : "Tr("));
            edits.Add(new TextChange(new TextSpan(top.Span.End, 0), ")"));
            if (formatted)
                foreach (var plain in Leaves(top).OfType<LiteralExpressionSyntax>())
                {
                    if (plain.Token.Text.AsSpan().IndexOfAny('{', '}') >= 0) problems.Add($"{where}: braces, needs a look");
                    edits.Add(new TextChange(new TextSpan(plain.SpanStart, 0), "$"));
                }
            // Constants cannot be translated: a property, or a plain variable.
            if (top.Ancestors().OfType<FieldDeclarationSyntax>().FirstOrDefault() is { } field && field.Modifiers.FirstOrDefault(m => m.IsKind(SyntaxKind.ConstKeyword)) is { RawKind: not 0 } c1)
            {
                Once(edits, c1.Span, "static");
                Once(edits, field.Declaration.Variables[0].Initializer!.EqualsToken.Span, "=>");
            }
            else if (top.Ancestors().OfType<LocalDeclarationStatementSyntax>().FirstOrDefault() is { } local && local.Modifiers.FirstOrDefault(m => m.IsKind(SyntaxKind.ConstKeyword)) is { RawKind: not 0 } c2 && local.Declaration.Variables.Any(v => v.Initializer?.Value.Span.Contains(top.Span) == true))
                Once(edits, TextSpan.FromBounds(c2.SpanStart, local.Declaration.Type.Span.End), "var");
        }
        if (edits.Count > 0) Write(path, source.WithChanges(edits.OrderBy(e => e.Span.Start).ThenBy(e => e.NewText == ")" ? 0 : e.NewText == "$" ? 2 : 1)).ToString(), code);
    }

    public static void Joints(string path, Func<string, string> english)
    {
        var tree = CSharpSyntaxTree.ParseText(File.ReadAllText(path), new CSharpParseOptions(LanguageVersion.Preview));
        // The texts an expression can be, as far as they stand in it.
        IEnumerable<string> Texts(ExpressionSyntax e) => e switch
        {
            ParenthesizedExpressionSyntax p => Texts(p.Expression),
            ConditionalExpressionSyntax c => Texts(c.WhenTrue).Concat(Texts(c.WhenFalse)),
            SwitchExpressionSyntax s => s.Arms.SelectMany(a => Texts(a.Expression)),
            BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AddExpression } b => Texts(b.Left),
            InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.Text: "Tr" or "Trf" } } i when OnlyTexts(i.ArgumentList.Arguments[^1].Expression) => [english(Key(i.ArgumentList.Arguments[^1].Expression).Key)],
            _ => [],
        };
        IEnumerable<string> Ends(ExpressionSyntax e) => e is BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AddExpression } b ? Ends(b.Right) : e is ParenthesizedExpressionSyntax p ? Ends(p.Expression) : e is ConditionalExpressionSyntax c ? Ends(c.WhenTrue).Concat(Ends(c.WhenFalse)) : Texts(e);
        void Say(SyntaxNode at, string before, string after) => Console.WriteLine($"{path["src/RonMods.".Length..]}:{at.GetLocation().GetLineSpan().StartLinePosition.Line + 1}: …{(before.Length > 60 ? before[^60..] : before)} | {(after.Length > 60 ? after[..60] : after)}…");
        foreach (var sum in tree.GetRoot().DescendantNodes().OfType<BinaryExpressionSyntax>().Where(b => b.IsKind(SyntaxKind.AddExpression)))
        {
            var before = Ends(sum.Left).DefaultIfEmpty("?").ToList();
            foreach (var after in Texts(sum.Right))
                foreach (var b in before)
                    if (after.Length > 0 && b.Length > 0 && (char.IsLetterOrDigit(after[0]) || after[0] is '“' or '{' or '(') && !char.IsWhiteSpace(b[^1]) && b[^1] is not ('“' or '(')) Say(sum, b, after);
                    else if (after.Length > 0 && b.Length > 0 && char.IsWhiteSpace(after[0]) && b[^1] == ' ') Say(sum, b, after);
        }
        foreach (var add in tree.GetRoot().DescendantNodes().OfType<AssignmentExpressionSyntax>().Where(a => a.IsKind(SyntaxKind.AddAssignmentExpression)))
            foreach (var after in Texts(add.Right).Where(a => a.Length > 0 && (char.IsLetterOrDigit(a[0]) || a[0] is '“' or '{'))) Say(add, "+=", after);
        // Values inside a text: {0} right after a sentence, or a value that begins with a space after a space.
        foreach (var call in tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>().Where(i => i.Expression is IdentifierNameSyntax { Identifier.Text: "Trf" } && OnlyTexts(i.ArgumentList.Arguments[^1].Expression)))
        {
            var template = Texts(call).First();
            var holes = Leaves(call.ArgumentList.Arguments[^1].Expression).OfType<InterpolatedStringExpressionSyntax>().SelectMany(i => i.Contents.OfType<InterpolationSyntax>()).ToList();
            for (var n = 0; n < holes.Count; n++)
            {
                var at = template.IndexOf("{" + n + "}", StringComparison.Ordinal);
                if (at < 0) continue;
                var before = template[..at];
                foreach (var value in Texts(holes[n].Expression).Where(v => v.Length > 0))
                    if (at > 0 && (char.IsLetterOrDigit(before[^1]) || before[^1] is '.' or ',' or ';' or ':' or '”') && !char.IsWhiteSpace(value[0]) && value[0] is not ('.' or ',' or ';' or ')')) Say(call, before, value);
                    else if (at > 0 && char.IsWhiteSpace(before[^1]) && char.IsWhiteSpace(value[0]) || at == 0 && value[0] == ' ') Say(call, before, value);
                    else if (at + 3 < template.Length && char.IsLetterOrDigit(template[at + 3]) && value[^1] != ' ') Say(call, value, template[(at + 3)..]);
                    else if (at + 3 < template.Length && template[at + 3] == '.' && value[^1] == '.') Say(call, value, template[(at + 3)..]);
            }
        }
    }

    private static void Once(List<TextChange> edits, TextSpan span, string text) { if (!edits.Any(e => e.Span == span)) edits.Add(new TextChange(span, text)); }

    private static bool IsText(ExpressionSyntax e) => e is InterpolatedStringExpressionSyntax || e.IsKind(SyntaxKind.StringLiteralExpression);
    private static bool OnlyTexts(ExpressionSyntax e) => IsText(e) || e is ParenthesizedExpressionSyntax p && OnlyTexts(p.Expression) || e is BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AddExpression } b && OnlyTexts(b.Left) && OnlyTexts(b.Right);
    private static IEnumerable<ExpressionSyntax> Leaves(ExpressionSyntax e) => e switch
    {
        ParenthesizedExpressionSyntax p => Leaves(p.Expression),
        BinaryExpressionSyntax b => Leaves(b.Left).Concat(Leaves(b.Right)),
        _ => [e],
    };

    private static string Own(ExpressionSyntax leaf) => leaf is InterpolatedStringExpressionSyntax i ? string.Concat(i.Contents.OfType<InterpolatedStringTextSyntax>().Select(t => t.TextToken.ValueText)) : ((LiteralExpressionSyntax)leaf).Token.ValueText;

    private static (string Key, int Holes) Key(ExpressionSyntax top)
    {
        var (key, holes) = (new StringBuilder(), 0);
        var formatted = Leaves(top).Any(l => l is InterpolatedStringExpressionSyntax);
        foreach (var leaf in Leaves(top))
        {
            if (leaf is LiteralExpressionSyntax plain) { key.Append(formatted ? plain.Token.ValueText.Replace("{", "{{").Replace("}", "}}") : plain.Token.ValueText); continue; }
            foreach (var part in ((InterpolatedStringExpressionSyntax)leaf).Contents)
                if (part is InterpolatedStringTextSyntax t) key.Append(t.TextToken.ValueText.Replace("{{", "{").Replace("}}", "}").Replace("{", "{{").Replace("}", "}}"));
                else key.Append('{').Append(holes++).Append('}');
        }
        return (key.ToString(), holes);
    }

    private static string Context(SourceText source, SyntaxNode node)
    {
        var statement = node.Ancestors().FirstOrDefault(a => a is StatementSyntax or MemberDeclarationSyntax or SwitchExpressionArmSyntax) ?? node;
        var text = Regex.Replace(source.ToString(statement.Span), @"\s+", " ");
        if (text.Length <= 420) return text;
        var line = source.Lines.GetLineFromPosition(node.SpanStart).LineNumber;
        return Regex.Replace(string.Join(" ", Enumerable.Range(Math.Max(0, line - 1), 3).Where(l => l < source.Lines.Count).Select(l => source.Lines[l].ToString())), @"\s+", " ");
    }

    private static readonly Regex Attribute = new("(?<name>[\\w.:]+)=\"(?<value>[^\"]*)\"");
    private static readonly Regex Call = new(@"\{l:Tr '((?:[^'\\]|\\.)*)'\}");

    public static void Xaml(string path, bool wrap, List<Found> texts, List<string> problems)
    {
        var code = File.ReadAllText(path);
        var plain = Regex.Replace(code, "<!--.*?-->", m => Regex.Replace(m.Value, @"[^\n]", " "), RegexOptions.Singleline);
        int Line(int at) => plain.AsSpan(0, at).Count('\n') + 1;
        var edits = new List<TextChange>();
        var covered = new bool[plain.Length];
        foreach (Match m in Attribute.Matches(plain))
        {
            for (var i = m.Index; i < m.Index + m.Length; i++) covered[i] = true;
            var group = m.Groups["value"];
            foreach (Match call in Call.Matches(group.Value))
            {
                var key = System.Net.WebUtility.HtmlDecode(Regex.Replace(call.Groups[1].Value, @"\\(.)", "$1"));
                texts.Add(new Found(key, path, Line(m.Index), Regex.Replace(plain[Math.Max(0, m.Index - 160)..Math.Min(plain.Length, m.Index + m.Length + 60)], @"\s+", " ")));
            }
            if (!Zh(Call.Replace(group.Value, ""))) continue;
            if (wrap && !group.Value.StartsWith('{')) edits.Add(new TextChange(new TextSpan(group.Index, group.Length), "{l:Tr '" + group.Value.Replace(@"\", @"\\").Replace("'", @"\'") + "'}"));
            else if (wrap && Regex.Match(group.Value, @"StringFormat='([^']*)'") is { Success: true } f && Zh(f.Groups[1].Value))
                edits.Add(new TextChange(new TextSpan(group.Index + f.Index, f.Length), $"StringFormat={{l:Tr '{f.Groups[1].Value}'}}"));
            else problems.Add($"{path}:{Line(m.Index)}: without Tr: {m.Value}");
        }
        for (var i = 0; i < plain.Length; i++)
            if (!covered[i] && Zh(plain[i].ToString())) { problems.Add($"{path}:{Line(i)}: text between tags"); i = plain.IndexOf('\n', i); if (i < 0) break; }
        if (edits.Count == 0) return;
        var changed = SourceText.From(code).WithChanges(edits).ToString();
        if (!changed.Contains("xmlns:l=")) changed = new Regex("xmlns:x=\"[^\"]*\"").Replace(changed, m => m.Value + " xmlns:l=\"using:RonMods.Ui\"", 1);
        Write(path, changed, code);
    }

    private static void Write(string path, string text, string before) =>
        File.WriteAllText(path, text, new UTF8Encoding(File.ReadAllBytes(path) is [0xEF, 0xBB, 0xBF, ..]));
}
