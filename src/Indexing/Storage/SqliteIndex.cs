using Microsoft.Data.Sqlite;

namespace DotFileExplorer.Indexing;

internal interface IIndexRepository
{
    void Initialize();
    void Apply(string path, Item? item);
    void ReplaceChildren(string path, IReadOnlyList<Item> items, CancellationToken cancellation);
    void Reset();
    void Optimize();
    void RecordFailure(string reason);
    void Verified(DateTimeOffset time);
    DateTimeOffset? LastVerified { get; }
    int Count { get; }
}

internal sealed class SqliteIndex(IndexPaths paths) : IIndexRepository, IDisposable
{
    private readonly SqliteConnection db = new(new SqliteConnectionStringBuilder
        { DataSource = paths.Database, Pooling = false }.ToString());

    public int Count { get; private set; }
    public DateTimeOffset? LastVerified { get; private set; }
    private SqliteCommand? upsert;

    public void Dispose()
    {
        upsert?.Dispose();
        db.Dispose();
    }

    private SqliteCommand Command(string sql, params string[] values)
    {
        var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        for (var i = 0; i < values.Length; i++) cmd.Parameters.AddWithValue("$p" + i, values[i]);
        return cmd;
    }

    private void Execute(string sql, params string[] values)
    {
        using var cmd = Command(sql, values);
        cmd.ExecuteNonQuery();
    }

    public void Initialize()
    {
        Directory.CreateDirectory(paths.DirectoryPath);
        db.Open();
        Execute("PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON;");
        using var version = Command("PRAGMA user_version");
        if ((long)version.ExecuteScalar()! > 1) throw new InvalidDataException("İndeks sürümü desteklenmiyor.");
        using var tx = db.BeginTransaction();
        Execute("""
            CREATE TABLE IF NOT EXISTS IndexRoots(path TEXT PRIMARY KEY);
            CREATE TABLE IF NOT EXISTS IndexMetadata(id INTEGER PRIMARY KEY, verified INTEGER);
            CREATE TABLE IF NOT EXISTS IndexFailures(id INTEGER PRIMARY KEY, message TEXT, created INTEGER);
            CREATE TABLE IF NOT EXISTS IndexEntries(
                id INTEGER PRIMARY KEY, key TEXT UNIQUE, path TEXT, parent TEXT, root TEXT REFERENCES IndexRoots(path)
                ON DELETE CASCADE, name TEXT, folded TEXT, folder INTEGER, hidden INTEGER);
            CREATE INDEX IF NOT EXISTS children ON IndexEntries(parent);
            CREATE INDEX IF NOT EXISTS roots ON IndexEntries(root);
            CREATE INDEX IF NOT EXISTS names ON IndexEntries(folded,path);
            CREATE VIRTUAL TABLE IF NOT EXISTS IndexEntriesFts USING fts5(folded,tokenize='trigram case_sensitive 1');
            CREATE TRIGGER IF NOT EXISTS added AFTER INSERT ON IndexEntries BEGIN
                INSERT INTO IndexEntriesFts(rowid,folded) VALUES(new.id,new.folded);
            END;
            CREATE TRIGGER IF NOT EXISTS removed AFTER DELETE ON IndexEntries BEGIN
                DELETE FROM IndexEntriesFts WHERE rowid=old.id;
            END;
            CREATE TRIGGER IF NOT EXISTS changed AFTER UPDATE OF folded ON IndexEntries BEGIN
                UPDATE IndexEntriesFts SET folded=new.folded WHERE rowid=new.id;
            END;
            PRAGMA user_version=1;
            """);
        foreach (var old in Strings("SELECT path FROM IndexRoots").Except(paths.Roots))
            Execute("DELETE FROM IndexRoots WHERE path=$p0", old);
        foreach (var root in paths.Roots) Execute("INSERT OR IGNORE INTO IndexRoots VALUES($p0)", root);
        using var last = Command("SELECT verified FROM IndexMetadata WHERE id=1");
        if (last.ExecuteScalar() is long seconds) LastVerified = DateTimeOffset.FromUnixTimeSeconds(seconds);
        tx.Commit();
        UpdateCount();
    }

