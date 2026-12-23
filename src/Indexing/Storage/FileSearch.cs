using DotFileExplorer.Core.Browsing;
using DotFileExplorer.Core.Indexing;
using Microsoft.Data.Sqlite;

namespace DotFileExplorer.Indexing;

public sealed class FileSearch(IndexPaths paths) : IFileSearchService
{
    public Task<IReadOnlyList<DirectoryEntry>> SearchAsync(string text, bool showHidden, CancellationToken cancellation) =>
        Task.Run<IReadOnlyList<DirectoryEntry>>(() =>
        {
            var term = IndexPaths.Fold(text.Trim());
            if (term.Length == 0 || paths.Roots.Count == 0 || !File.Exists(paths.Database)) return [];
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = paths.Database, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 1 }.ToString());
            db.Open();
            using var cmd = db.CreateCommand();
            var roots = paths.Roots.Select((root, i) => cmd.Parameters.AddWithValue("$root" + i, root).ParameterName).ToArray();
            var filter = $"root IN ({string.Join(',', roots)}) AND (hidden=0 OR $hidden)";
            cmd.Parameters.AddWithValue("$term", term);
            cmd.Parameters.AddWithValue("$end", term + "\U0010ffff");
            cmd.Parameters.AddWithValue("$hidden", showHidden);
            var entries = new List<DirectoryEntry>();

            // Sorted prefix results include exact matches first. Skip the trigram
            // index entirely when the first page can be served from the B-tree.
            using var snapshot = db.BeginTransaction(deferred: true);
            cmd.Transaction = snapshot;
            Read($"""
                SELECT name,path,folder FROM IndexEntries INDEXED BY names
                WHERE folded >= $term AND folded < $end AND {filter}
                ORDER BY folded,path LIMIT 100
                """);
            if (entries.Count < 100 && term.EnumerateRunes().Take(3).Count() == 3)
            {
                cmd.Parameters.AddWithValue("$phrase", "\"" + term.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"");
                cmd.Parameters.AddWithValue("$remaining", 100 - entries.Count);
                Read($"""
                    SELECT name,path,folder FROM IndexEntries
                    WHERE id IN (SELECT rowid FROM IndexEntriesFts WHERE IndexEntriesFts MATCH $phrase)
                        AND instr(folded,$term)>1 AND {filter}
                    ORDER BY folded,path LIMIT $remaining
                    """);
            }
            return entries;

            void Read(string sql)
            {
                cancellation.ThrowIfCancellationRequested();
                cmd.CommandText = sql;
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    cancellation.ThrowIfCancellationRequested();
                    entries.Add(new(reader.GetString(0), reader.GetString(1), reader.GetBoolean(2)));
                }
            }
        }, cancellation);
}
