using System.Text.Json;
using System.Text.Json.Nodes;
using TagOrganizer;
using Xunit;

public class SuggesterTests
{
    internal static TagRow Tag(int id, string name, int videos = 5, string source = "own", string? stashId = null,
        string? category = null, List<string>? aliases = null, List<int>? parents = null, int? groupId = null, string? groupName = null)
        => new()
        {
            Id = id, Name = name, Videos = videos, Source = source, StashId = stashId, StashCategory = category,
            Aliases = aliases ?? [], ParentIds = parents ?? [], GroupId = groupId, GroupName = groupName,
        };

    internal static Dictionary<int, Suggestion> Run(params TagRow[] rows) => Run(new Plan { Groups = Defaults.Groups() }, null, rows);

    internal static Dictionary<int, Suggestion> Run(Plan plan, StashCache? stash, params TagRow[] rows)
        => Suggester.Suggest(rows, plan, stash);

    [Fact]
    public void Unused_tags_are_deleted()
    {
        var s = Run(Tag(1, "Old", videos: 0));
        Assert.Equal("delete", s[1].Action);
        Assert.Equal(Suggester.High, s[1].Confidence);
    }

    [Fact]
    public void Spellings_merge_into_the_stashdb_tag_then_the_most_used()
    {
        var s = Run(Tag(1, "Doggystyle", videos: 10, stashId: "abc", category: "Position"),
            Tag(2, "Doggy-Style", videos: 90), Tag(3, "Position: doggystyle", videos: 1));
        Assert.Equal("keep", s[1].Action);
        Assert.Equal("positions", s[1].Group);
        Assert.Equal(("merge", 1), (s[2].Action, s[2].TargetId));
        Assert.Equal(("merge", 1), (s[3].Action, s[3].TargetId));
    }

    [Fact]
    public void A_stashdb_alias_merges_into_the_tag_linked_to_it()
    {
        var stash = new StashCache { Tags = [new StashTag("abc", "Cowgirl", ["Riding", "Girl on top"], "Position", null)] };
        var s = Run(new Plan { Groups = Defaults.Groups() }, stash, Tag(1, "Cowgirl", stashId: "abc", category: "Position"), Tag(2, "girl on top"));
        Assert.Equal(("merge", 1), (s[2].Action, s[2].TargetId));
    }

    [Fact]
    public void Stashdb_categories_map_to_groups_and_the_map_wins()
    {
        var plan = new Plan { Groups = Defaults.Groups() };
        Assert.Equal("location", Run(plan, null, Tag(1, "Kitchen", stashId: "x", category: "Location"))[1].Group);
        plan.CategoryMap["Location"] = "scenario";
        Assert.Equal("scenario", Run(plan, null, Tag(1, "Kitchen", stashId: "x", category: "Location"))[1].Group);
    }

    [Fact]
    public void Existing_cove_groups_with_the_same_name_are_kept()
    {
        var s = Run(Tag(1, "Somewhere", groupId: 7, groupName: "location"));
        Assert.Equal(("location", Suggester.High), (s[1].Group, s[1].Confidence));
    }

    [Fact]
    public void Children_follow_their_parent()
    {
        var s = Run(Tag(1, "Water", stashId: "w", category: "Location"), Tag(2, "Lakeside", parents: [1]));
        Assert.Equal(("location", Suggester.Medium), (s[2].Group, s[2].Confidence));
    }

