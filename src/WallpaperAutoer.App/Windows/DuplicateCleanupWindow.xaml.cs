using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using WallpaperAutoer.Core.Models;
using WallpaperAutoer.Data;

namespace WallpaperAutoer.App.Windows;

public sealed class DuplicateRowViewModel : INotifyPropertyChanged
{
    private bool _isChecked;
    private BitmapSource? _thumbnail;

    public int GroupIndex { get; init; }
    public bool IsPrimaryInGroup { get; init; }
    public WallpaperItem Item { get; init; } = null!;
    public string HeaderText => $"[重复组 #{GroupIndex}]  {Item.FileName}  •  {Item.FileSize / 1024.0:F0} KB  {(IsPrimaryInGroup ? "(建议保留)" : "")}";

    public bool IsChecked
    {
        get => _isChecked;
        set { _isChecked = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChecked))); }
    }

    public BitmapSource? Thumbnail
    {
        get => _thumbnail;
        set { _thumbnail = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail))); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public partial class DuplicateCleanupWindow : Wpf.Ui.Controls.FluentWindow
{
    private readonly AppDatabase _db;
    private readonly DuplicateScannerService _scanner;
    private readonly ThumbnailService _thumbnails;
    private readonly ObservableCollection<DuplicateRowViewModel> _rows = new();

    public bool AnyDeleted { get; private set; }

    public DuplicateCleanupWindow(AppDatabase db, ThumbnailService thumbnails)
    {
        _db = db;
        _thumbnails = thumbnails;
        _scanner = new DuplicateScannerService(db);

        InitializeComponent();
        DuplicatesList.ItemsSource = _rows;
        Loaded += async (_, _) => await ScanAsync();
    }

    private async Task ScanAsync()
    {
        SummaryText.Text = "正在比对文件大小与 SHA-256 哈希...";
        _rows.Clear();
        var groups = await _scanner.FindDuplicatesAsync();

        int idx = 1;
        long wastedBytes = 0;
        foreach (var g in groups)
        {
            wastedBytes += g.FileSize * (g.Items.Count - 1);
            for (int i = 0; i < g.Items.Count; i++)
            {
                var vm = new DuplicateRowViewModel
                {
                    GroupIndex = idx,
                    IsPrimaryInGroup = i == 0,
                    IsChecked = i > 0,
                    Item = g.Items[i]
                };
                _rows.Add(vm);
                _ = LoadThumbAsync(vm);
            }
            idx++;
        }

        SummaryText.Text = groups.Count > 0
            ? $"发现 {groups.Count} 组重复图片，可释放约 {wastedBytes / (1024.0 * 1024.0):F1} MB"
            : "未发现任何重复图片";
        StatusText.Text = "默认已勾选每组除第 1 张外的冗余副本，可手动调整后点击删除。";
    }

    private async Task LoadThumbAsync(DuplicateRowViewModel vm)
    {
        var bmp = await _thumbnails.GetThumbnailAsync(vm.Item.FilePath);
        if (bmp != null)
            await Dispatcher.InvokeAsync(() => vm.Thumbnail = bmp);
    }

    private void AutoSelectBtn_Click(object sender, RoutedEventArgs e)
    {
        foreach (var r in _rows)
            r.IsChecked = !r.IsPrimaryInGroup;
    }

    private async void DeleteCheckedBtn_Click(object sender, RoutedEventArgs e)
    {
        var targets = _rows.Where(r => r.IsChecked).ToList();
        if (targets.Count == 0) return;

        if (MessageBox.Show($"确定从磁盘永久删除勾选的 {targets.Count} 个重复文件吗？", "确认清理", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        int deleted = 0;
        foreach (var t in targets)
        {
            try
            {
                if (File.Exists(t.Item.FilePath)) File.Delete(t.Item.FilePath);
                _db.DeleteWallpaperRecord(t.Item.Id);
                deleted++;
            }
            catch { }
        }

        AnyDeleted = deleted > 0;
        StatusText.Text = $"已清理 {deleted} 个重复文件";
        await ScanAsync();
    }
}
