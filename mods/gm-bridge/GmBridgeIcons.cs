using System.Text.Json;
using System.Text.RegularExpressions;

namespace LocalExile.Mods.GmBridge;

/// <summary>
/// The item artwork: <c>icons/map.json</c> (base type / unique name → icon key) and <c>icons/&lt;key&gt;.png</c>,
/// both exported from the client's Content.ggpk by <c>Mods/Tools/ExportIcons</c>. The page only ever asks for a key
/// the catalog handed it, and the key is checked against a strict pattern before it names a file, so a request
/// cannot walk out of the folder. Without the folder the catalog simply sends no icon and the page shows a placeholder.
/// </summary>
public sealed partial class GmBridgeMod
{
    static readonly Regex IconKeyPattern = new("^[a-z0-9_]{1,200}$", RegexOptions.Compiled);

    Dictionary<string, string>? _iconBase, _iconUnique;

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
        string file = Path.Combine(_folder ?? "", "icons", key + ".png");
        if (!File.Exists(file))
            return (Error("no such icon"), "application/json; charset=utf-8", 404);
        return (File.ReadAllBytes(file), "image/png", 200);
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