    [Fact]
    public void Keywords_match_words_and_run_together_names()
    {
        Assert.Equal("location", Run(Tag(1, "Hotel Room"))[1].Group);
        Assert.Equal("positions", Run(Tag(1, "reversecowgirl"))[1].Group);
        Assert.Equal("acts", Run(Tag(1, "Sloppy Blowjob"))[1].Group);
        Assert.Equal("music", Run(Tag(1, "PMV"))[1].Group);
        Assert.Equal("accessories", Run(Tag(1, "Glasses"))[1].Group);
        Assert.Equal("accessories", Run(Tag(1, "Spiked Collar"))[1].Group);
        Assert.Equal("surfaces", Run(Tag(1, "Couch"))[1].Group);
        Assert.Equal("surfaces", Run(Tag(1, "Shower"))[1].Group);
        Assert.Equal("surfaces", Run(Tag(1, "Sex in the Water"))[1].Group);
        Assert.Equal("surfaces", Run(Tag(1, "Massage Table"))[1].Group);
        Assert.Equal("fetish", Run(Tag(1, "Golden Shower"))[1].Group);
        Assert.Equal("cast", Run(Tag(1, "Swingers"))[1].Group);
        Assert.Equal("scenario", Run(Tag(1, "Stepsister"))[1].Group);
        Assert.Equal("music", Run(Tag(1, "Hip-Hop"))[1].Group);
        // "car" is short, so it only matches a whole word, not "Scarf".
        Assert.NotEqual("location", Run(Tag(1, "Scarf"))[1].Group);
    }

    [Fact]
    public void Nothing_fits_leaves_the_tag()
    {
        var s = Run(Tag(1, "Zzyzx"));
        Assert.Equal(("leave", Suggester.None), (s[1].Action, s[1].Confidence));
    }

    [Fact]
    public void Traits_on_videos_move_to_performers()
    {
        var s = Run(Tag(1, "Tattoos", videos: 40));
        Assert.Equal(("traits", "traits"), (s[1].Action, s[1].Group));
        var onPerformersOnly = Run(new TagRow { Id = 2, Name = "Tattoos", Performers = 4 });
        Assert.Equal("keep", onPerformersOnly[2].Action);
    }

    [Fact]
    public void Scraper_tags_on_few_videos_are_low_confidence()
    {
        var s = Run(Tag(1, "Hotel Room", videos: 2, source: "scraper"));
        Assert.Equal(Suggester.Low, s[1].Confidence);
    }

    [Theory]
    [InlineData("Position: Doggy-Style", "doggystyle")]
    [InlineData("AI: Blowjob", "blowjob")]
    [InlineData("Café Sex", "cafesex")]
    public void Keys_ignore_prefixes_case_and_accents(string name, string key) => Assert.Equal(key, Text.Key(name));

    [Theory]
    [InlineData("Position", null, "positions")]
    [InlineData("Clothing", "SCENE", "wardrobe")]
    [InlineData("Hair Color", "PEOPLE", "traits")]
    [InlineData("Something", "ACTION", "acts")]
    [InlineData("Music Genre", "SCENE", "music")]
    [InlineData("Accessories", "PEOPLE", "accessories")]
    [InlineData("Surfaces", "SCENE", "surfaces")]
    [InlineData("Weird", null, null)]
    public void Categories_have_a_default_group(string name, string? group, string? expected)
        => Assert.Equal(expected, Defaults.GroupForCategory(new StashCategory("1", name, group), Defaults.Groups()));
}

public class PlanTests
{
    [Fact]
    public void A_new_plan_starts_with_the_default_groups()
    {
        var plan = Plan.Parse(null);
        Assert.Equal(15, plan.Groups.Count);
        Assert.Null(plan.Check());
    }

    [Fact]
    public void Decisions_round_trip_and_are_checked()
    {
        var plan = Plan.Parse(null);
        plan.Decisions[5] = new Decision { Action = "keep", Group = "acts" };
        var back = Plan.Parse(JsonSerializer.Serialize(plan, Json.Options));
        Assert.Equal("acts", back.Decisions[5].Group);
        back.Decisions[6] = new Decision { Action = "keep", Group = "nope" };
        Assert.NotNull(back.Check());
    }

