using System.Text;

namespace CaptureHub.Domain.Notes;

/// <summary>Tag rules from spec 04 and 05 that need no database: names, colours and limits.</summary>
public static class TagRules
{
    /// <summary>A root tag is at depth 1; a tag may sit at depth 5 at most.</summary>
    public const int MaxDepth = 5;

    public const int MaxTagsPerOwner = 500;

    public const string DefaultColor = "#64748b";

    /// <summary>
    /// The form two sibling names are compared in: Unicode NFKC (so full-width and compatibility forms match) and an invariant
    /// lower-casing. Needs ICU, which the runtime check at startup verifies (ADR-020).
    /// </summary>
    public static string NormalizeName(string name) => name.Normalize(NormalizationForm.FormKC).ToLowerInvariant();

    public static bool IsValidColor(string color)
    {
        if (color.Length != 7 || color[0] != '#')
        {
            return false;
        }

        for (var i = 1; i < color.Length; i++)
        {
            if (!char.IsAsciiHexDigit(color[i]))
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>
/// The shape of an owner's tags in memory (at most 500, so the whole tree is cheap to hold). It answers the questions the rules
/// ask: how deep a tag sits, how tall its subtree is, whether moving it would make a cycle, which tags are below it, and the
/// order a tree is listed in. It never changes anything.
/// </summary>
public sealed class TagTree
{
    private readonly Dictionary<Guid, Entry> _byId;
    private readonly Dictionary<Guid, List<Entry>> _children = [];

    public TagTree(IEnumerable<TagNode> nodes)
    {
        _byId = nodes.ToDictionary(n => n.Id, n => new Entry(n));
        foreach (var entry in _byId.Values)
        {
            if (entry.Node.ParentId is { } parent && _byId.ContainsKey(parent))
            {
                if (!_children.TryGetValue(parent, out var list))
                {
                    _children[parent] = list = [];
                }

                list.Add(entry);
            }
        }

        foreach (var list in _children.Values)
        {
            list.Sort(Compare);
        }
    }

    public bool Contains(Guid id) => _byId.ContainsKey(id);

    /// <summary>1 for a root tag, 2 for its child, and so on. A tag that is not in the tree has depth 0.</summary>
    public int DepthOf(Guid id)
    {
        var depth = 0;
        Guid? current = id;
        while (current is { } at && _byId.TryGetValue(at, out var entry) && depth <= _byId.Count)
        {
            depth++;
            current = entry.Node.ParentId;
        }

        return depth;
    }

    /// <summary>The number of levels in the subtree: 1 for a tag with no children.</summary>
    public int HeightOf(Guid id)
    {
        var height = 0;
        var level = new List<Guid> { id };
        var seen = new HashSet<Guid>();
        while (level.Count > 0 && height <= _byId.Count)
        {
            height++;
            var next = new List<Guid>();
            foreach (var at in level)
            {
                if (seen.Add(at) && _children.TryGetValue(at, out var below))
                {
                    next.AddRange(below.Select(e => e.Node.Id));
                }
            }

            level = next;
        }

        return height;
    }

    /// <summary>Every tag below <paramref name="id"/> at any depth, not including the tag itself.</summary>
    public HashSet<Guid> DescendantsOf(Guid id)
    {
        var result = new HashSet<Guid>();
        var stack = new Stack<Guid>();
        stack.Push(id);
        while (stack.Count > 0)
        {
            if (_children.TryGetValue(stack.Pop(), out var below))
            {
                foreach (var child in below)
                {
                    if (result.Add(child.Node.Id))
                    {
                        stack.Push(child.Node.Id);
                    }
                }
            }
        }

        return result;
    }

    /// <summary>True when <paramref name="candidate"/> is <paramref name="ancestor"/> itself or sits anywhere below it. Moving a tag under such a candidate would make a cycle.</summary>
    public bool IsSelfOrDescendant(Guid candidate, Guid ancestor)
    {
        Guid? current = candidate;
        var steps = 0;
        while (current is { } at && steps++ <= _byId.Count)
        {
            if (at == ancestor)
            {
                return true;
            }

            current = _byId.TryGetValue(at, out var entry) ? entry.Node.ParentId : null;
        }

        return false;
    }

    /// <summary>The listing order: every parent before its children, siblings by sort order, then name, then ID.</summary>
    public IReadOnlyList<Guid> Order()
    {
        var result = new List<Guid>(_byId.Count);
        var roots = _byId.Values.Where(e => e.Node.ParentId is null || !_byId.ContainsKey(e.Node.ParentId.Value)).ToList();
        roots.Sort(Compare);
        var stack = new Stack<Entry>(Enumerable.Reverse(roots));
        while (stack.Count > 0)
        {
            var entry = stack.Pop();
            result.Add(entry.Node.Id);
            if (_children.TryGetValue(entry.Node.Id, out var below))
            {
                for (var i = below.Count - 1; i >= 0; i--)
                {
                    stack.Push(below[i]);
                }
            }
        }

        return result;
    }

    private static int Compare(Entry a, Entry b)
    {
        var bySort = a.Node.SortOrder.CompareTo(b.Node.SortOrder);
        if (bySort != 0)
        {
            return bySort;
        }

        var byName = string.CompareOrdinal(a.Node.NormalizedName, b.Node.NormalizedName);
        return byName != 0 ? byName : a.Node.Id.CompareTo(b.Node.Id);
    }

    private sealed record Entry(TagNode Node);
}

public readonly record struct TagNode(Guid Id, Guid? ParentId, int SortOrder, string NormalizedName);
