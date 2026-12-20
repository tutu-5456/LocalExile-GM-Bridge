using System.Text.Json;

namespace LocalExile.Mods.GmBridge;

/// <summary>
/// The Chinese names and stat wording decoded from the client's 汉化 patch (<c>tools/gen-i18n.py</c> writes these
/// into <c>i18n/</c> beside the mod). Every lookup falls back to the server's own English when a file or an entry is
/// missing, so the page works with or without the patch data.
/// </summary>
public sealed class GmBridgeI18n
{
    readonly Dictionary<string, string> _items;
    readonly Dictionary<string, string> _mods;
    readonly Dictionary<string, string> _words;
    readonly Dictionary<string, string> _classes;
    readonly Dictionary<string, string> _flavour;
    readonly Dictionary<string, string> _descriptions;
    readonly Dictionary<string, string> _effects;
    readonly Dictionary<string, string[]> _buffs;

    /// <summary>The Chinese stat descriptions, worded exactly as the English ones the catalog renders with.</summary>
    public StatDescriptions? Descriptions { get; }

    /// <summary>The loaded pack, or null when <c>i18n/</c> is not beside the mod.</summary>
    public static GmBridgeI18n? Current { get; private set; }

    GmBridgeI18n(Dictionary<string, string> items, Dictionary<string, string> mods,
        Dictionary<string, string> words, Dictionary<string, string> classes, StatDescriptions? descriptions,
        Dictionary<string, string> flavour, Dictionary<string, string> descs, Dictionary<string, string> effects,
        Dictionary<string, string[]> buffs)
    {
        _items = items;
        _mods = mods;
        _words = words;
        _classes = classes;
        Descriptions = descriptions;
        _flavour = flavour;
        _descriptions = descs;
        _effects = effects;
        _buffs = buffs;
    }

    /// <summary>Reads <c>i18n/</c> under the mod's folder. Never throws: a missing pack just leaves Current null.</summary>
    public static void Load(string? folder)
    {
        Current = null;
        if (folder is null) return;
        string dir = Path.Combine(folder, "i18n");
        try
        {
            var items = Read(Path.Combine(dir, "zh-items.json"));
            var mods = Read(Path.Combine(dir, "zh-mods.json"));
            var words = Read(Path.Combine(dir, "zh-words.json"));
            var classes = Read(Path.Combine(dir, "zh-classes.json"));
            var flavour = Read(Path.Combine(dir, "zh-flavour.json"));
            var descs = Read(Path.Combine(dir, "zh-descriptions.json"));
            var effects = Read(Path.Combine(dir, "zh-effects.json"));
            Dictionary<string, string[]>? buffs = null;
            string buffFile = Path.Combine(dir, "zh-buffs.json");
            if (File.Exists(buffFile))
                buffs = JsonSerializer.Deserialize<Dictionary<string, string[]>>(File.ReadAllText(buffFile));
            StatDescriptions? descriptions = null;
            string statFile = Path.Combine(dir, "stat-descriptions-zh.txt");
            if (File.Exists(statFile))
                descriptions = StatDescriptions.Parse(File.ReadLines(statFile));
            if (items is null && mods is null && words is null && descriptions is null && buffs is null) return;
            Current = new GmBridgeI18n(items ?? [], mods ?? [], words ?? [], classes ?? [], descriptions,
                flavour ?? [], descs ?? [], effects ?? [], buffs ?? []);
        }
        catch (Exception e)
        {
            Console.WriteLine($"gm-bridge i18n 加载失败：{e.Message}");
        }

        static Dictionary<string, string>? Read(string path) =>
            File.Exists(path)
                ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path))
                : null;
    }

    /// <summary>An item type's Chinese name, or the English one the server knows it by.</summary>
    public string Item(string id, string en)
    {
        if (_items.TryGetValue(id, out string? zh) && zh.Length > 0) return TrimMarks(zh);
        return en;
    }

    /// <summary>Strips decorative glyphs the 汉化 patch puts before a name (♥ ✿ ▲ …), which read as noise.</summary>
    static string TrimMarks(string s) => s.TrimStart('♥', '✿', '❀', '◆', '◇', '★', '☆', '●', '○', '■', '□', '▲', '△', '※', '#', '*', ' ', '\u00a0');

    /// <summary>A mod's Chinese affix name ("阳刚的" / "野蛮之"), or its English one.</summary>
    public string Mod(string id, string en) =>
        _mods.TryGetValue(id, out string? zh) && zh.Length > 0 ? zh : en;

    /// <summary>A word's Chinese text (rare-name words and unique item names come through here).</summary>
    public string Word(string en) =>
        _words.TryGetValue(en, out string? zh) && zh.Length > 0 ? zh : en;

    /// <summary>An item class's Chinese name ("地图碎片"), or its English one.</summary>
    public string Class(string id, string en) =>
        _classes.TryGetValue(id, out string? zh) && zh.Length > 0 ? zh : en;

    /// <summary>An item's Chinese flavour text (keyed by the FlavourText row Id), or null when the pack has none.</summary>
    public string? Flavour(string id) =>
        _flavour.TryGetValue(id, out string? zh) && zh.Length > 0 ? zh : null;

    /// <summary>An ItemDescription's Chinese text (keyed by its ClientStrings Id), or null when the pack has none.</summary>
    public string? Desc(string id) =>
        _descriptions.TryGetValue(id, out string? zh) && zh.Length > 0 ? zh : null;

    /// <summary>An item's Chinese effect text (keyed by its base id: CurrencyItems / Allflame embers), or null.</summary>
    public string? Effect(string id) =>
        _effects.TryGetValue(id, out string? zh) && zh.Length > 0 ? zh : null;

    /// <summary>A buff's Chinese name (from the 汉化 patch's BuffDefinitions), or "" when the pack has none.</summary>
    public string BuffName(string id) =>
        _buffs.TryGetValue(id, out string[]? v) && v.Length > 0 && !string.IsNullOrWhiteSpace(v[0]) ? v[0].Trim() : "";

    /// <summary>A buff's Chinese description (from the 汉化 patch's BuffDefinitions), or "" when the pack has none.</summary>
    public string BuffDesc(string id) =>
        _buffs.TryGetValue(id, out string[]? v) && v.Length > 1 && !string.IsNullOrWhiteSpace(v[1]) ? v[1].Trim() : "";

    /// <summary>The name a page should show for an item type: Chinese with the English one as it was.</summary>
    public static (string Name, string NameZh) Names(string id, string en) =>
        Current is { } i ? (en, i.Item(id, en)) : (en, en);
}
