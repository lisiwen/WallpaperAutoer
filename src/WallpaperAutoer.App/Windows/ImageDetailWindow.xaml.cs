using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WallpaperAutoer.App.Services;
using WallpaperAutoer.Core.Models;
using WallpaperAutoer.Data;

namespace WallpaperAutoer.App.Windows;

public partial class ImageDetailWindow : Window
{
    private readonly List<WallpaperItem>? _items;
    private readonly RemoteSourceConfig? _remoteSource;
    private readonly List<RemoteImageEntry>? _remoteEntries;
    private readonly RemoteSourceService? _remoteService;
    private readonly MonitorManager _manager;
    private readonly AppDatabase _db;
    private int _index;

    private double _zoom = 1.0;
    private double _rotation;
    private bool _isDragging;
    private bool _hasDragged;
    private bool _mouseDownInsidePreview;
    private Point _dragStart;
    private Point _originOffset;
    private CancellationTokenSource? _loadCts;

    public event EventHandler? ItemDeleted;
    public event EventHandler? LibraryChanged;

    public ImageDetailWindow(
        IReadOnlyList<WallpaperItem> items,
        int startIndex,
        MonitorManager manager,
        AppDatabase db)
    {
        InitializeComponent();
        _items = items.ToList();
        _index = Math.Clamp(startIndex, 0, Math.Max(0, _items.Count - 1));
        _manager = manager;
        _db = db;

        InitializeControls(isRemote: false);
        LoadCurrent();
    }

    /// <summary>
    /// Show maximized on a specific monitor instead of the system primary screen.
    /// WPF's WindowState=Maximized always targets the primary monitor, so we place the
    /// window on the requested monitor first and maximize it there via Win32.
    /// </summary>
    public void ShowOnMonitor(WallpaperAutoer.Core.Services.MonitorDisplayInfo monitor)
    {
        Show();
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        // SW_SHOWMAXIMIZED (3) maximizes on the monitor that holds the window.
        SetWindowPos(hwnd, IntPtr.Zero,
            monitor.WorkLeft, monitor.WorkTop, monitor.WorkWidth, monitor.WorkHeight,
            0x0004); // SWP_NOZORDER
        ShowWindow(hwnd, 3);
    }

    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    public ImageDetailWindow(
        RemoteSourceConfig remoteSource,
        IReadOnlyList<RemoteImageEntry> entries,
        int startIndex,
        RemoteSourceService remoteService,
        MonitorManager manager,
        AppDatabase db)
    {
        InitializeComponent();
        _remoteSource = remoteSource;
        _remoteEntries = entries.ToList();
        _remoteService = remoteService;
        _index = Math.Clamp(startIndex, 0, Math.Max(0, _remoteEntries.Count - 1));
        _manager = manager;
        _db = db;

        InitializeControls(isRemote: true);
        LoadCurrent();
    }

    private void InitializeControls(bool isRemote)
    {
        MonitorTargetCombo.Items.Clear();
        foreach (var unit in _manager.Units.Values)
        {
            MonitorTargetCombo.Items.Add(new ComboBoxItem
            {
                Content = $"{unit.Display.FriendlyName} ({unit.Display.Width}x{unit.Display.Height})",
                Tag = unit.Display.DeviceName
            });
        }
        if (MonitorTargetCombo.Items.Count > 0)
            MonitorTargetCombo.SelectedIndex = 0;

        QuickDownloadFolderCombo.Items.Clear();
        foreach (var folder in _db.GetFolders().Where(f => f.SourceKind == SourceKind.Local))
        {
            QuickDownloadFolderCombo.Items.Add(new ComboBoxItem
            {
                Content = string.IsNullOrWhiteSpace(folder.DisplayName) ? folder.Path : folder.DisplayName,
                Tag = folder
            });
        }
        if (QuickDownloadFolderCombo.Items.Count > 0)
            QuickDownloadFolderCombo.SelectedIndex = 0;

        if (isRemote)
        {
            SourceBadgeText.Text = _remoteSource?.Kind == SourceKind.RemoteWebDav ? "WebDAV 远程" : "SMB 局域网";
            QuickDownloadBtn.Content = "下载到文件夹";
            FavoriteBtn.Visibility = Visibility.Collapsed;
            OpenFolderBtn.Visibility = Visibility.Collapsed;
            DeleteBtn.Visibility = Visibility.Visible;
        }
        else
        {
            SourceBadgeText.Text = "本地图库";
            QuickDownloadBtn.Content = "移动到文件夹";
            FavoriteBtn.Visibility = Visibility.Visible;
            OpenFolderBtn.Visibility = Visibility.Visible;
            DeleteBtn.Visibility = Visibility.Visible;
        }

        Closed += (_, _) => _loadCts?.Cancel();
    }

