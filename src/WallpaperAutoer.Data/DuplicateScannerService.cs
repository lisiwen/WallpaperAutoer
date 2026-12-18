using System.IO;
using System.Security.Cryptography;
using WallpaperAutoer.Core.Models;

namespace WallpaperAutoer.Data;

public sealed record DuplicateGroup(string ContentHash, long FileSize, List<WallpaperItem> Items);

public sealed class DuplicateScannerService
{
    private readonly AppDatabase _db;

    public DuplicateScannerService(AppDatabase db)
    {
        _db = db;
    }

    public Task<List<DuplicateGroup>> FindDuplicatesAsync(CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var all = _db.QueryWallpapers();
            var sizeGroups = all
                .Where(x => x.FileSize > 0 && File.Exists(x.FilePath))
                .GroupBy(x => x.FileSize)
                .Where(g => g.Count() > 1);

            var hashBuckets = new Dictionary<string, List<WallpaperItem>>(StringComparer.OrdinalIgnoreCase);

            foreach (var sg in sizeGroups)
            {
                ct.ThrowIfCancellationRequested();
                foreach (var item in sg)
                {
                    ct.ThrowIfCancellationRequested();
                    string? hash = item.ContentHash;
                    if (string.IsNullOrEmpty(hash))
                    {
                        hash = ComputeFileSha256(item.FilePath);
                        if (!string.IsNullOrEmpty(hash))
                        {
                            item.ContentHash = hash;
                            _db.UpdateContentHash(item.Id, hash);
                        }
                    }

                    if (string.IsNullOrEmpty(hash)) continue;
                    if (!hashBuckets.TryGetValue(hash, out var list))
                    {
                        list = new List<WallpaperItem>();
                        hashBuckets[hash] = list;
                    }
                    list.Add(item);
                }
            }

            return hashBuckets
                .Where(kv => kv.Value.Count > 1)
                .Select(kv => new DuplicateGroup(kv.Key, kv.Value[0].FileSize, kv.Value.OrderBy(i => i.CreatedAtUtc).ToList()))
                .OrderByDescending(g => g.FileSize * (g.Items.Count - 1))
                .ToList();
        }, ct);
    }

    private static string? ComputeFileSha256(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            byte[] hash = SHA256.HashData(fs);
            return Convert.ToHexString(hash);
        }
        catch
        {
            return null;
        }
    }
}