    [Fact]
    public void Saved_plans_get_new_default_groups_unless_removed()
    {
        var plan = Plan.Parse(null);
        plan.Groups.RemoveAll(g => g.Key == "accessories");
        var back = Plan.Parse(JsonSerializer.Serialize(plan, Json.Options));
        var keys = back.Groups.Select(g => g.Key).ToList();
        Assert.Equal(keys.IndexOf("wardrobe") + 1, keys.IndexOf("accessories"));

        // A saved plan from before Surfaces: its Location still has bed and couch, which move to Surfaces.
        var old = Plan.Parse(null);
        old.Groups.RemoveAll(g => g.Key == "surfaces");
        old.Groups.Single(g => g.Key == "location").Keywords.AddRange(["bed", "Couch", "my own place"]);
        var upgraded = Plan.Parse(JsonSerializer.Serialize(old, Json.Options));
        var location = upgraded.Groups.Single(g => g.Key == "location");
        Assert.Equal(upgraded.Groups.IndexOf(location) + 1, upgraded.Groups.FindIndex(g => g.Key == "surfaces"));
        Assert.DoesNotContain("bed", location.Keywords);
        Assert.DoesNotContain("Couch", location.Keywords);
        Assert.Contains("my own place", location.Keywords);

        back.Groups.RemoveAll(g => g.Key == "accessories");
        back.RemovedGroups.Add("accessories");
        Assert.DoesNotContain(Plan.Parse(JsonSerializer.Serialize(back, Json.Options)).Groups, g => g.Key == "accessories");
    }

    [Fact]
    public void Group_names_must_be_unique()
    {
        var plan = Plan.Parse(null);
        plan.Groups[1].Name = "acts";
        Assert.NotNull(plan.Check());
    }
}

public class TraitTests
{
    private static Traits.VideoCast V(int id, params (int, string?)[] cast) => new(id, cast.ToList());

    [Fact]
    public void Female_target_skips_videos_without_a_female_performer()
    {
        var move = Traits.Plan(1, "female", [V(10, (1, "Female"), (2, "Male")), V(11, (2, "Male"))], new HashSet<int>());
        Assert.Equal([1], move.AddPerformers);
        Assert.Equal([10], move.RemoveVideos);
        Assert.Equal(1, move.SkippedVideos);
    }

    [Fact]
    public void One_female_target_skips_videos_with_two_women()
    {
        var move = Traits.Plan(1, "one-female", [V(10, (1, "Female"), (2, "Male")), V(11, (1, "Female"), (3, "Female"))], new HashSet<int>());
        Assert.Equal([1], move.AddPerformers);
        Assert.Equal([10], move.RemoveVideos);
        Assert.Equal(1, move.SkippedVideos);
    }

    [Fact]
    public void Single_target_only_takes_videos_with_one_performer_and_skips_tagged_performers()
    {
        var move = Traits.Plan(1, "single", [V(10, (1, null)), V(11, (1, null), (2, null)), V(12, (3, null))], new HashSet<int> { 3 });
        Assert.Equal([1], move.AddPerformers);
        Assert.Equal([10, 12], move.RemoveVideos);
        Assert.Equal(1, move.SkippedVideos);
    }
}

public class RunStoreTests
{
    [Fact]
    public void Saving_a_run_again_replaces_it_and_only_twenty_are_kept()
    {
        var runs = new JsonArray();
        for (var i = 0; i < 25; i++)
            RunStore.Save(runs, new JsonObject { ["id"] = $"r{i}" });
        Assert.Equal(20, runs.Count);
        RunStore.Save(runs, new JsonObject { ["id"] = "r24", ["done"] = true });
        Assert.Equal(20, runs.Count);
        Assert.True(runs[^1]!["done"]!.GetValue<bool>());
    }
}

public class StashTests
{
    [Theory]
    [InlineData("https://stashdb.org/graphql", true)]
    [InlineData("https://www.stashdb.org/graphql", true)]
    [InlineData("https://fansdb.cc/graphql", false)]
    [InlineData("not a url", false)]
    public void Recognises_stashdb(string endpoint, bool expected) => Assert.Equal(expected, StashDbClient.IsStashDb(endpoint));
}