    private int TotalCount => _items?.Count ?? _remoteEntries?.Count ?? 0;

    private void ResetTransforms()
    {
        _zoom = 1.0;
        _rotation = 0;
        ImageScaleTransform.ScaleX = 1.0;
        ImageScaleTransform.ScaleY = 1.0;
        ImageRotateTransform.Angle = 0;
        ImageTranslateTransform.X = 0;
        ImageTranslateTransform.Y = 0;
        ZoomPercentText.Text = "100%";
        ResetViewBtn.Content = "自适应";
        PreviewArea.Cursor = Cursors.Arrow;
    }

    private async void LoadCurrent()
    {
        _loadCts?.Cancel();
        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;

        ResetTransforms();

        int total = TotalCount;
        PrevBtn.IsEnabled = _index > 0;
        NextBtn.IsEnabled = _index < total - 1;
        PrevBtn.Opacity = PrevBtn.IsEnabled ? 1.0 : 0.35;
        NextBtn.Opacity = NextBtn.IsEnabled ? 1.0 : 0.35;

        if (_items != null)
        {
            if (_index < 0 || _index >= _items.Count) return;
            var item = _items[_index];
            string sourceLabel = item.SourceKind switch
            {
                SourceKind.Wallhaven => "Wallhaven 在线下载",
                SourceKind.RemoteSmb => "SMB 下载到本地",
                SourceKind.RemoteWebDav => "WebDAV 下载到本地",
                _ => "本地文件夹"
            };
            SourceBadgeText.Text = sourceLabel;
            FileNameText.Text = item.FileName;
            PathText.Text = $"路径：{item.FilePath}";
            PathText.ToolTip = item.FilePath;
            string sizeText = item.FileSize > 0 ? FormatFileSize(item.FileSize) : "未知大小";
            string resText = item.Width > 0 && item.Height > 0 ? $"{item.Width}×{item.Height}" : "读取分辨率中...";
            string modText = item.ModifiedAtUtc != default ? item.ModifiedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "--";
            MetaText.Text = $"{resText} · {sizeText} · 修改于 {modText} · {_index + 1} / {total}";
            UpdateDetailDrawer(
                sourceLabel,
                Path.GetDirectoryName(item.FilePath) ?? "--",
                item.FilePath,
                resText,
                $"{sizeText} · 修改时间：{modText}",
                string.IsNullOrWhiteSpace(item.Tags) ? "无标签" : $"标签：{item.Tags}");
            UpdateFavoriteButton(item.IsFavorite);

            PreviewImage.Source = null;
            LoadingBadge.Visibility = Visibility.Visible;

            try
            {
                if (File.Exists(item.FilePath))
                {
                    var decoded = await Task.Run(() => DecodeFastForViewer(item.FilePath, ct), ct);
                    if (ct.IsCancellationRequested) return;
                    if (decoded != null)
                    {
                        PreviewImage.Source = decoded.Value.Bitmap;
                        string origRes = $"{decoded.Value.OrigWidth}×{decoded.Value.OrigHeight}";
                        MetaText.Text = $"{origRes} · {sizeText} · 修改于 {modText} · {_index + 1} / {total}";
                        DetailDimensionsText.Text = $"原始分辨率：{origRes}（视图按最高 2560px 优化解码）";
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch
            {
                PreviewImage.Source = null;
            }
            finally
            {
                if (!ct.IsCancellationRequested)
                    LoadingBadge.Visibility = Visibility.Collapsed;
            }
            return;
        }

        if (_remoteEntries != null && _remoteSource != null && _remoteService != null)
        {
            if (_index < 0 || _index >= _remoteEntries.Count) return;
            var entry = _remoteEntries[_index];
            string sourceLabel = _remoteSource.Kind == SourceKind.RemoteWebDav ? "WebDAV 远程" : "SMB 局域网";
            SourceBadgeText.Text = sourceLabel;
            FileNameText.Text = entry.FileName;
            PathText.Text = $"来源：{_remoteSource.Name} · {entry.RemotePathOrUrl}";
            PathText.ToolTip = entry.RemotePathOrUrl;
            string sizeText = entry.FileSize > 0 ? FormatFileSize(entry.FileSize) : "远程图片";
            MetaText.Text = $"{_remoteSource.Name} · {sizeText} · {_index + 1} / {total}";
            UpdateDetailDrawer(
                sourceLabel,
                $"{_remoteSource.Name} ({_remoteSource.Address})",
                entry.RemotePathOrUrl,
                "加载中...",
                sizeText,
                "远程原图流");
            PreviewImage.Source = null;
            LoadingBadge.Visibility = Visibility.Visible;

            try
            {
                byte[] bytes = await _remoteService.FetchBytesAsync(_remoteSource, entry.RemotePathOrUrl, ct);
                if (ct.IsCancellationRequested) return;
                if (bytes.Length > 0)
                {
                    var decoded = await Task.Run(() => DecodeBytesFastForViewer(bytes, ct), ct);
                    if (ct.IsCancellationRequested) return;
                    if (decoded != null)
                    {
                        PreviewImage.Source = decoded.Value.Bitmap;
                        string origRes = $"{decoded.Value.OrigWidth}×{decoded.Value.OrigHeight}";
                        string bytesText = FormatFileSize(bytes.Length);
                        MetaText.Text = $"{origRes} · {bytesText} · {_remoteSource.Name} · {_index + 1} / {total}";
                        DetailDimensionsText.Text = $"原始分辨率：{origRes}（视图按最高 2560px 优化解码）";
                        DetailSizeTimeText.Text = $"文件大小：{bytesText}";
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch
            {
                MetaText.Text = $"加载失败 · {_remoteSource.Name} · {_index + 1} / {total}";
            }
            finally
            {
                if (!ct.IsCancellationRequested)
                    LoadingBadge.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void UpdateDetailDrawer(string source, string origin, string fullPath, string dims, string sizeTime, string tags)
    {
        DetailSourceText.Text = $"图源类型：{source}";
        DetailOriginText.Text = $"所属目录/服务：{origin}";
        DetailPathFullText.Text = $"完整路径：{fullPath}";
        DetailDimensionsText.Text = $"原始分辨率：{dims}";
        DetailSizeTimeText.Text = $"大小与时间：{sizeTime}";
        DetailTagsText.Text = tags;
    }

    private static (BitmapSource Bitmap, int OrigWidth, int OrigHeight)? DecodeFastForViewer(string filePath, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var headerDecoder = BitmapDecoder.Create(fs, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        if (headerDecoder.Frames.Count == 0) return null;
        int origW = headerDecoder.Frames[0].PixelWidth;
        int origH = headerDecoder.Frames[0].PixelHeight;

        ct.ThrowIfCancellationRequested();
        fs.Position = 0;
        var bi = new BitmapImage();
        bi.BeginInit();
        bi.CacheOption = BitmapCacheOption.OnLoad;
        bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        const int maxSide = 2560;
        if (origW > maxSide || origH > maxSide)
        {
            if (origW >= origH) bi.DecodePixelWidth = maxSide;
            else bi.DecodePixelHeight = maxSide;
        }
        bi.StreamSource = fs;
        bi.EndInit();
        bi.Freeze();
        return (bi, origW, origH);
    }

    private static (BitmapSource Bitmap, int OrigWidth, int OrigHeight)? DecodeBytesFastForViewer(byte[] bytes, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var ms = new MemoryStream(bytes);
        var headerDecoder = BitmapDecoder.Create(ms, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        if (headerDecoder.Frames.Count == 0) return null;
        int origW = headerDecoder.Frames[0].PixelWidth;
        int origH = headerDecoder.Frames[0].PixelHeight;

        ct.ThrowIfCancellationRequested();
        ms.Position = 0;
        var bi = new BitmapImage();
        bi.BeginInit();
        bi.CacheOption = BitmapCacheOption.OnLoad;
        bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        const int maxSide = 2560;
        if (origW > maxSide || origH > maxSide)
        {
            if (origW >= origH) bi.DecodePixelWidth = maxSide;
            else bi.DecodePixelHeight = maxSide;
        }
        bi.StreamSource = ms;
        bi.EndInit();
        bi.Freeze();
        return (bi, origW, origH);
    }

    private void InfoBtn_Click(object sender, RoutedEventArgs e)
    {
        InfoDrawer.Visibility = InfoDrawer.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void CopyPathBtn_Click(object sender, RoutedEventArgs e)
    {
        string? path = _items != null && _index >= 0 && _index < _items.Count
            ? _items[_index].FilePath
            : _remoteEntries != null && _index >= 0 && _index < _remoteEntries.Count
                ? _remoteEntries[_index].RemotePathOrUrl
                : null;
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            Clipboard.SetText(path);
            CopyPathBtn.Content = "已复制 ✓";
        }
        catch { }
    }

    private void UpdateFavoriteButton(bool isFavorite)
    {
        FavoriteBtn.Content = isFavorite ? "★ 已收藏" : "☆ 收藏";
        FavoriteBtn.Foreground = isFavorite
            ? new SolidColorBrush(Color.FromRgb(251, 191, 36))
            : new SolidColorBrush(Color.FromRgb(242, 244, 248));
    }

    private static string FormatFileSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        return $"{bytes / (1024.0 * 1024.0):F2} MB";
    }

    private void ApplyZoom(double newZoom)
    {
        _zoom = Math.Clamp(newZoom, 0.5, 5.0);
        ImageScaleTransform.ScaleX = _zoom;
        ImageScaleTransform.ScaleY = _zoom;
        ZoomPercentText.Text = $"{Math.Round(_zoom * 100)}%";

        if (Math.Abs(_zoom - 1.0) < 0.05)
        {
            ImageTranslateTransform.X = 0;
            ImageTranslateTransform.Y = 0;
            ResetViewBtn.Content = "自适应";
            PreviewArea.Cursor = Cursors.Arrow;
        }
        else
        {
            ResetViewBtn.Content = "1:1 复位";
            PreviewArea.Cursor = _zoom > 1.05 ? Cursors.SizeAll : Cursors.Arrow;
        }
    }

    private void PreviewArea_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        double factor = e.Delta > 0 ? 1.15 : 1.0 / 1.15;
        ApplyZoom(_zoom * factor);
        e.Handled = true;
    }

    private void PreviewArea_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            if (Math.Abs(_zoom - 1.0) < 0.05 && Math.Abs(_rotation) < 0.1)
                ApplyZoom(2.0);
            else
                ResetTransforms();
            e.Handled = true;
            return;
        }

        _mouseDownInsidePreview = true;
        _isDragging = true;
        _hasDragged = false;
        _dragStart = e.GetPosition(PreviewArea);
        _originOffset = new Point(ImageTranslateTransform.X, ImageTranslateTransform.Y);
        PreviewArea.CaptureMouse();
    }

    private void PreviewArea_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDragging || e.LeftButton != MouseButtonState.Pressed) return;
        Point current = e.GetPosition(PreviewArea);
        double dx = current.X - _dragStart.X;
        double dy = current.Y - _dragStart.Y;

        if (!_hasDragged && (Math.Abs(dx) > 4 || Math.Abs(dy) > 4))
            _hasDragged = true;

        if (_zoom > 1.05)
        {
            ImageTranslateTransform.X = _originOffset.X + dx;
            ImageTranslateTransform.Y = _originOffset.Y + dy;
        }
    }

    private void PreviewArea_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        bool startedInside = _mouseDownInsidePreview;
        _mouseDownInsidePreview = false;
        if (_isDragging)
        {
            _isDragging = false;
            PreviewArea.ReleaseMouseCapture();
        }

        // Only click-to-close when press started inside PreviewArea, unzoomed, and not dragged
        if (startedInside && !_hasDragged && Math.Abs(_zoom - 1.0) < 0.05 && e.ClickCount == 1)
        {
            Close();
        }
    }

    private void ResetViewBtn_Click(object sender, RoutedEventArgs e) => ResetTransforms();

    private void RotateBtn_Click(object sender, RoutedEventArgs e)
    {
        _rotation = (_rotation + 90) % 360;
        ImageRotateTransform.Angle = _rotation;
    }

    private void FavoriteBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_items == null || _index < 0 || _index >= _items.Count) return;
        var item = _items[_index];
        bool nextFav = !item.IsFavorite;
        item.IsFavorite = nextFav;
        _db.SetFavorite(item.Id, nextFav);
        UpdateFavoriteButton(nextFav);
        LibraryChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OpenFolderBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_items == null || _index < 0 || _index >= _items.Count) return;
        var path = _items[_index].FilePath;
        if (!File.Exists(path)) return;
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{path}\"",
                UseShellExecute = true
            });
        }
        catch { }
    }

    private void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();

    private void PrevBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_index <= 0) return;
        _index--;
        LoadCurrent();
    }

    private void NextBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_index >= TotalCount - 1) return;
        _index++;
        LoadCurrent();
    }

    private async void ApplyBtn_Click(object sender, RoutedEventArgs e)
    {
        if (MonitorTargetCombo.SelectedItem is not ComboBoxItem { Tag: string monitorId }) return;

        if (_items != null && _index >= 0 && _index < _items.Count)
        {
            _manager.SetWallpaperOnMonitor(monitorId, _items[_index]);
            return;
        }

        if (_remoteEntries != null && _remoteSource != null && _remoteService != null &&
            _index >= 0 && _index < _remoteEntries.Count)
        {
            try
            {
                byte[] bytes = await _remoteService.FetchBytesAsync(_remoteSource, _remoteEntries[_index].RemotePathOrUrl);
                if (bytes.Length > 0)
                    await _manager.SetRemoteBytesOnMonitorAsync(monitorId, bytes);
            }
            catch { }
        }
    }

    private async void QuickDownloadBtn_Click(object sender, RoutedEventArgs e)
    {
        if (QuickDownloadFolderCombo.SelectedItem is not ComboBoxItem { Tag: WallpaperFolder targetFolder }) return;

        if (_items != null && _index >= 0 && _index < _items.Count)
        {
            MoveCurrentLocalItemToFolder(targetFolder.Path);
            return;
        }

        if (_remoteEntries != null && _remoteSource != null && _remoteService != null &&
            _index >= 0 && _index < _remoteEntries.Count)
        {
            try
            {
                var entry = _remoteEntries[_index];
                var downloaded = await _remoteService.DownloadToSpecificDirectoryAsync(
                    _remoteSource, entry, targetFolder.Path, _db);
                if (downloaded != null)
                {
                    LibraryChanged?.Invoke(this, EventArgs.Empty);
                    QuickDownloadBtn.Content = "已下载 ✓";
                }
            }
            catch { }
        }
    }

    private void MoveCurrentLocalItemToFolder(string targetFolderPath)
    {
        if (_items == null || _index < 0 || _index >= _items.Count) return;
        var item = _items[_index];
        if (!File.Exists(item.FilePath) || !Directory.Exists(targetFolderPath)) return;

        string destPath = Path.Combine(targetFolderPath, item.FileName);
        if (string.Equals(item.FilePath, destPath, StringComparison.OrdinalIgnoreCase)) return;

        try
        {
            if (File.Exists(destPath))
            {
                string stem = Path.GetFileNameWithoutExtension(item.FileName);
                string ext = Path.GetExtension(item.FileName);
                destPath = Path.Combine(targetFolderPath, $"{stem}_{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}{ext}");
            }
            File.Move(item.FilePath, destPath);
            _db.DeleteWallpaperRecord(item.Id);
            var folder = _db.AddOrGetFolder(targetFolderPath);
            item.FolderId = folder.Id;
            item.FilePath = destPath;
            item.FileName = Path.GetFileName(destPath);
            _db.UpsertDownloadedWallpaper(folder.Id, item);
            LibraryChanged?.Invoke(this, EventArgs.Empty);
            QuickDownloadBtn.Content = "已移动 ✓";
        }
        catch { }
    }

    private async void DeleteBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_items != null && _index >= 0 && _index < _items.Count)
        {
            var item = _items[_index];
            try
            {
                if (File.Exists(item.FilePath))
                    File.Delete(item.FilePath);
                _db.DeleteWallpaperRecord(item.Id);
                _items.RemoveAt(_index);
                ItemDeleted?.Invoke(this, EventArgs.Empty);

                if (_items.Count == 0)
                {
                    Close();
                    return;
                }
                if (_index >= _items.Count) _index = _items.Count - 1;
                LoadCurrent();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"删除失败：{ex.Message}", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            return;
        }

        if (_remoteEntries != null && _remoteSource != null && _remoteService != null &&
            _index >= 0 && _index < _remoteEntries.Count)
        {
            var entry = _remoteEntries[_index];
            try
            {
                bool ok = await _remoteService.DeleteRemoteFileAsync(_remoteSource, entry.RemotePathOrUrl);
                if (!ok)
                {
                    MessageBox.Show(this, "远程文件不存在或无删除权限。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                _remoteEntries.RemoveAt(_index);
                LibraryChanged?.Invoke(this, EventArgs.Empty);

                if (_remoteEntries.Count == 0)
                {
                    Close();
                    return;
                }
                if (_index >= _remoteEntries.Count) _index = _remoteEntries.Count - 1;
                LoadCurrent();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"远程删除失败：{ex.Message}", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }

    private static bool IsDeleteKeyMatch(Key pressed, string? configured)
    {
        if (pressed == Key.Delete)
            return string.IsNullOrWhiteSpace(configured) ||
                   string.Equals(configured, "Delete", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(configured, "Del", StringComparison.OrdinalIgnoreCase);
        return string.Equals(pressed.ToString(), configured, StringComparison.OrdinalIgnoreCase);
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.D0 || e.Key == Key.NumPad0)
        {
            ResetTransforms();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.R)
        {
            RotateBtn_Click(this, new RoutedEventArgs());
            e.Handled = true;
            return;
        }
        if (e.Key == Key.I)
        {
            InfoBtn_Click(this, new RoutedEventArgs());
            e.Handled = true;
            return;
        }

        var shortcuts = _manager.Settings.DetailShortcuts;
        string keyStr = e.Key.ToString();

        if (string.Equals(keyStr, shortcuts.PrevKey, StringComparison.OrdinalIgnoreCase))
        {
            PrevBtn_Click(this, new RoutedEventArgs());
            e.Handled = true;
            return;
        }
        if (string.Equals(keyStr, shortcuts.NextKey, StringComparison.OrdinalIgnoreCase))
        {
            NextBtn_Click(this, new RoutedEventArgs());
            e.Handled = true;
            return;
        }
        if (IsDeleteKeyMatch(e.Key, shortcuts.DeleteKey))
        {
            DeleteBtn_Click(this, new RoutedEventArgs());
            e.Handled = true;
            return;
        }

        if (_items != null)
        {
            foreach (var rule in shortcuts.MoveRules)
            {
                if (string.Equals(keyStr, rule.Key, StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(rule.TargetFolder))
                {
                    MoveCurrentLocalItemToFolder(rule.TargetFolder);
                    return;
                }
            }
        }
    }
}
