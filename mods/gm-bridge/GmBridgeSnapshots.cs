using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace LocalExile.Mods.GmBridge;

/// <summary>
/// Save snapshots taken by this mod itself, so the page never has to ask another mod (gm-web's <c>POST /fuse</c>) for
/// one. A snapshot is SQLite's own online backup of data/characters.db and data/auth.db, written into
/// <c>data/gm-backups/&lt;stamp&gt;/</c> with a manifest.json; the newest kept ones stay and the rest are pruned.
///
/// The backup API is the only safe copy while the Gateway runs: both databases are in WAL mode, so a plain file copy
/// taken now is a healthy-looking database quietly missing everything still in the -wal file.
///
/// Restoring is deliberately not done from here: this process holds those databases open and keeps character saves in
/// memory, so an online copy back would either be overwritten by the next save or leave the -wal to replay over it.
/// The page and README give the stop-the-server steps instead.
/// </summary>
static class GmSnapshots
{
    // UTC, so folder names sort in the order the snapshots were taken across a clock change.
    internal const string StampFormat = "yyyyMMdd-HHmmss-fff'Z'";

    internal sealed record Taken(bool Ok, string Stamp, long Bytes, double Seconds, string Error);

    internal sealed record Entry(string Stamp, string Taken, long Bytes, string[] Files);

    /// <summary>data/gm-backups beside the characters database, or ./data/gm-backups when it is not open.</summary>
    internal static string Folder()
    {
        try
        {
            if (Saves.IsOpen)
            {
                string? dir = Path.GetDirectoryName(Path.GetFullPath(Saves.Db.Path));
                if (!string.IsNullOrEmpty(dir)) return Path.Combine(dir, "gm-backups");
            }
        }
        catch (Exception)
        {
            // A database that cannot be read is no reason for the page to lose the folder it reports.
        }
        return Path.GetFullPath(Path.Combine("data", "gm-backups"));
    }

    static string CharactersPath() => Absolute(Saves.Db.Path);
    static string AuthPath() => Absolute(Saves.Db.AuthPath);

    static string Absolute(string path) =>
        Path.IsPathRooted(path) ? path : Path.GetFullPath(Path.Combine(Environment.CurrentDirectory, path));

    static readonly JsonSerializerOptions Pretty = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// Takes one snapshot and prunes the old ones. Never throws: a failed snapshot is reported and the write the caller
    /// was about to make runs anyway, so a broken backup cannot lock the editor.
    /// </summary>
    internal static Taken Take(int keep)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        string stamp = DateTime.UtcNow.ToString(StampFormat, CultureInfo.InvariantCulture);
        string dest = Path.Combine(Folder(), stamp + ".tmp");
        try
        {
            // Players in an area keep their saves in memory: write them out as the Gateway's shutdown does, or the copy
            // is of when they arrived.
            CharacterSaves.SaveExperience();
            PlayerInventories.SaveAllUnsaved();
            Saves.FlushAll();

            Directory.CreateDirectory(dest);
            long bytes = 0;
            foreach (string source in new[] { CharactersPath(), AuthPath() })
            {
                if (!File.Exists(source)) continue;
                string target = Path.Combine(dest, Path.GetFileName(source));
                using var from = new SqliteConnection($"Data Source={source};Pooling=False");
                using var to = new SqliteConnection($"Data Source={target};Pooling=False");
                from.Open();
                to.Open();
                from.BackupDatabase(to);
                to.Close();
                bytes += new FileInfo(target).Length;
            }
            var files = Directory.GetFiles(dest).Select(f => Path.GetFileName(f)).Order().ToArray();
            File.WriteAllText(Path.Combine(dest, "manifest.json"),
                JsonSerializer.Serialize(new
                {
                    stamp,
                    taken = DateTime.Now.ToString("o"),
                    files,
                    note = "停服后把这里的 characters.db 与 auth.db 复制回 data/（先删掉 data/*.db-wal 与 *.db-shm）。",
                }, Pretty),
                new UTF8Encoding(false));
            Directory.Move(dest, Path.Combine(Folder(), stamp));
            clock.Stop();
            Prune(keep);
            return new Taken(true, stamp, bytes, clock.Elapsed.TotalSeconds, "");
        }
        catch (Exception e)
        {
            clock.Stop();
            try { if (Directory.Exists(dest)) Directory.Delete(dest, true); }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            return new Taken(false, stamp, 0, clock.Elapsed.TotalSeconds,
                e.Message.Replace("\r", " ").Replace("\n", " "));
        }
    }

    /// <summary>The newest <paramref name="keep"/> snapshots stay; the rest go. A folder of any other name, or without a
    /// manifest, is not a snapshot: it neither counts nor goes.</summary>
    static void Prune(int keep)
    {
        try
        {
            var folders = new DirectoryInfo(Folder()).GetDirectories()
                .Where(d => DateTime.TryParseExact(d.Name, StampFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
                    && File.Exists(Path.Combine(d.FullName, "manifest.json")))
                .OrderByDescending(d => d.Name, StringComparer.Ordinal)
                .ToList();
            foreach (var old in folders.Skip(Math.Max(1, keep))) old.Delete(true);
        }
        catch (Exception)
        {
            // A snapshot that cannot be pruned is still a good snapshot.
        }
    }

    /// <summary>Newest first. A folder that is a snapshot's <c>.tmp</c>, or lacks a manifest, is not listed.</summary>
    internal static Entry[] List()
    {
        var entries = new List<Entry>();
        try
        {
            string folder = Folder();
            if (!Directory.Exists(folder)) return [];
            foreach (DirectoryInfo dir in new DirectoryInfo(folder).GetDirectories()
                .Where(d => DateTime.TryParseExact(d.Name, StampFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                .OrderByDescending(d => d.Name, StringComparer.Ordinal))
            {
                string manifest = Path.Combine(dir.FullName, "manifest.json");
                if (!File.Exists(manifest)) continue;
                string taken = "";
                string[] files = [];
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(manifest));
                    if (doc.RootElement.TryGetProperty("taken", out JsonElement t)) taken = t.GetString() ?? "";
                    if (doc.RootElement.TryGetProperty("files", out JsonElement f) && f.ValueKind == JsonValueKind.Array)
                        files = f.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToArray();
                }
                catch (JsonException)
                {
                    // A manifest this mod did not write: the folder name and the files still describe it.
                }
                if (files.Length == 0)
                    files = dir.GetFiles().Select(f => f.Name).Where(n => n != "manifest.json").Order().ToArray();
                long bytes = files.Sum(n => { var file = new FileInfo(Path.Combine(dir.FullName, n)); return file.Exists ? file.Length : 0; });
                entries.Add(new Entry(dir.Name, taken, bytes, files));
            }
        }
        catch (Exception)
        {
            // An unreadable folder lists as no snapshots; the page reports the folder itself separately.
        }
        return entries.ToArray();
    }

    /// <summary>Deletes one snapshot by its stamp. The name is checked against the format, so a path cannot come in.</summary>
    internal static string Delete(string stamp)
    {
        if (!DateTime.TryParseExact(stamp, StampFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            return "快照名不合法";
        string dir = Path.Combine(Folder(), stamp);
        if (!Directory.Exists(dir)) return "没有这份快照";
        try
        {
            Directory.Delete(dir, true);
            return "";
        }
        catch (Exception e)
        {
            return e.Message.Replace("\r", " ").Replace("\n", " ");
        }
    }
}
