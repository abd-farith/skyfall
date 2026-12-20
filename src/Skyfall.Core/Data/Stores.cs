using System.Text.Json;
using System.Text.RegularExpressions;
using Skyfall.Core.Agent;
using Skyfall.Core.Safety;
using Skyfall.Core.Screen;

namespace Skyfall.Core.Data;

public sealed record MemoryItem(Guid Id, string Text, DateTimeOffset Added);

/// <summary>Things the user asked Skyfall to remember. Anything that looks secret is refused.</summary>
public sealed partial class MemoryStore(string? path = null)
{
    public const int MaxItems = 30;
    public const int MaxLength = 200;
    private readonly string _path = path ?? SkyfallPaths.Memory;
    private readonly object _lock = new();
    private List<MemoryItem>? _items;

    public IReadOnlyList<MemoryItem> Items
    {
        get { lock (_lock) return [.. Load()]; }
    }

    /// <summary>Adds an item. Returns a reason when it is refused.</summary>
    public string? Add(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return "Nothing to remember";
        if (text.Length > MaxLength) return $"Keep it under {MaxLength} characters";
        if (LooksSecret(text)) return "That looks like a password, code or card number. Skyfall doesn't store those.";
        lock (_lock)
        {
            var items = Load();
            if (items.Any(i => i.Text.Equals(text, StringComparison.OrdinalIgnoreCase))) return null;
            items.Add(new MemoryItem(Guid.NewGuid(), text, DateTimeOffset.Now));
            while (items.Count > MaxItems) items.RemoveAt(0);
            Save(items);
        }
        return null;
    }

    public void Remove(Guid id)
    {
        lock (_lock)
        {
            var items = Load();
            items.RemoveAll(i => i.Id == id);
            Save(items);
        }
    }

    public void Clear()
    {
        lock (_lock) Save([]);
    }

    public static bool LooksSecret(string text) =>
        RiskVocabulary.HasSensitiveWord(text) || LongDigitsRegex().IsMatch(text) || KeyLikeRegex().IsMatch(text);

    private List<MemoryItem> Load()
    {
        if (_items is not null) return _items;
        try
        {
            _items = File.Exists(_path) ? JsonSerializer.Deserialize<List<MemoryItem>>(File.ReadAllText(_path)) ?? [] : [];
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            _items = [];
        }
        return _items;
    }

    private void Save(List<MemoryItem> items)
    {
        _items = items;
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path + ".tmp", JsonSerializer.Serialize(items));
        File.Move(_path + ".tmp", _path, overwrite: true);
    }

    [GeneratedRegex(@"\d[\d \-]{7,}\d")]
    private static partial Regex LongDigitsRegex();

    [GeneratedRegex(@"\b(sk-|AIza|gsk_|ghp_|xox[bp]-)[A-Za-z0-9_\-]{6,}")]
    private static partial Regex KeyLikeRegex();
}

public sealed record AppNote(Guid Id, string App, string Text);

/// <summary>Instructions the user gives for one app ("sign emails with 'Best, Sam'"). Sent only while that app is the target.</summary>
public sealed class AppNotesStore(string? path = null)
{
    public const int MaxApps = 20;
    public const int MaxPerApp = 8;
    public const int MaxLength = 200;
    private readonly string _path = path ?? SkyfallPaths.AppNotes;
    private readonly object _lock = new();
    private List<AppNote>? _notes;

    public IReadOnlyList<AppNote> All
    {
        get { lock (_lock) return [.. Load()]; }
    }

    public IReadOnlyList<string> For(AppInfo? app)
    {
        if (app is null) return [];
        lock (_lock)
            return Load().Where(n => n.App.Equals(app.ProcessName, StringComparison.OrdinalIgnoreCase)
                                     || n.App.Equals(app.DisplayName, StringComparison.OrdinalIgnoreCase))
                         .Select(n => n.Text).ToList();
    }

    public string? Add(string app, string text)
    {
        app = app.Trim();
        text = text.Trim();
        if (app.Length == 0 || text.Length == 0) return "Pick an app and write a note";
        if (text.Length > MaxLength) return $"Keep each note under {MaxLength} characters";
        if (MemoryStore.LooksSecret(text)) return "Notes can't hold passwords, codes or card numbers";
        lock (_lock)
        {
            var notes = Load();
            if (notes.Count(n => n.App.Equals(app, StringComparison.OrdinalIgnoreCase)) >= MaxPerApp) return $"An app can have up to {MaxPerApp} notes";
            if (notes.Select(n => n.App.ToLowerInvariant()).Distinct().Count() >= MaxApps && !notes.Any(n => n.App.Equals(app, StringComparison.OrdinalIgnoreCase)))
                return $"Notes can cover up to {MaxApps} apps";
            notes.Add(new AppNote(Guid.NewGuid(), app, text));
            Save(notes);
        }
        return null;
    }

    public void Remove(Guid id)
    {
        lock (_lock)
        {
            var notes = Load();
            notes.RemoveAll(n => n.Id == id);
            Save(notes);
        }
    }

    private List<AppNote> Load()
    {
        if (_notes is not null) return _notes;
        try
        {
            _notes = File.Exists(_path) ? JsonSerializer.Deserialize<List<AppNote>>(File.ReadAllText(_path)) ?? [] : [];
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            _notes = [];
        }
        return _notes;
    }

    private void Save(List<AppNote> notes)
    {
        _notes = notes;
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path + ".tmp", JsonSerializer.Serialize(notes));
        File.Move(_path + ".tmp", _path, overwrite: true);
    }
}

/// <summary>Feeds app notes and memory to the planner, respecting the user's privacy switches.</summary>
public sealed class StoredContextSource(SettingsStore settings, AppNotesStore notes, MemoryStore memory) : IAgentContextSource
{
    public IReadOnlyList<string> AppNotesFor(AppInfo? app) =>
        settings.Current.AppNotesEnabled ? notes.For(app) : [];

    public IReadOnlyList<string> Memory() =>
        settings.Current.MemoryEnabled ? memory.Items.Select(i => i.Text).ToList() : [];
}