public class SplitTests
{
    private static TagRow Tag(int id, string name, int videos = 5, string? stashId = null, string? category = null)
        => SuggesterTests.Tag(id, name, videos, stashId: stashId, category: category);

    private static Dictionary<int, Suggestion> Run(params TagRow[] rows) => SuggesterTests.Run(rows);

    [Fact]
    public void A_tag_made_of_two_tags_is_split_longest_part_first()
    {
        var s = Run(Tag(1, "Reverse Cowgirl Anal"), Tag(2, "Reverse Cowgirl"), Tag(3, "Cowgirl"), Tag(4, "Anal"), Tag(5, "Shower Sex"), Tag(6, "Shower"));
        Assert.Equal("split", s[1].Action);
        Assert.Equal([2, 4], s[1].PartIds);
        Assert.Equal(Suggester.Medium, s[1].Confidence);
        // "Sex" is a filler word, so Shower Sex is just Shower: one part, nothing to split.
        Assert.NotEqual("split", s[5].Action);
        // A part of a tag isn't split into its own smaller parts unless they cover every word.
        Assert.NotEqual("split", s[2].Action);
    }

    [Fact]
    public void Split_parts_follow_their_merges_and_unsure_when_same_group_or_stashdb()
    {
        var s = Run(Tag(1, "Doggy Anal"), Tag(2, "Doggy", videos: 1), Tag(3, "doggy", videos: 50), Tag(4, "Anal"));
        Assert.Equal("split", s[1].Action);
        Assert.Equal([3, 4], s[1].PartIds);

        var same = Run(Tag(1, "Blonde Teen"), Tag(2, "Blonde"), Tag(3, "Teen"));
        Assert.Equal("split", same[1].Action);
        Assert.Equal(Suggester.Low, same[1].Confidence);

        var stash = Run(Tag(1, "Anal Creampie", stashId: "x", category: "Action"), Tag(2, "Anal"), Tag(3, "Creampie"));
        Assert.Equal("split", stash[1].Action);
        Assert.Equal(Suggester.Low, stash[1].Confidence);
    }

    [Fact]
    public void Plans_accept_the_split_action()
    {
        var plan = new Plan { Groups = Defaults.Groups(), Decisions = { [1] = new Decision { Action = "split", PartIds = [2, 3] } } };
        Assert.Null(plan.Check());
        var back = Plan.Parse(JsonSerializer.Serialize(plan, Json.Options));
        Assert.Equal([2, 3], back.Decisions[1].PartIds);
        // Every field a step saves comes back: Tidy's and the skips too.
        var json = """{"decisions":{"4":{"removeAliases":["a"],"fixName":"B","skip":["merge"],"newName":"C"}}}""";
        var tidy = Plan.Parse(json).Decisions[4];
        Assert.Equal(["a"], tidy.RemoveAliases);
        Assert.Equal(["merge"], tidy.Skip);
        Assert.Equal(("B", "C"), (tidy.FixName, tidy.NewName));
    }

    [Fact]
    public void Stashdb_tags_of_a_groups_categories_are_its_keywords()
    {
        var stash = new StashCache
        {
            Categories = [new StashCategory("1", "Position", "ACTION"), new StashCategory("2", "Location", "SCENE")],
            Tags = [new StashTag("a", "Zebra Hold", ["Zebra Pose"], "Position", null), new StashTag("b", "Quarry", [], "Location", null)],
        };
        var s = SuggesterTests.Run(new Plan { Groups = Defaults.Groups() }, stash, Tag(1, "Zebra Hold Sideways"), Tag(2, "Quarry Session"), Tag(3, "zebra pose (hd)"));
        Assert.Equal("positions", s[1].Group);
        Assert.Contains("StashDB tag", s[1].Reason);
        Assert.Equal("location", s[2].Group);
        Assert.Equal("positions", s[3].Group);
    }

