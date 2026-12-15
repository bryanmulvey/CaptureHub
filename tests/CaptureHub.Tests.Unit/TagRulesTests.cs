using CaptureHub.Domain.Notes;
using CaptureHub.Host.Tags;
using Microsoft.AspNetCore.Http;

namespace CaptureHub.Tests.Unit;

/// <summary>T05 rules that need no database: name and colour rules, and the tree questions (depth, height, cycles, order).</summary>
public sealed class TagRulesTests
{
    [Theory]
    [InlineData("Home", "home")]
    [InlineData("HOME", "home")]
    [InlineData("Ｈｏｍｅ", "home")]            // full-width forms fold to ASCII under NFKC
    [InlineData("ﬁle", "file")]                  // a ligature expands under NFKC
    [InlineData("É", "é")]
    [InlineData("Straße", "straße")]             // .NET folds with the invariant lower-case; ß has no simple lower-case partner
    public void Names_compare_after_NFKC_and_an_invariant_lowercase(string name, string expected) =>
        Assert.Equal(expected, TagRules.NormalizeName(name));

    [Fact]
    public void Composed_and_decomposed_forms_are_the_same_name() =>
        Assert.Equal(TagRules.NormalizeName("é"), TagRules.NormalizeName("é"));

    [Theory]
    [InlineData("#64748b", true)]
    [InlineData("#FFFFFF", true)]
    [InlineData("#aB09fF", true)]
    [InlineData("64748b", false)]
    [InlineData("#64748", false)]
    [InlineData("#64748bb", false)]
    [InlineData("#64748g", false)]
    [InlineData("#６４７４８ｂ", false)]          // full-width digits are not hex digits
    [InlineData("", false)]
    public void Colours_are_a_hash_and_six_hex_digits(string color, bool valid) =>
        Assert.Equal(valid, TagRules.IsValidColor(color));

    private static TagNode Node(Guid id, Guid? parent, int order = 0, string? name = null) => new(id, parent, order, name ?? id.ToString());

    private static (TagTree Tree, Guid[] Ids) Chain(int length)
    {
        var ids = Enumerable.Range(0, length).Select(_ => Guid.NewGuid()).ToArray();
        var nodes = ids.Select((id, i) => Node(id, i == 0 ? null : ids[i - 1]));
        return (new TagTree(nodes), ids);
    }

    [Fact]
    public void Depth_counts_from_one_at_the_top_and_height_from_one_at_a_leaf()
    {
        var (tree, ids) = Chain(5);

        Assert.Equal([1, 2, 3, 4, 5], ids.Select(tree.DepthOf).ToArray());
        Assert.Equal([5, 4, 3, 2, 1], ids.Select(tree.HeightOf).ToArray());
        Assert.Equal(0, tree.DepthOf(Guid.NewGuid()));           // not in the tree
    }

    [Fact]
    public void A_tag_is_its_own_descendant_for_cycle_checks_and_descendants_exclude_the_tag()
    {
        var (tree, ids) = Chain(4);

        Assert.True(tree.IsSelfOrDescendant(ids[0], ids[0]));
        Assert.True(tree.IsSelfOrDescendant(ids[3], ids[1]));
        Assert.False(tree.IsSelfOrDescendant(ids[1], ids[3]));
        Assert.Equal(ids.Skip(2).ToHashSet(), tree.DescendantsOf(ids[1]));
        Assert.Empty(tree.DescendantsOf(ids[3]));
    }

    [Fact]
    public void Descendants_cover_every_branch_not_just_a_chain()
    {
        var root = Guid.NewGuid();
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var a1 = Guid.NewGuid();
        var outsider = Guid.NewGuid();
        var tree = new TagTree([Node(root, null), Node(a, root), Node(b, root), Node(a1, a), Node(outsider, null)]);

        Assert.Equal(new HashSet<Guid> { a, b, a1 }, tree.DescendantsOf(root));
        Assert.Equal(3, tree.HeightOf(root));
        Assert.Equal(1, tree.HeightOf(b));
    }

    [Fact]
    public void Listing_order_puts_parents_first_and_siblings_by_order_then_name_then_id()
    {
        var home = Guid.NewGuid();
        var work = Guid.NewGuid();
        var repairs = Guid.NewGuid();
        var garden = Guid.NewGuid();
        var inbox = Guid.NewGuid();
        var tree = new TagTree(
        [
            Node(work, null, order: 1, name: "work"),
            Node(home, null, order: 1, name: "home"),          // same order as work: the name decides
            Node(inbox, null, order: -1, name: "zzz"),         // a lower order beats any name
            Node(repairs, home, order: 5, name: "repairs"),
            Node(garden, home, order: 2, name: "garden"),
        ]);

        Assert.Equal([inbox, home, garden, repairs, work], tree.Order());
    }

    [Fact]
    public void Equal_order_and_name_fall_back_to_the_id_so_the_order_is_stable()
    {
        var low = new Guid("00000000-0000-0000-0000-000000000001");
        var high = new Guid("00000000-0000-0000-0000-000000000002");

        Assert.Equal([low, high], new TagTree([Node(high, null, name: "same"), Node(low, null, name: "same")]).Order());
    }

    [Fact]
    public void A_damaged_cycle_in_the_data_cannot_hang_the_questions()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var tree = new TagTree([Node(a, b), Node(b, a)]); // cannot be created through the API; the questions must still end

        Assert.InRange(tree.DepthOf(a), 0, 3);
        Assert.InRange(tree.HeightOf(a), 0, 3);
        Assert.True(tree.IsSelfOrDescendant(a, b));
        Assert.Empty(tree.Order());                        // no tag is reachable from a root
    }
}

public sealed class TagPatchParserTests
{
    [Fact]
    public void An_absent_parent_is_left_alone_and_a_null_parent_means_the_top_level()
    {
        var renamed = TagPatchParser.Parse("{\"name\":\"New\"}");
        Assert.Equal(("New", false), (renamed.Name, renamed.HasParent));

        var toTop = TagPatchParser.Parse("{\"parentId\":null}");
        Assert.True(toTop.HasParent);
        Assert.Null(toTop.ParentId);
        Assert.False(toTop.IsEmpty);

        var parent = Guid.NewGuid();
        var moved = TagPatchParser.Parse($"{{\"parentId\":\"{parent}\",\"sortOrder\":-3,\"color\":\"#112233\"}}");
        Assert.Equal((parent, -3, "#112233"), (moved.ParentId, moved.SortOrder, moved.Color));
        Assert.True(TagPatchParser.Parse("{}").IsEmpty);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{\"name\":5}")]
    [InlineData("{\"name\":null}")]
    [InlineData("{\"color\":false}")]
    [InlineData("{\"parentId\":\"nope\"}")]
    [InlineData("{\"parentId\":5}")]
    [InlineData("{\"sortOrder\":\"1\"}")]
    [InlineData("{\"sortOrder\":1.5}")]
    [InlineData("{\"sortOrder\":99999999999}")]
    [InlineData("{\"name\":\"a\",\"name\":\"b\"}")]
    [InlineData("{\"version\":2}")]
    [InlineData("{\"ownerId\":\"3f2504e0-4f89-11d3-9a0c-0305e82c3301\"}")]
    [InlineData("{\"name\":")]
    public void Bad_bodies_are_400s(string json) =>
        Assert.ThrowsAny<BadHttpRequestException>(() => TagPatchParser.Parse(json));
}
