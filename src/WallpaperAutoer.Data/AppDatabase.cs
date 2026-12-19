using System.IO;
using Microsoft.Data.Sqlite;
using WallpaperAutoer.Core.Models;

namespace WallpaperAutoer.Data;

public sealed class AppDatabase : IDisposable
{
    private readonly string _connectionString;
    private readonly object _writeGate = new();

    public AppDatabase(string dbPath)
    {
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString();

        InitializeSchema();
    }

    private SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA foreign_keys=ON;";
        pragma.ExecuteNonQuery();
        return conn;
    }

    private void InitializeSchema()
    {
        lock (_writeGate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS folders (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    path TEXT NOT NULL UNIQUE,
                    display_name TEXT NOT NULL,
                    source_kind INTEGER NOT NULL DEFAULT 0,
                    include_subfolders INTEGER NOT NULL DEFAULT 1,
                    is_enabled INTEGER NOT NULL DEFAULT 1,
                    added_at_utc TEXT NOT NULL,
                    last_scanned_utc TEXT
                );

                CREATE TABLE IF NOT EXISTS wallpapers (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    folder_id INTEGER NOT NULL REFERENCES folders(id) ON DELETE CASCADE,
                    file_path TEXT NOT NULL UNIQUE,
                    file_name TEXT NOT NULL,
                    source_kind INTEGER NOT NULL DEFAULT 0,
                    file_size INTEGER NOT NULL DEFAULT 0,
                    width INTEGER NOT NULL DEFAULT 0,
                    height INTEGER NOT NULL DEFAULT 0,
                    created_at_utc TEXT NOT NULL,
                    modified_at_utc TEXT NOT NULL,
                    added_at_utc TEXT NOT NULL,
                    rating INTEGER NOT NULL DEFAULT 0,
                    is_favorite INTEGER NOT NULL DEFAULT 0,
                    tags TEXT NOT NULL DEFAULT '',
                    content_hash TEXT
                );

                CREATE INDEX IF NOT EXISTS idx_wallpapers_folder ON wallpapers(folder_id);
                CREATE INDEX IF NOT EXISTS idx_wallpapers_modified ON wallpapers(modified_at_utc DESC);
                CREATE INDEX IF NOT EXISTS idx_wallpapers_name ON wallpapers(file_name);
                """;
            cmd.ExecuteNonQuery();
        }
    }

    public List<WallpaperFolder> GetFolders()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, path, display_name, source_kind, include_subfolders, is_enabled, added_at_utc, last_scanned_utc FROM folders ORDER BY id";
        using var reader = cmd.ExecuteReader();
        var list = new List<WallpaperFolder>();
        while (reader.Read())
        {
            list.Add(new WallpaperFolder
            {
                Id = reader.GetInt64(0),
                Path = reader.GetString(1),
                DisplayName = reader.GetString(2),
                SourceKind = (SourceKind)reader.GetInt32(3),
                IncludeSubfolders = reader.GetInt32(4) != 0,
                IsEnabled = reader.GetInt32(5) != 0,
                AddedAtUtc = DateTime.Parse(reader.GetString(6)).ToUniversalTime(),
                LastScannedUtc = reader.IsDBNull(7) ? null : DateTime.Parse(reader.GetString(7)).ToUniversalTime()
            });
        }
        return list;
    }

    public WallpaperFolder AddOrGetFolder(string path, string? displayName = null, bool includeSubfolders = true, SourceKind sourceKind = SourceKind.Local)
    {
        string normalized = sourceKind == SourceKind.RemoteWebDav
            ? path.TrimEnd('/')
            : Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
        string name = string.IsNullOrWhiteSpace(displayName)
            ? Path.GetFileName(normalized)
            : displayName;
        if (string.IsNullOrWhiteSpace(name)) name = normalized;

        lock (_writeGate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO folders (path, display_name, source_kind, include_subfolders, is_enabled, added_at_utc)
                VALUES ($path, $name, $sk, $sub, 1, $now)
                ON CONFLICT(path) DO UPDATE SET include_subfolders = excluded.include_subfolders, source_kind = excluded.source_kind;
                SELECT id FROM folders WHERE path = $path;
                """;
            cmd.Parameters.AddWithValue("$path", normalized);
            cmd.Parameters.AddWithValue("$name", name);
            cmd.Parameters.AddWithValue("$sk", (int)sourceKind);
            cmd.Parameters.AddWithValue("$sub", includeSubfolders ? 1 : 0);
            cmd.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("O"));
            long id = Convert.ToInt64(cmd.ExecuteScalar());

            return new WallpaperFolder
            {
                Id = id,
                Path = normalized,
                DisplayName = name,
                SourceKind = sourceKind,
                IncludeSubfolders = includeSubfolders,
                IsEnabled = true
            };
        }
    }

    public void SetFolderIncludeSubfolders(long folderId, bool includeSubfolders)
    {
        lock (_writeGate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE folders SET include_subfolders = $sub WHERE id = $id";
            cmd.Parameters.AddWithValue("$sub", includeSubfolders ? 1 : 0);
            cmd.Parameters.AddWithValue("$id", folderId);
            cmd.ExecuteNonQuery();
        }
    }

    public void RemoveFolder(long folderId)
    {
        lock (_writeGate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM folders WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", folderId);
            cmd.ExecuteNonQuery();
        }
    }

    public int RemoveWallpapersUnderDirectory(string dirPath)
    {
        if (string.IsNullOrWhiteSpace(dirPath)) return 0;
        string norm = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dirPath)) + Path.DirectorySeparatorChar;
        lock (_writeGate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM wallpapers WHERE LOWER(file_path) LIKE LOWER($prefix)";
            cmd.Parameters.AddWithValue("$prefix", norm + "%");
            return cmd.ExecuteNonQuery();
        }
    }

    public void SyncFolderItems(long folderId, IReadOnlyList<WallpaperItem> scannedItems)
    {
        lock (_writeGate)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();

            // Load existing paths for this folder
            var existingPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var sel = conn.CreateCommand())
            {
                sel.Transaction = tx;
                sel.CommandText = "SELECT file_path FROM wallpapers WHERE folder_id = $fid";
                sel.Parameters.AddWithValue("$fid", folderId);
                using var r = sel.ExecuteReader();
                while (r.Read()) existingPaths.Add(r.GetString(0));
            }

            var currentSet = new HashSet<string>(scannedItems.Select(x => x.FilePath), StringComparer.OrdinalIgnoreCase);

            // Delete missing files
            using (var del = conn.CreateCommand())
            {
                del.Transaction = tx;
                del.CommandText = "DELETE FROM wallpapers WHERE folder_id = $fid AND file_path = $path";
                var pFid = del.Parameters.Add("$fid", SqliteType.Integer);
                var pPath = del.Parameters.Add("$path", SqliteType.Text);
                foreach (string oldPath in existingPaths)
                {
                    if (!currentSet.Contains(oldPath))
                    {
                        pFid.Value = folderId;
                        pPath.Value = oldPath;
                        del.ExecuteNonQuery();
                    }
                }
            }

            // Upsert scanned items
            using (var up = conn.CreateCommand())
            {
                up.Transaction = tx;
                up.CommandText = """
                    INSERT INTO wallpapers (folder_id, file_path, file_name, source_kind, file_size, width, height, created_at_utc, modified_at_utc, added_at_utc)
                    VALUES ($fid, $path, $name, $sk, $size, $w, $h, $cat, $mat, $now)
                    ON CONFLICT(file_path) DO UPDATE SET
                        folder_id = excluded.folder_id,
                        file_name = excluded.file_name,
                        file_size = excluded.file_size,
                        width = CASE WHEN excluded.width > 0 THEN excluded.width ELSE wallpapers.width END,
                        height = CASE WHEN excluded.height > 0 THEN excluded.height ELSE wallpapers.height END,
                        modified_at_utc = excluded.modified_at_utc;
                    """;

                var pFid = up.Parameters.Add("$fid", SqliteType.Integer);
                var pPath = up.Parameters.Add("$path", SqliteType.Text);
                var pName = up.Parameters.Add("$name", SqliteType.Text);
                var pSk = up.Parameters.Add("$sk", SqliteType.Integer);
                var pSize = up.Parameters.Add("$size", SqliteType.Integer);
                var pW = up.Parameters.Add("$w", SqliteType.Integer);
                var pH = up.Parameters.Add("$h", SqliteType.Integer);
                var pCat = up.Parameters.Add("$cat", SqliteType.Text);
                var pMat = up.Parameters.Add("$mat", SqliteType.Text);
                var pNow = up.Parameters.Add("$now", SqliteType.Text);
                string nowStr = DateTime.UtcNow.ToString("O");

                foreach (var item in scannedItems)
                {
                    pFid.Value = folderId;
                    pPath.Value = item.FilePath;
                    pName.Value = item.FileName;
                    pSk.Value = (int)item.SourceKind;
                    pSize.Value = item.FileSize;
                    pW.Value = item.Width;
                    pH.Value = item.Height;
                    pCat.Value = item.CreatedAtUtc.ToString("O");
                    pMat.Value = item.ModifiedAtUtc.ToString("O");
                    pNow.Value = nowStr;
                    up.ExecuteNonQuery();
                }
            }

            using (var updFolder = conn.CreateCommand())
            {
                updFolder.Transaction = tx;
                updFolder.CommandText = "UPDATE folders SET last_scanned_utc = $now WHERE id = $fid";
                updFolder.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("O"));
                updFolder.Parameters.AddWithValue("$fid", folderId);
                updFolder.ExecuteNonQuery();
            }

            tx.Commit();
        }
    }

    public List<WallpaperItem> QueryWallpapers(
        IReadOnlyCollection<long>? folderIds = null,
        string? searchQuery = null,
        bool favoritesOnly = false,
        int minRating = 0,
        OrientationFilter orientation = OrientationFilter.All)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();

        var clauses = new List<string>();
        if (folderIds is { Count: > 0 })
        {
            var idParams = new List<string>(folderIds.Count);
            int i = 0;
            foreach (long fid in folderIds)
            {
                string pname = $"$f{i++}";
                idParams.Add(pname);
                cmd.Parameters.AddWithValue(pname, fid);
            }
            clauses.Add($"folder_id IN ({string.Join(",", idParams)})");
        }

        if (!string.IsNullOrWhiteSpace(searchQuery))
        {
            clauses.Add("(file_name LIKE $q OR tags LIKE $q)");
            cmd.Parameters.AddWithValue("$q", $"%{searchQuery.Trim()}%");
        }

        if (favoritesOnly)
        {
            clauses.Add("is_favorite = 1");
        }

        if (minRating > 0)
        {
            clauses.Add("rating >= $minRating");
            cmd.Parameters.AddWithValue("$minRating", minRating);
        }

        if (orientation == OrientationFilter.Landscape)
        {
            clauses.Add("(width = 0 OR width >= height)");
        }
        else if (orientation == OrientationFilter.Portrait)
        {
            clauses.Add("(width > 0 AND height > width)");
        }

        string where = clauses.Count > 0 ? "WHERE " + string.Join(" AND ", clauses) : string.Empty;
        cmd.CommandText = $"""
            SELECT id, folder_id, file_path, file_name, source_kind, file_size, width, height,
                   created_at_utc, modified_at_utc, added_at_utc, rating, is_favorite, tags, content_hash
            FROM wallpapers
            {where}
            ORDER BY file_name COLLATE NOCASE ASC
            """;

        using var reader = cmd.ExecuteReader();
        var results = new List<WallpaperItem>();
        while (reader.Read())
        {
            results.Add(new WallpaperItem
            {
                Id = reader.GetInt64(0),
                FolderId = reader.GetInt64(1),
                FilePath = reader.GetString(2),
                FileName = reader.GetString(3),
                SourceKind = (SourceKind)reader.GetInt32(4),
                FileSize = reader.GetInt64(5),
                Width = reader.GetInt32(6),
                Height = reader.GetInt32(7),
                CreatedAtUtc = DateTime.Parse(reader.GetString(8)).ToUniversalTime(),
                ModifiedAtUtc = DateTime.Parse(reader.GetString(9)).ToUniversalTime(),
                AddedAtUtc = DateTime.Parse(reader.GetString(10)).ToUniversalTime(),
                Rating = reader.GetInt32(11),
                IsFavorite = reader.GetInt32(12) != 0,
                Tags = reader.GetString(13),
                ContentHash = reader.IsDBNull(14) ? null : reader.GetString(14)
            });
        }
        return results;
    }

    public void SetFavorite(long wallpaperId, bool isFavorite)
    {
        lock (_writeGate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE wallpapers SET is_favorite = $fav WHERE id = $id";
            cmd.Parameters.AddWithValue("$fav", isFavorite ? 1 : 0);
            cmd.Parameters.AddWithValue("$id", wallpaperId);
            cmd.ExecuteNonQuery();
        }
    }

    public void UpdateTagsAndRating(long wallpaperId, string tags, int rating)
    {
        lock (_writeGate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE wallpapers SET tags = $tags, rating = $rating WHERE id = $id";
            cmd.Parameters.AddWithValue("$tags", tags);
            cmd.Parameters.AddWithValue("$rating", Math.Clamp(rating, 0, 5));
            cmd.Parameters.AddWithValue("$id", wallpaperId);
            cmd.ExecuteNonQuery();
        }
    }

    public void UpdateContentHash(long wallpaperId, string hash)
    {
        lock (_writeGate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE wallpapers SET content_hash = $hash WHERE id = $id";
            cmd.Parameters.AddWithValue("$hash", hash);
            cmd.Parameters.AddWithValue("$id", wallpaperId);
            cmd.ExecuteNonQuery();
        }
    }

    public void UpdateDimensionsBatch(IReadOnlyList<(long Id, int Width, int Height)> updates)
    {
        if (updates.Count == 0) return;
        lock (_writeGate)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE wallpapers SET width = $w, height = $h WHERE id = $id";
            var pW = cmd.Parameters.Add("$w", SqliteType.Integer);
            var pH = cmd.Parameters.Add("$h", SqliteType.Integer);
            var pId = cmd.Parameters.Add("$id", SqliteType.Integer);

            foreach (var (id, w, h) in updates)
            {
                pW.Value = w;
                pH.Value = h;
                pId.Value = id;
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    public void UpsertDownloadedWallpaper(long folderId, WallpaperItem item)
    {
        lock (_writeGate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO wallpapers (folder_id, file_path, file_name, source_kind, file_size, width, height, created_at_utc, modified_at_utc, added_at_utc, tags)
                VALUES ($fid, $path, $name, $sk, $size, $w, $h, $cat, $mat, $now, $tags)
                ON CONFLICT(file_path) DO UPDATE SET
                    source_kind = excluded.source_kind,
                    tags = CASE WHEN excluded.tags <> '' THEN excluded.tags ELSE wallpapers.tags END,
                    width = excluded.width,
                    height = excluded.height;
                """;
            cmd.Parameters.AddWithValue("$fid", folderId);
            cmd.Parameters.AddWithValue("$path", item.FilePath);
            cmd.Parameters.AddWithValue("$name", item.FileName);
            cmd.Parameters.AddWithValue("$sk", (int)item.SourceKind);
            cmd.Parameters.AddWithValue("$size", item.FileSize);
            cmd.Parameters.AddWithValue("$w", item.Width);
            cmd.Parameters.AddWithValue("$h", item.Height);
            cmd.Parameters.AddWithValue("$cat", item.CreatedAtUtc.ToString("O"));
            cmd.Parameters.AddWithValue("$mat", item.ModifiedAtUtc.ToString("O"));
            cmd.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("O"));
            cmd.Parameters.AddWithValue("$tags", item.Tags);
            cmd.ExecuteNonQuery();
        }
    }

    public void DeleteWallpaperRecord(long wallpaperId)
    {
        lock (_writeGate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM wallpapers WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", wallpaperId);
            cmd.ExecuteNonQuery();
        }
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
    }
}
