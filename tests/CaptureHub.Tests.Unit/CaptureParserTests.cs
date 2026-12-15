using CaptureHub.Domain.Capture;

namespace CaptureHub.Tests.Unit;

/// <summary>CAP-002 grammar (T06): the deterministic parser, with no database, clock or network.</summary>
public sealed class CaptureParserTests
{
    private static string Body(string text, params string[] applied) =>
        CaptureParser.Parse(text, recognizeCommands: true).BuildBody(applied.Select(a => a.ToLowerInvariant()).ToHashSet());

    private static string[] Tags(string text) => [.. CaptureParser.Parse(text, true).Hashtags.Select(h => h.Name)];

    [Theory]
    [InlineData("Buy batteries #home", "Buy batteries")]
    [InlineData("#home Buy batteries", "Buy batteries")]
    [InlineData("Buy #home batteries", "Buy batteries")]
    [InlineData("Buy batteries #home.", "Buy batteries.")]
    [InlineData("(see #home)", "(see)")]
    [InlineData("Buy #home, then rest", "Buy, then rest")]
    [InlineData("  \n  Buy batteries #home  \n ", "Buy batteries")]
    [InlineData("line one #home\nline two", "line one\nline two")]
    [InlineData("line one\n#home line two", "line one\nline two")]
    [InlineData("one #home\n\n  indented #home\n", "one\n\n  indented")]
    [InlineData("Buy batteries\n#home", "Buy batteries")] // what a removal leaves at the very start or end of the text goes too
    [InlineData("#home\nBuy batteries", "Buy batteries")]
    public void A_recognised_hashtag_leaves_the_body_with_the_space_it_used(string text, string expected) =>
        Assert.Equal(expected, Body(text, "home"));

    [Fact]
    public void Several_tags_and_the_same_tag_twice_are_each_found_in_order_of_appearance()
    {
        var parsed = CaptureParser.Parse("#a Buy #Home and #b-2 and #home", true);

        Assert.Equal(["a", "Home", "b-2", "home"], parsed.Hashtags.Select(h => h.Name));
        Assert.Equal(["a", "home", "b-2", "home"], parsed.Hashtags.Select(h => h.NormalizedName));
        Assert.Equal("Buy and and", Body("#a Buy #Home and #b-2 and #home", "a", "home", "b-2"));
    }

    [Fact]
    public void A_hashtag_that_was_not_applied_stays_in_the_text_exactly_as_typed()
    {
        Assert.Equal("Buy and #work", Body("Buy #home and #work", "home"));
        Assert.Equal("Buy #home and #work", Body("Buy #home and #work"));
    }

    [Fact]
    public void Pin_is_a_command_only_as_the_first_word_and_is_never_a_tag()
    {
        var parsed = CaptureParser.Parse("#pin Buy batteries #home", true);
        Assert.True(parsed.Pin);
        Assert.Equal("Buy batteries #home", parsed.Text);
        Assert.Equal(["home"], parsed.Hashtags.Select(h => h.Name));
        Assert.Empty(parsed.Warnings);

        var upper = CaptureParser.Parse("  #PIN\n  Buy", true);
        Assert.True(upper.Pin);
        Assert.Equal("Buy", upper.Text);

        var later = CaptureParser.Parse("Buy batteries #home and #pin example", true);
        Assert.False(later.Pin);
        Assert.Equal(["home"], later.Hashtags.Select(h => h.Name)); // CAP-002-A: the pin command makes no tag
        Assert.Equal("Buy batteries and #pin example", Body("Buy batteries #home and #pin example", "home"));
    }

    [Fact]
    public void Pin_with_nothing_after_it_is_a_plain_note_with_a_warning_not_a_pinned_empty_note()
    {
        var parsed = CaptureParser.Parse("#pin", true);

        Assert.False(parsed.Pin);
        Assert.Equal("#pin", parsed.Text);
        Assert.Empty(parsed.Hashtags);
        Assert.Equal(CaptureWarningCodes.CommandUnrecognized, Assert.Single(parsed.Warnings).Code);
    }

    [Fact]
    public void A_longer_word_that_starts_with_pin_is_a_tag_not_the_command()
    {
        var parsed = CaptureParser.Parse("#pinned Buy", true);

        Assert.False(parsed.Pin);
        Assert.Equal(["pinned"], parsed.Hashtags.Select(h => h.Name));
    }

    [Fact]
    public void Pin_followed_by_a_tag_pins_and_tags()
    {
        var parsed = CaptureParser.Parse("#pin #home Buy", true);

        Assert.True(parsed.Pin);
        Assert.Equal(["home"], parsed.Hashtags.Select(h => h.Name));
        Assert.Equal("Buy", parsed.BuildBody(new HashSet<string> { "home" }));
    }

    [Fact]
    public void Createlist_is_reserved_and_falls_back_to_a_plain_note_with_a_warning_until_checklists_exist()
    {
        var parsed = CaptureParser.Parse("#createlist Groceries\n- Milk #dairy", true);

        Assert.False(parsed.Pin);
        Assert.Equal("#createlist Groceries\n- Milk #dairy", parsed.Text);
        Assert.Equal(["dairy"], parsed.Hashtags.Select(h => h.Name)); // a tag is still a tag; the reserved word never is
        Assert.Equal(CaptureWarningCodes.CommandUnrecognized, Assert.Single(parsed.Warnings).Code);
        Assert.Empty(Tags("later #createlist word"));
    }