    private List<string> Strings(string sql, params string[] values)
    {
        using var cmd = Command(sql, values);
        using var reader = cmd.ExecuteReader();
        var result = new List<string>();
        while (reader.Read()) result.Add(reader.GetString(0));
        return result;
    }

    private void UpdateCount()
    {
        using var cmd = Command("SELECT count(*) FROM IndexEntries");
        Count = (int)(long)cmd.ExecuteScalar()!;
    }

    private void Remove(string key)
    {
        var prefix = IndexPaths.Prefix(key);
        Execute("DELETE FROM IndexEntries WHERE key=$p0 OR (key >= $p1 AND key < $p2)",
            key, prefix, key + (char)(Path.DirectorySeparatorChar + 1));
    }

    private void Write(Item item, SqliteTransaction tx, bool checkExisting = true)
    {
        var name = Path.GetFileName(item.Path);
        var key = IndexPaths.Key(item.Path);
        if (checkExisting && !item.Folder)
        {
            using var old = Command("SELECT folder FROM IndexEntries WHERE key=$p0", key);
            if (old.ExecuteScalar() is 1L) Remove(key);
        }
        upsert ??= Command("""
            INSERT INTO IndexEntries(key,path,parent,root,name,folded,folder,hidden)
            VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6,$p7)
            ON CONFLICT(key) DO UPDATE SET path=excluded.path,name=excluded.name,folded=excluded.folded,
                folder=excluded.folder,hidden=excluded.hidden,root=excluded.root
            WHERE path<>excluded.path OR folder<>excluded.folder OR hidden<>excluded.hidden OR root<>excluded.root
            """, "", "", "", "", "", "", "", "");
        upsert.Transaction = tx;
        var values = upsert.Parameters;
        values[0].Value = key;
        values[1].Value = item.Path;
        values[2].Value = IndexPaths.Key(Path.GetDirectoryName(item.Path)!);
        values[3].Value = item.Root;
        values[4].Value = name;
        values[5].Value = IndexPaths.Fold(name);
        values[6].Value = item.Folder;
        values[7].Value = item.Hidden;
        upsert.ExecuteNonQuery();
    }

    public void Apply(string path, Item? item)
    {
        using var tx = db.BeginTransaction();
        if (item == null) Remove(IndexPaths.Key(path));
        else Write(item, tx);
        tx.Commit();
        UpdateCount();
    }

    public void ReplaceChildren(string path, IReadOnlyList<Item> items, CancellationToken cancellation)
    {
        var missing = new Dictionary<string, Item>();
        using (var cmd = Command("SELECT key,path,root,folder,hidden FROM IndexEntries WHERE parent=$p0", IndexPaths.Key(path)))
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
                missing.Add(reader.GetString(0), new(reader.GetString(1), reader.GetString(2),
                    reader.GetBoolean(3), reader.GetBoolean(4)));
        }
        using var tx = db.BeginTransaction();
        foreach (var item in items)
        {
            cancellation.ThrowIfCancellationRequested();
            if (missing.Remove(IndexPaths.Key(item.Path), out var old) && old == item) continue;
            Write(item, tx, old is { Folder: true });
        }
        foreach (var key in missing.Keys) Remove(key);
        tx.Commit();
        UpdateCount();
    }

    public void Reset()
    {
        Execute("DELETE FROM IndexEntries; DELETE FROM IndexFailures; DELETE FROM IndexMetadata;");
        Count = 0;
        LastVerified = null;
    }

    public void Optimize() => Execute("PRAGMA optimize");

    public void RecordFailure(string reason) => Execute("""
        INSERT INTO IndexFailures(message,created) VALUES($p0,unixepoch());
        DELETE FROM IndexFailures WHERE id <= (SELECT max(id)-100 FROM IndexFailures);
        """, reason);

    public void Verified(DateTimeOffset time)
    {
        Execute("INSERT OR REPLACE INTO IndexMetadata VALUES(1,unixepoch())");
        LastVerified = time;
    }
}
