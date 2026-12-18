using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using WallpaperAutoer.Data;

namespace WallpaperAutoer.App.Windows;

/// <summary>Lightweight full-image viewer for Wallhaven results (works before or after download).</summary>
public partial class WallhavenViewerWindow : Wpf.Ui.Controls.FluentWindow
{
    private readonly IReadOnlyList<WallhavenSearchItem> _items;
    private readonly WallhavenService _service;
    private readonly Action<WallhavenSearchItem> _downloadAction;
    private readonly HashSet<string> _loadedUrls = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, BitmapSource> _imageCache = new(StringComparer.OrdinalIgnoreCase);
    private int _index;
    private CancellationTokenSource? _loadCts;

    public WallhavenViewerWindow(
        IReadOnlyList<WallhavenSearchItem> items,
        int startIndex,
        WallhavenService service,
        Action<WallhavenSearchItem> downloadAction)
    {
        InitializeComponent();
        _items = items;
        _index = Math.Clamp(startIndex, 0, Math.Max(0, _items.Count - 1));
        _service = service;
        _downloadAction = downloadAction;
        LoadCurrent();

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Left) { Prev(); e.Handled = true; }
            else if (e.Key == Key.Right) { Next(); e.Handled = true; }
            else if (e.Key == Key.Escape) { Close(); e.Handled = true; }
        };
    }

    private WallhavenSearchItem? Current => _index >= 0 && _index < _items.Count ? _items[_index] : null;

    private void UpdateInfo()
    {
        var item = Current;
        if (item == null) return;
        InfoText.Text = $"Wallhaven {item.Id}";
        SubInfoText.Text = $"{item.Resolution}  •  {item.Category}  •  Purity {item.Purity}  •  {item.FileSize / 1024.0:F0} KB";
        CounterText.Text = $"{_index + 1} / {_items.Count}";
        PrevBtn.Visibility = _items.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        NextBtn.Visibility = _items.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        DownloadBtn.IsEnabled = true;
    }

    private async void LoadCurrent()
    {
        _loadCts?.Cancel();
        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;
        var item = Current;
        if (item == null) return;
        UpdateInfo();

        ErrorText.Visibility = Visibility.Collapsed;
        LoadingPanel.Visibility = Visibility.Visible;

        try
        {
            BitmapSource? bmp = null;
            string url = item.ImagePath;
            if (_imageCache.TryGetValue(url, out var cached))
            {
                bmp = cached;
            }
            else
            {
                byte[] bytes = await _service.DownloadFullImageBytesAsync(url, ct);
                if (ct.IsCancellationRequested) return;
                await Task.Run(() =>
                {
                    using var ms = new System.IO.MemoryStream(bytes);
                    var bi = new BitmapImage();
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.StreamSource = ms;
                    bi.EndInit();
                    bi.Freeze();
                    bmp = bi;
                }, ct);
                if (bmp != null) _imageCache[url] = bmp;
            }

            if (ct.IsCancellationRequested) return;
            MainImage.Source = bmp;
            LoadingPanel.Visibility = Visibility.Collapsed;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested) return;
            LoadingPanel.Visibility = Visibility.Collapsed;
            ErrorText.Text = $"原图加载失败：{ex.Message}\n可尝试下载后从本地图库查看。";
            ErrorText.Visibility = Visibility.Visible;
        }
    }

    private void Prev() { if (_index > 0) { _index--; LoadCurrent(); } }
    private void Next() { if (_index < _items.Count - 1) { _index++; LoadCurrent(); } }

    private void PrevBtn_Click(object sender, RoutedEventArgs e) => Prev();
    private void NextBtn_Click(object sender, RoutedEventArgs e) => Next();
    private void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();

    private void DownloadBtn_Click(object sender, RoutedEventArgs e)
    {
        var item = Current;
        if (item == null) return;
        _downloadAction(item);
    }

    private void ImageArea_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Double-click to close, matching common lightbox behavior.
        if (e.ClickCount == 2) Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _imageCache.Clear();
        base.OnClosed(e);
    }
}
