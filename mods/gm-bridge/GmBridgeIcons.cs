using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LocalExile.Mods.GmBridge;

/// <summary>
/// The item artwork: <c>icons/map.json</c> (base type / unique name → icon key) and the PNG for each key, exported
/// from the client's Content.ggpk by <c>Mods/Tools/ExportIcons</c>. The page only ever asks for a key the catalog
/// handed it, and the key is checked against a strict pattern before it names anything, so a request cannot walk out
/// of the folder. Without the artwork the catalog simply sends no icon and the page shows a placeholder.
/// </summary>
public sealed partial class GmBridgeMod
{
    static readonly Regex IconKeyPattern = new("^[a-z0-9_]{1,200}$", RegexOptions.Compiled);

    Dictionary<string, string>? _iconBase, _iconUnique;

    /// <summary>
    /// A release ships the artwork as one <c>icons/icons.pak</c> (a zip by content, renamed because a <c>.zip</c> in a
    /// package is forbidden): Waypoint refuses to install a mod holding more than 2000 files, and ~4300 loose PNGs
    /// spend that budget on artwork alone. A development folder keeps the loose PNGs and no pack.
    /// </summary>
    ZipArchive? _iconPack;

    // Serving an item list asks for the same few dozen icons over and over; the pack is one file on disk, so the
    // decompressed bytes are kept here and the whole cache is dropped once it grows past any single list's needs.
    readonly Lock _iconPackLock = new();
    readonly Dictionary<string, byte[]> _iconCache = new(StringComparer.Ordinal);
    const int IconCacheLimit = 600;

    /// <summary>Reads <c>icons/map.json</c> once (again only if the mod folder changes). Missing file: empty maps.</summary>
    void LoadIconMap()
    {
        if (_iconBase is not null) return;
        string path = Path.Combine(_folder ?? "", "icons", "map.json");
        // Left null when the file is not there yet, so deploying the folder later needs no reload.
        if (!File.Exists(path)) return;
        var baseTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var uniques = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllBytes(path));
            ReadInto(doc.RootElement, "baseTypes", baseTypes);
            ReadInto(doc.RootElement, "uniques", uniques);
        }
        catch (Exception e)
        {
            mod?.Log("gm-bridge icons: cannot read " + path + ": " + e.Message);
            return;
        }
        _iconBase = baseTypes;
        _iconUnique = uniques;

        static void ReadInto(JsonElement root, string name, Dictionary<string, string> into)
        {
            if (!root.TryGetProperty(name, out JsonElement map) || map.ValueKind != JsonValueKind.Object) return;
            foreach (JsonProperty p in map.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() is { Length: > 0 } key)
                    into[p.Name] = key;
        }
    }

    /// <summary>The icon key for a base item type, or null.</summary>
    string? IconForBase(string? baseId)
    {
        if (string.IsNullOrEmpty(baseId)) return null;
        LoadIconMap();
        return _iconBase?.GetValueOrDefault(baseId);
    }

    /// <summary>The icon key for a unique item by its database name, or null (newer uniques have no stock art row).</summary>
    string? IconForUnique(string? name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        LoadIconMap();
        return _iconUnique?.GetValueOrDefault(NameKey(name));
    }

    /// <summary>The PNG for an icon key, or a 400/404 with a JSON reason.</summary>
    (byte[] Body, string Type, int Status) IconResponse(string key)
    {
        if (!IconKeyPattern.IsMatch(key))
            return (Error("bad icon key"), "application/json; charset=utf-8", 400);
        if (FromIconPack(key) is { } packed)
            return (packed, "image/png", 200);
        string file = Path.Combine(_folder ?? "", "icons", key + ".png");
        if (!File.Exists(file))
            return (Error("no such icon"), "application/json; charset=utf-8", 404);
        return (File.ReadAllBytes(file), "image/png", 200);
    }

    /// <summary>Opens <c>icons/icons.pak</c> once; null when this is a development folder with loose PNGs.</summary>
    void OpenIconPack()
    {
        if (_iconPack is not null) return;
        string path = Path.Combine(_folder ?? "", "icons", "icons.pak");
        if (!File.Exists(path)) return;
        try { _iconPack = ZipFile.OpenRead(path); }
        catch (Exception e) { mod?.Log("gm-bridge icons: cannot open " + path + ": " + e.Message); }
    }

    /// <summary>The icon bytes out of the pack, or null when the pack is absent or has no such entry.</summary>
    byte[]? FromIconPack(string key)
    {
        OpenIconPack();
        if (_iconPack is null) return null;
        lock (_iconPackLock)
        {
            if (_iconCache.TryGetValue(key, out byte[]? cached)) return cached;
            ZipArchiveEntry? entry = _iconPack.GetEntry(key + ".png");
            if (entry is null) return null;
            using Stream stream = entry.Open();
            using var buffer = new MemoryStream((int)entry.Length);
            stream.CopyTo(buffer);
            byte[] bytes = buffer.ToArray();
            if (_iconCache.Count >= IconCacheLimit) _iconCache.Clear();
            _iconCache[key] = bytes;
            return bytes;
        }
    }

    /// <summary>UniqueCatalog.NameKey: the client's wordlist spellings vs the database's names.</summary>
    static string NameKey(string name) => name.Trim().Replace('\u2019', '\'').Replace('\u2018', '\'').Replace('\u02bc', '\'') switch
    {
        "Maelstrom of Chaos" => "Maelström of Chaos",
        "Rigwald's Charge" => "Rigvald's Charge",
        "The Broken Elegy" => "Broken Elegy",
        "The Goddess Unleashed" => "The GoddessUnleashed",
        var key => key,
    };
}
