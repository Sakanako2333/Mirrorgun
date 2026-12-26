using RonMods.Dialogs.Nexus;
using RonMods.Dialogs.Packs;
using RonMods.Ui;

namespace RonMods.Dialogs.Tests;

public class PackAndNexusViewModelTests
{
    [Fact]
    public void Pack_rows_say_what_happens_to_every_mod()
    {
        var model = new PackImportViewModel(Samples.Pack(), "周末联机", true, Samples.ProfileNameRule);

        Assert.Equal(["已有，直接使用", "已有其他版本，会另外添加", "新增", "新增"], model.Rows.Select(r => r.Status));
        Assert.Contains("Forest House 林间别墅", model.Rows[1].StatusTip);
        Assert.Contains("4 个", model.ModsLabel);
        Assert.True(model.HasOtherVersionNote);
        Assert.Equal("来自 周末联机.ronpack", model.SourceLine);
        Assert.False(new PackImportViewModel(Samples.BigPack(), "x", true, _ => null).HasOtherVersionNote);
    }

    [Fact]
    public void A_group_name_that_is_not_accepted_blocks_the_import()
    {
        var model = new PackImportViewModel(Samples.Pack(), "周末联机", false, Samples.ProfileNameRule);
        PackDecision? decision = null;
        model.CloseRequested += d => decision = d;

        model.GroupName = "  ";
        Assert.False(model.ImportCommand.CanExecute(null));
        Assert.Equal("名称不能为空。", model.NameError);

        model.GroupName = " 新名字 ";
        model.ImportCommand.Execute(null);
        Assert.Equal(new PackDecision("新名字", false), decision);
    }

    [Fact]
    public void A_mod_that_is_linked_already_is_named_and_not_offered_again()
    {
        var mod = Samples.Mod("炸弹背心", "1.1");
        mod = mod with { Source = mod.Source with { NexusModId = 8536 } };
        var model = new NexusModViewModel(Samples.Lookup(mod), [Samples.Mod("Other")]);

        Assert.Contains("“炸弹背心”，版本 1.1", model.LibraryText);
        Assert.False(model.CanOfferLink);
    }

    [Fact]
    public void Linking_needs_a_choice_and_proposes_only_a_likely_mod()
    {
        var other = Samples.Mod("Other");
        var unsure = new NexusModViewModel(Samples.Lookup(), [other]);
        Assert.Null(unsure.SelectedCandidate);
        Assert.False(unsure.LinkCommand.CanExecute(null));
        unsure.SelectedCandidate = unsure.Candidates[0];
        Assert.True(unsure.LinkCommand.CanExecute(null));

        Assert.False(new NexusModViewModel(Samples.Lookup(), []).CanOfferLink);
        Assert.Equal("Other", new NexusModViewModel(Samples.Lookup(other), [other]).SelectedCandidate!.Name);
    }

    [Fact]
    public void Missing_facts_are_left_out()
    {
        var lookup = Samples.Lookup();
        lookup = lookup with { Mod = lookup.Mod with { Name = " ", Version = null, Author = "", Summary = null } };
        var model = new NexusModViewModel(lookup, []);

        Assert.Equal("编号 8536", model.Name);
        Assert.Equal("更新于 2026-12-11", model.Facts);
        Assert.False(model.HasSummary);
    }
}