    [Theory]
    [InlineData("see https://example.com/page#section for more")]
    [InlineData("see http://example.com/#top")]
    [InlineData("<https://example.com/a#b>")]
    [InlineData("HTTPS://EXAMPLE.COM/#home")]
    [InlineData("https://example.com/ok #")]
    [InlineData("https://example.com/a(#frag")] // a '#' that a tag could start after is still inside the address
    [InlineData("https://example.com/?q=[#frag")]
    [InlineData("https://example.com/?q=\"#frag")]
    public void A_hash_inside_a_url_is_a_fragment_not_a_tag(string text) => Assert.Empty(Tags(text));

    [Fact]
    public void A_url_inside_angle_brackets_ends_at_the_closing_bracket()
    {
        Assert.Equal(["tag"], Tags("<https://example.com/x>(#tag)"));
        Assert.Equal(["tag"], Tags("<https://example.com/x>[#tag]"));
    }

    [Fact]
    public void A_tag_next_to_a_url_is_still_a_tag() => Assert.Equal(["home"], Tags("https://example.com/page#section #home"));

    [Theory]
    [InlineData("use `#home` here")]
    [InlineData("use ``a ` #home`` here")]
    [InlineData("```\n#home\n```")]
    [InlineData("~~~sh\n#home\n~~~")]
    [InlineData("before\n```\n#home\nafter with no closing fence")]
    [InlineData("   ```\n#home\n```")]
    [InlineData("run `git commit -m #fix now` please")] // a tag-looking word with spaces on both sides, inside code
    [InlineData("run ``a ` #fix now`` please")]
    public void A_hash_inside_code_is_not_a_tag(string text) => Assert.Empty(Tags(text));

    [Fact]
    public void Text_after_code_and_an_unmatched_backtick_is_still_parsed()
    {
        Assert.Equal(["home"], Tags("`code` #home"));
        Assert.Equal(["home"], Tags("a ` lone backtick #home"));
        Assert.Equal(["home"], Tags("```\ncode\n```\n#home after"));
    }

    [Fact]
    public void An_escaped_backtick_does_not_open_code()
    {
        Assert.Equal(["home"], Tags("a \\` #home \\` b"));
        Assert.Equal(["home"], Tags("a \\`code \\` and #home"));
    }

    [Fact]
    public void An_escaped_hash_is_text_and_keeps_its_backslash()
    {
        var parsed = CaptureParser.Parse(@"price \#home and #work", true);

        Assert.Equal(["work"], parsed.Hashtags.Select(h => h.Name));
        Assert.Equal(@"price \#home and", parsed.BuildBody(new HashSet<string> { "work" }));
    }

    [Theory]
    [InlineData("# Heading")]
    [InlineData("## Sub heading")]
    [InlineData("#")]
    [InlineData("#123")]
    [InlineData("issue #42 fixed")]
    [InlineData("word#home")]
    [InlineData("#home/work")]
    [InlineData("#a#b")]
    [InlineData("#c++")]
    [InlineData("#-")]
    [InlineData("#🙂")]
    public void Text_that_only_looks_like_a_tag_stays_plain(string text) => Assert.Empty(Tags(text));

    [Theory]
    [InlineData("#café", "café")]
    [InlineData("#日本語", "日本語")]
    [InlineData("#to-do_1", "to-do_1")]
    [InlineData("#a1", "a1")]
    [InlineData("(#home)", "home")]
    [InlineData("\"#home\"", "home")]
    public void Letters_digits_underscore_and_hyphen_make_a_tag_if_it_has_at_least_one_letter(string text, string name) =>
        Assert.Equal([name], Tags(text));

    [Fact]
    public void A_tag_is_at_most_64_characters_and_a_longer_one_is_not_cut_short()
    {
        Assert.Single(Tags("#" + new string('a', 64)));
        Assert.Empty(Tags("#" + new string('a', 65)));
    }

    [Fact]
    public void Names_are_compared_after_compatibility_normalisation_and_case_folding() =>
        Assert.Equal(["home", "home"], CaptureParser.Parse("#ＨＯＭＥ #Home", true).Hashtags.Select(h => h.NormalizedName));

    [Fact]
    public void With_note_intent_nothing_is_a_command_and_nothing_is_a_tag_but_the_outer_whitespace_still_goes()
    {
        var parsed = CaptureParser.Parse("  #pin Buy #home  \n", recognizeCommands: false);

        Assert.Equal("#pin Buy #home", parsed.Text);
        Assert.False(parsed.Pin);
        Assert.Empty(parsed.Hashtags);
        Assert.Empty(parsed.Warnings);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \n\t ")]
    public void Blank_text_parses_to_nothing(string? text)
    {
        var parsed = CaptureParser.Parse(text, true);

        Assert.Equal(string.Empty, parsed.Text);
        Assert.Empty(parsed.Hashtags);
        Assert.False(parsed.Pin);
    }

    [Theory]
    [InlineData("Remind me in 30 minutes to check oven")]
    [InlineData("Add Milk to Groceries")]
    public void List_and_reminder_commands_are_not_recognised_until_their_tasks(string text)
    {
        // T08 and T12 own these branches and their tests (backlog T06); until then they are ordinary text.
        var parsed = CaptureParser.Parse(text, true);

        Assert.Equal(text, parsed.Text);
        Assert.Empty(parsed.Warnings);
        Assert.False(parsed.Pin);
    }

    [Fact]
    public void Parsing_is_deterministic_and_does_not_hang_on_a_large_hostile_input()
    {
        var hostile = string.Concat(Enumerable.Repeat("`#a ```\n# #b http://", 5_000)) + new string('`', 50_000);

        var first = CaptureParser.Parse(hostile, true);
        var second = CaptureParser.Parse(hostile, true);

        Assert.Equal(first.Hashtags, second.Hashtags);
        Assert.Equal(first.Text, second.Text);
    }
}
