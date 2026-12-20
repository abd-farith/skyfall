using System.Text;

namespace Skyfall.Core.Agent;

/// <summary>
/// The model's checklist for one request: it writes the steps first (<c>task add "…"</c>), ticks each off
/// when the screen shows it finished (<c>task done 2</c>), and sees the list every turn, so a long request
/// doesn't lose track of what's left. Steps can be named by number or by (the start of) their text.
/// </summary>
public sealed class TaskPlan
{
    public const int MaxSteps = 15;

    private readonly List<Item> _items = [];

    public sealed record Item(string Text, bool Done, bool Current);

    public IReadOnlyList<Item> Items => _items;
    public bool IsEmpty => _items.Count == 0;

    /// <summary>Numbers (1-based) of the steps not done yet.</summary>
    public IReadOnlyList<int> Open => _items.Select((s, i) => (s, i)).Where(x => !x.s.Done).Select(x => x.i + 1).ToList();

    /// <summary>Adds a step. Returns its number, or null when the plan is full or it's already listed.</summary>
    public int? Add(string text)
    {
        text = text.Trim();
        if (text.Length == 0 || _items.Count >= MaxSteps) return null;
        var existing = _items.FindIndex(s => s.Text.Equals(text, StringComparison.OrdinalIgnoreCase));
        if (existing >= 0) return existing + 1;
        _items.Add(new Item(text, false, false));
        return _items.Count;
    }

    /// <summary>Marks a step as the one being worked on. Returns its number, or null when it isn't in the plan.</summary>
    public int? Activate(string which)
    {
        if (Find(which) is not { } i) return null;
        for (var k = 0; k < _items.Count; k++) _items[k] = _items[k] with { Current = k == i };
        return i + 1;
    }

    /// <summary>Ticks a step off. Returns its number, or null when it isn't in the plan.</summary>
    public int? Complete(string which)
    {
        if (Find(which) is not { } i) return null;
        _items[i] = _items[i] with { Done = true, Current = false };
        return i + 1;
    }

    private int? Find(string which)
    {
        which = which.Trim().TrimStart('#');
        if (int.TryParse(which, out var n)) return n >= 1 && n <= _items.Count ? n - 1 : null;
        if (which.Length == 0) return null;
        var exact = _items.FindIndex(s => s.Text.Equals(which, StringComparison.OrdinalIgnoreCase));
        if (exact >= 0) return exact;
        var prefix = _items.FindIndex(s => s.Text.StartsWith(which, StringComparison.OrdinalIgnoreCase)
                                           || which.StartsWith(s.Text, StringComparison.OrdinalIgnoreCase));
        return prefix >= 0 ? prefix : null;
    }

    /// <summary>The plan as the model sees it each turn.</summary>
    public string Render()
    {
        var sb = new StringBuilder();
        var next = _items.FindIndex(s => s.Current && !s.Done);
        if (next < 0) next = _items.FindIndex(s => !s.Done);
        for (var i = 0; i < _items.Count; i++)
        {
            var s = _items[i];
            sb.Append(s.Done ? "[x] " : "[ ] ").Append(i + 1).Append(". ").Append(s.Text);
            if (i == next) sb.Append("   <- now");
            sb.AppendLine();
        }
        return sb.ToString();
    }
}