    [Fact]
    public void Merges_use_stashdb_names()
    {
        var stash = new StashCache { Tags = [new StashTag("c", "Cowgirl", ["Riding", "Girl on Top"], "Position", null), new StashTag("d", "Doggy Style", ["Doggystyle"], "Position", null)] };
        var m = Suggester.Merges([Tag(1, "riding", videos: 9), Tag(2, "girl-on-top", videos: 3), Tag(3, "doggystyle", videos: 20), Tag(4, "Doggy Style", videos: 2), Tag(5, "Kissing")], stash);
        // Two names StashDB has for Cowgirl merge, and the tag that stays takes StashDB's name.
        Assert.Equal(("merge", 1), (m[2].Action, m[2].TargetId));
        Assert.Equal(("rename", "Cowgirl"), (m[1].Action, m[1].NewName));
        // The tag already named as StashDB names it stays, though it has fewer videos.
        Assert.Equal(("merge", 4), (m[3].Action, m[3].TargetId));
        Assert.False(m.ContainsKey(4));
        Assert.False(m.ContainsKey(5));
    }

    [Fact]
    public void Tags_linked_to_different_stashdb_tags_never_merge()
    {
        var stash = new StashCache { Tags = [new StashTag("a", "Cum on Face", [], "Cumshot", null), new StashTag("b", "Cum-on-face", [], "Cumshot", null)] };
        var m = Suggester.Merges([Tag(1, "Cum on Face", stashId: "a"), Tag(2, "Cum-on-face", stashId: "b"), Tag(3, "cum on face!")], stash);
        Assert.False(m.ContainsKey(1));
        Assert.False(m.ContainsKey(2));
        Assert.Equal(("merge", 1), (m[3].Action, m[3].TargetId));
    }

    [Fact]
    public void Misspelled_tags_merge_into_the_bigger_tag()
    {
        var all = Suggester.SuggestAll([Tag(1, "Blowjob", videos: 40), Tag(2, "Blowjbo", videos: 2), Tag(3, "Cumshot", videos: 30), Tag(4, "Cumshots", videos: 25),
            Tag(5, "4K", videos: 9), Tag(6, "8K", videos: 1), Tag(7, "Anal"), Tag(8, "Oral", videos: 50)], new Plan { Groups = Defaults.Groups() }, null);
        Assert.Equal(("merge", 1), (all.Merge[2].Action, all.Merge[2].TargetId));
        // Not three times bigger: both stay. Short names and names with digits are never typos.
        Assert.False(all.Merge.ContainsKey(4));
        Assert.False(all.Merge.ContainsKey(6));
        Assert.False(all.Merge.ContainsKey(7));
    }

    [Fact]
    public void Tidy_thins_aliases_but_keeps_stashdb_ones_and_fixes_names()
    {
        var stash = new StashCache { Tags = [new StashTag("x", "Doggy Style", ["Doggystyle", "Doggy-Style"], "Position", null)] };
        var all = Suggester.SuggestAll([
            Tag(1, "Doggy Style", stashId: "x") with { Aliases = ["Doggy-Style", "doggy_style", "Dogy Style", "Doggystyle", "From Behind", "from-behind"] },
            Tag(2, "big  tits") with { Aliases = [] },
            Tag(3, "POV") with { Aliases = ["P.O.V."] },
        ], new Plan { Groups = Defaults.Groups() }, stash);
        var t = all.Tidy[1].RemoveAliases!;
        Assert.Equal(["doggy_style", "Dogy Style", "from-behind"], t.Keys.ToList());
        Assert.Null(all.Tidy[1].FixName);
        Assert.Equal("Big Tits", all.Tidy[2].FixName);
        Assert.True(all.Tidy[3].RemoveAliases!.ContainsKey("P.O.V."));
        Assert.Null(all.Tidy[3].FixName);
        Assert.Null(Tidying.FixName("Reverse Cowgirl"));
    }
}
