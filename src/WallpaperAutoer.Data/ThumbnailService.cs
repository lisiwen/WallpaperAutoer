using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media.Imaging;

namespace WallpaperAutoer.Data;

/// <summary>
/// Background WIC thumbnail decoder with persistent disk cache and bounded in-memory LRU cache.
/// </summary>
public sealed class ThumbnailService
{
    private readonly string _cacheDir;
    private readonly ConcurrentDictionary<string, BitmapSource> _memoryCache = new();
    private readonly ConcurrentQueue<string> _lruOrder = new();
    private readonly SemaphoreSlim _decodeGate = new(Math.Max(2, Environment.ProcessorCount / 2));
    private const int MaxMemoryEntries = 600;
    private const int ThumbnailWidth = 320;

    public ThumbnailService(string cacheDirectory)
    {
        _cacheDir = cacheDirectory;
        Directory.CreateDirectory(_cacheDir);
    }

    public async Task<BitmapSource?> GetThumbnailAsync(string filePath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return null;

        if (_memoryCache.TryGetValue(filePath, out var cached))
            return cached;

        await _decodeGate.WaitAsync(ct);
        try
        {
            if (_memoryCache.TryGetValue(filePath, out cached))
                return cached;

            return await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                string diskPath = GetDiskCachePath(filePath);
                BitmapSource? bmp = null;

                if (File.Exists(diskPath))
                {
                    bmp = LoadFrozenBitmap(diskPath, 0);
                }

                if (bmp == null)
                {
                    bmp = LoadFrozenBitmap(filePath, ThumbnailWidth);
                    if (bmp != null)
                    {
                        SaveJpegToDisk(bmp, diskPath);
                    }
                }

                if (bmp != null)
                {
                    AddToMemoryCache(filePath, bmp);
                }
                return bmp;
            }, ct);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        finally
        {
            _decodeGate.Release();
        }
    }

    private void AddToMemoryCache(string key, BitmapSource bmp)
    {
        if (_memoryCache.TryAdd(key, bmp))
        {
            _lruOrder.Enqueue(key);
            while (_memoryCache.Count > MaxMemoryEntries && _lruOrder.TryDequeue(out string? oldest))
            {
                _memoryCache.TryRemove(oldest, out _);
            }
        }
    }

    public long GetDiskCacheBytes()
    {
        long total = 0;
        try
        {
            if (Directory.Exists(_cacheDir))
            {
                foreach (var fi in new DirectoryInfo(_cacheDir).EnumerateFiles("*", SearchOption.TopDirectoryOnly))
                    total += fi.Length;
            }
        }
        catch { }
        return total;
    }

    public int ClearAllCache()
    {
        _memoryCache.Clear();
        while (_lruOrder.TryDequeue(out _)) { }
        int deleted = 0;
        try
        {
            if (Directory.Exists(_cacheDir))
            {
                foreach (var f in Directory.EnumerateFiles(_cacheDir, "*.jpg"))
                {
                    try { File.Delete(f); deleted++; } catch { }
                }
            }
        }
        catch { }
        return deleted;
    }

    private string GetDiskCachePath(string filePath)
    {
        long ticks = 0;
        try { ticks = File.GetLastWriteTimeUtc(filePath).Ticks; } catch { }
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{filePath}|{ticks}"));
        string hex = Convert.ToHexString(hash)[..24];
        return Path.Combine(_cacheDir, $"{hex}.jpg");
    }

    private static BitmapSource? LoadFrozenBitmap(string path, int decodeWidth)
    {
        try
        {
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (decodeWidth > 0)
                bi.DecodePixelWidth = decodeWidth;
            bi.UriSource = new Uri(path, UriKind.Absolute);
            bi.EndInit();
            bi.Freeze();
            return bi;
        }
        catch
        {
            return null;
        }
    }

    private static void SaveJpegToDisk(BitmapSource source, string destPath)
    {
        try
        {
            var encoder = new JpegBitmapEncoder { QualityLevel = 82 };
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var fs = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None);
            encoder.Save(fs);
        }
        catch
        {
        }
    }
}
