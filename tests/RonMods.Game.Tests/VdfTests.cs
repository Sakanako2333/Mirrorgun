using System.Text;

namespace RonMods.Game.Tests;

public class VdfTests
{
    [Fact]
    public void Reads_nested_blocks_and_turns_doubled_backslashes_into_single_ones()
    {
        var root = Vdf.Parse("""
            "libraryfolders"
            {
            	"0"
            	{
            		"path"		"C:\\Program Files (x86)\\Steam"
            		"label"		""
            		"apps"
            		{
            			"1144200"		"98765432100"
            		}
            	}
            	"1"
            	{
            		"path"		"D:\\SteamLibrary\\"
            	}
            }
            """);

        var list = root.Child("libraryfolders")!;
        Assert.Equal(["0", "1"], list.Children.Select(child => child.Key));
        Assert.Equal(@"C:\Program Files (x86)\Steam", list.Child("0")!.TextOf("path"));
        Assert.Equal(string.Empty, list.Child("0")!.TextOf("label"));
        Assert.Equal("98765432100", list.Child("0")!.Child("apps")!.TextOf("1144200"));
        Assert.Equal(@"D:\SteamLibrary\", list.Child("1")!.TextOf("path"));
    }

    [Fact]
    public void Reads_the_old_flat_library_list()
    {
        var root = Vdf.Parse("""
            "LibraryFolders"
            {
            	"TimeNextStatsReport"		"1612345678"
            	"ContentStatsID"		"-1234567890123456789"
            	"1"		"D:\\SteamLibrary"
            	"2"		"E:\\游戏\\Steam"
            }
            """);

        var list = root.Child("libraryfolders")!;
        Assert.Equal(@"D:\SteamLibrary", list.TextOf("1"));
        Assert.Equal(@"E:\游戏\Steam", list.TextOf("2"));
        Assert.False(list.Child("1")!.IsBlock);
    }

    [Fact]
    public void Keeps_single_backslashes_written_by_other_tools()
    {
        // "\n" and "\t" must stay two characters each, or this path would gain a line break and a tab.
        var root = Vdf.Parse("""
            "1"  "D:\new\table"
            "2"  "say \"hi\""
            """);

        Assert.Equal(@"D:\new\table", root.TextOf("1"));
        Assert.Equal("say \"hi\"", root.TextOf("2"));
    }

    [Fact]
    public void Finds_keys_whatever_their_capitalisation_and_keeps_repeated_ones()
    {
        var root = Vdf.Parse("""
            "AppState" { "BuildID" "1" "buildid" "2" "InstallDir" "Ready Or Not" }
            """);

        var state = root.Child("appstate")!;
        Assert.Equal("1", state.TextOf("buildid"));
        Assert.Equal("Ready Or Not", state.TextOf("installdir"));
        Assert.Equal(3, state.Children.Count);
        Assert.Null(state.TextOf("missing"));
    }

    [Fact]
    public void Skips_comments_and_platform_conditions_and_accepts_words_without_quotes()
    {
        var root = Vdf.Parse("""
            // written by hand
            libraryfolders   // no quotes here
            {
                1  D:/Games  [$WIN32]
                "2" "E:\\Lib" // trailing comment
                "url" "http://example.invalid/a"
            }
            """);

        var list = root.Child("libraryfolders")!;
        Assert.Equal("D:/Games", list.TextOf("1"));
        Assert.Equal(@"E:\Lib", list.TextOf("2"));
        Assert.Equal("http://example.invalid/a", list.TextOf("url"));
        Assert.Equal(3, list.Children.Count);
    }

    [Fact]
    public void A_file_cut_off_in_the_middle_still_gives_what_came_before()
    {
        // Steam rewrites the manifest while it updates; a reader can catch it half written.
        var root = Vdf.Parse("\"AppState\"\n{\n\t\"appid\"\t\t\"1144200\"\n\t\"buildid\"\t\t\"13311200\"\n\t\"installdir\"\t\t\"Ready Or");

        var state = root.Child("AppState")!;
        Assert.Equal("1144200", state.TextOf("appid"));
        Assert.Equal("13311200", state.TextOf("buildid"));
        Assert.Equal("Ready Or", state.TextOf("installdir"));
    }

    [Fact]
    public void Stray_braces_and_keys_without_a_value_do_not_derail_the_rest()
    {
        var root = Vdf.Parse("""
            } }
            "a" "b"
            { "nameless" "block" }
            "c" { "lonely" }
            "d" "e"
            """);

        Assert.Equal("b", root.TextOf("a"));
        Assert.Equal(string.Empty, root.Child("c")!.TextOf("lonely"));
        Assert.Equal("e", root.TextOf("d"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \r\n\t ")]
    [InlineData("// only a comment")]
    [InlineData("\0\0\0\0")]
    public void Text_without_content_gives_an_empty_result(string text) => Assert.Empty(Vdf.Parse(text).Children);

    [Fact]
    public void Absurdly_deep_nesting_ends_instead_of_exhausting_the_stack()
    {
        var root = Vdf.Parse(string.Concat(Enumerable.Repeat("\"k\" { ", 200_000)));

        var depth = 0;
        for (var node = root.Child("k"); node is not null; node = node.Child("k")) depth++;
        Assert.InRange(depth, 1, 1000);
    }

    [Fact]
    public void Random_bytes_never_make_the_reader_fail()
    {
        var random = new Random(1144200);
        const string alphabet = "\"{}\\/ \t\r\nabc[]$0\uFEFF\0";
        for (var round = 0; round < 500; round++)
        {
            var text = string.Create(random.Next(0, 400), random, (span, source) =>
            {
                for (var i = 0; i < span.Length; i++) span[i] = alphabet[source.Next(alphabet.Length)];
            });

            Assert.NotNull(Vdf.Parse(text));
        }
    }

    [Fact]
    public void Text_is_read_as_utf8_with_or_without_a_byte_order_mark()
    {
        const string text = "\"path\"\t\"D:\\\\游戏库\"";
        byte[] withMark = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(text)];

        Assert.Equal(text, Vdf.Decode(Encoding.UTF8.GetBytes(text), 1252));
        Assert.Equal(text, Vdf.Decode(withMark, 1252));
        Assert.Equal(@"D:\游戏库", Vdf.Parse(Vdf.Decode(withMark, 1252)).TextOf("path"));
    }

    [Fact]
    public void Text_that_is_not_utf8_is_read_with_the_system_code_page()
    {
        const string text = "\"path\"\t\"D:\\\\游戏库\"";
        var gbk = CodePagesEncodingProvider.Instance.GetEncoding(936)!.GetBytes(text);

        Assert.Equal(text, Vdf.Decode(gbk, 936));
    }

    [Fact]
    public void Undecodable_text_keeps_its_ascii_parts()
    {
        // No usable code page: the build id is still needed even when a Chinese folder name is lost.
        byte[] bytes = [.. "\"buildid\" \"42\" \"name\" \""u8, 0xD3, 0xCE, 0xCF, 0xB7, .. "\""u8];

        var root = Vdf.Parse(Vdf.Decode(bytes, 0));

        Assert.Equal("42", root.TextOf("buildid"));
        Assert.Equal(4, root.TextOf("name")!.Length);
    }

    [Fact]
    public void Utf16_files_are_recognised_by_their_byte_order_mark()
    {
        byte[] bytes = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("\"a\" \"值\"")];

        Assert.Equal("值", Vdf.Parse(Vdf.Decode(bytes, 1252)).TextOf("a"));
    }

    [Fact]
    public void A_file_that_cannot_be_opened_is_reported_as_missing_not_as_an_error()
    {
        using var temp = new TempFolder();

        Assert.Null(Vdf.Load(Path.Combine(temp.Root, "nothing.vdf"), 1252));
        Assert.Null(Vdf.Load(temp.Root, 1252));
        Assert.Null(Vdf.Load(Path.Combine(temp.Root, "no", "such", "folder", "x.vdf"), 1252));
    }

    [Fact]
    public void A_file_that_another_program_holds_open_for_writing_can_still_be_read()
    {
        using var temp = new TempFolder();
        var path = TempFolder.Touch(temp.Root, "libraryfolders.vdf");
        File.WriteAllText(path, "\"a\" \"b\"");

        using var writer = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);

        Assert.Equal("b", Vdf.Load(path, 1252)!.TextOf("a"));
    }
}
