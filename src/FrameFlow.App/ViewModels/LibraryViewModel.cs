using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FrameFlow.AWS;

namespace FrameFlow.App.ViewModels;

/// <summary>One file in the watched library folder.</summary>
public sealed class LibraryItem
{
    public string FilePath { get; set; } = "";
    public string FileName { get; set; } = "";
    public string Format { get; set; } = "";
    public DateTime DateModified { get; set; }
    public long FileSizeBytes { get; set; }
    public bool IsFavorite { get; set; }
}

/// <summary>
/// Left panel: watched-folder thumbnail grid (search/filter/favorites/recent)
/// plus the S3 browser (list/upload/download/share via CloudFront).
/// No AWS calls in the constructor — S3 listing is an explicit command.
/// </summary>
public partial class LibraryViewModel : ObservableObject
{
    private readonly IS3Service _s3;
    private readonly ICloudFrontService _cloudFront;
    private readonly AwsSettings _settings;
    private List<LibraryItem> _allItems = new();
    private HashSet<string> _favorites = new(StringComparer.OrdinalIgnoreCase);

    public static string FavoritesPath =>
        Path.Combine(App.AppDataFolder, "favorites.json");

    public LibraryViewModel(IS3Service s3, ICloudFrontService cloudFront, AwsSettings settings)
    {
        _s3 = s3;
        _cloudFront = cloudFront;
        _settings = settings;
        LoadFavorites();
    }

    /// <summary>MainViewModel sets this so S3 upload can grab the open file.</summary>
    public Func<string?>? CurrentFilePathProvider { get; set; }

    /// <summary>MainViewModel subscribes: open the file in the editor.</summary>
    public Action<string>? OpenRequested { get; set; }

    /// <summary>MainViewModel subscribes: open the file, then show Export As.</summary>
    public Action<string>? ExportRequested { get; set; }

    [ObservableProperty]
    private string _searchText = "";

    [ObservableProperty]
    private string _formatFilter = "All";

    public List<string> FormatFilters { get; } = new() { "All", "GIF", "APNG", "WebP" };

    [ObservableProperty]
    private string _libraryFolder = "";

    public ObservableCollection<LibraryItem> Items { get; } = new();
    public ObservableCollection<LibraryItem> RecentItems { get; } = new();
    public ObservableCollection<S3ObjectInfo> S3Objects { get; } = new();

    [ObservableProperty]
    private LibraryItem? _selectedItem;

    [ObservableProperty]
    private S3ObjectInfo? _selectedS3Object;

    [ObservableProperty]
    private string _statusMessage = "";

    [ObservableProperty]
    private bool _isBusy;

    partial void OnSearchTextChanged(string value) => ApplyFilter();
    partial void OnFormatFilterChanged(string value) => ApplyFilter();

    /// <summary>Scans the library folder (from settings, or Pictures as fallback).</summary>
    [RelayCommand]
    public void RefreshLibrary()
    {
        var folder = string.IsNullOrWhiteSpace(_settings.LibraryFolder)
            ? Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)
            : _settings.LibraryFolder;
        LibraryFolder = folder;
        _allItems.Clear();
        if (!Directory.Exists(folder))
        {
            StatusMessage = $"Library folder not found: {folder}";
            Items.Clear();
            return;
        }
        var exts = new[] { ".gif", ".apng", ".png", ".webp" };
        foreach (var file in Directory.EnumerateFiles(folder, "*.*", SearchOption.TopDirectoryOnly)
                     .Where(f => exts.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                     .Take(500))
        {
            var info = new FileInfo(file);
            var ext = info.Extension.TrimStart('.').ToUpperInvariant();
            _allItems.Add(new LibraryItem
            {
                FilePath = file,
                FileName = info.Name,
                Format = ext == "PNG" ? "APNG" : ext,
                DateModified = info.LastWriteTime,
                FileSizeBytes = info.Length,
                IsFavorite = _favorites.Contains(file),
            });
        }
        _allItems = _allItems.OrderByDescending(i => i.DateModified).ToList();
        ApplyFilter();
        StatusMessage = $"{_allItems.Count} file(s) in library.";
    }

    private void ApplyFilter()
    {
        var query = SearchText.Trim();
        var filtered = _allItems.Where(i =>
            (FormatFilter == "All" || i.Format.Equals(FormatFilter, StringComparison.OrdinalIgnoreCase)) &&
            (query.Length == 0 || i.FileName.Contains(query, StringComparison.OrdinalIgnoreCase)));
        Items.Clear();
        foreach (var item in filtered)
            Items.Add(item);
    }

    /// <summary>Reloads the Recently Opened list from %APPDATA%\FrameFlow\recent.json.</summary>
    public void RefreshRecent()
    {
        RecentItems.Clear();
        foreach (var path in MainViewModel.LoadRecentPaths())
        {
            if (!File.Exists(path))
                continue;
            var info = new FileInfo(path);
            RecentItems.Add(new LibraryItem
            {
                FilePath = path,
                FileName = info.Name,
                Format = info.Extension.TrimStart('.').ToUpperInvariant(),
                DateModified = info.LastWriteTime,
                FileSizeBytes = info.Length,
                IsFavorite = _favorites.Contains(path),
            });
        }
    }

    [RelayCommand]
    private void OpenSelected()
    {
        if (SelectedItem is not null)
            OpenRequested?.Invoke(SelectedItem.FilePath);
    }

    [RelayCommand]
    private void ExportSelected()
    {
        if (SelectedItem is not null)
            ExportRequested?.Invoke(SelectedItem.FilePath);
    }

    [RelayCommand]
    private void ToggleFavorite(LibraryItem? item)
    {
        if (item is null)
            return;
        if (_favorites.Contains(item.FilePath))
            _favorites.Remove(item.FilePath);
        else
            _favorites.Add(item.FilePath);
        item.IsFavorite = _favorites.Contains(item.FilePath);
        SaveFavorites();
        ApplyFilter();
    }

    [RelayCommand]
    private void DeleteFile(LibraryItem? item)
    {
        if (item is null)
            return;
        var result = MessageBox.Show($"Delete {item.FileName} permanently?", "Delete file",
            MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (result != MessageBoxResult.Yes)
            return;
        try
        {
            File.Delete(item.FilePath);
            RefreshLibrary();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Could not delete file: {ex.Message}", "Delete failed",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // ---- S3 browser ----

    [RelayCommand]
    private async Task ListS3Async()
    {
        if (string.IsNullOrWhiteSpace(_settings.S3Bucket))
        {
            MessageBox.Show("Set an S3 bucket in AWS Settings first (AWS menu).", "S3 not configured",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        IsBusy = true;
        StatusMessage = "Listing S3 objects…";
        try
        {
            var objects = await _s3.ListAsync(_settings.S3KeyPrefix);
            S3Objects.Clear();
            foreach (var obj in objects.OrderByDescending(o => o.LastModified))
                S3Objects.Add(obj);
            StatusMessage = $"{S3Objects.Count} object(s) in s3://{_settings.S3Bucket}/{_settings.S3KeyPrefix}";
        }
        catch (AwsServiceException ex)
        {
            MessageBox.Show(ex.Message, "S3 error", MessageBoxButton.OK, MessageBoxImage.Error);
            StatusMessage = "S3 listing failed.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task UploadCurrentToS3Async()
    {
        var path = CurrentFilePathProvider?.Invoke();
        if (path is null || !File.Exists(path))
        {
            MessageBox.Show("Open and save a file first, then upload it.", "Nothing to upload",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        await UploadFileToS3Async(path);
    }

    [RelayCommand]
    private async Task UploadFileToS3Async(string? path)
    {
        if (path is null || !File.Exists(path))
            return;
        if (string.IsNullOrWhiteSpace(_settings.S3Bucket))
        {
            MessageBox.Show("Set an S3 bucket in AWS Settings first (AWS menu).", "S3 not configured",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        IsBusy = true;
        StatusMessage = $"Uploading {Path.GetFileName(path)}…";
        try
        {
            var key = _settings.S3KeyPrefix + Path.GetFileName(path);
            var contentType = Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".gif" => "image/gif",
                ".webp" => "image/webp",
                ".apng" or ".png" => "image/png",
                _ => "application/octet-stream",
            };
            await using var stream = File.OpenRead(path);
            await _s3.UploadAsync(key, stream, contentType, null);
            var url = _cloudFront.GetShareableUrl(key);
            Clipboard.SetText(url);
            StatusMessage = $"Uploaded. Share URL copied to clipboard: {url}";
            await ListS3Async();
        }
        catch (AwsServiceException ex)
        {
            MessageBox.Show(ex.Message, "Upload failed", MessageBoxButton.OK, MessageBoxImage.Error);
            StatusMessage = "Upload failed.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task DownloadSelectedS3Async()
    {
        if (SelectedS3Object is null)
            return;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = Path.GetFileName(SelectedS3Object.Key),
            Filter = "All files|*.*",
        };
        if (dialog.ShowDialog() != true)
            return;
        IsBusy = true;
        try
        {
            await using var stream = await _s3.DownloadAsync(SelectedS3Object.Key);
            await using var file = File.Create(dialog.FileName);
            await stream.CopyToAsync(file);
            StatusMessage = $"Downloaded to {dialog.FileName}";
        }
        catch (AwsServiceException ex)
        {
            MessageBox.Show(ex.Message, "Download failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void CopyShareUrl(S3ObjectInfo? obj)
    {
        var target = obj ?? SelectedS3Object;
        if (target is null)
            return;
        var url = _cloudFront.GetShareableUrl(target.Key);
        Clipboard.SetText(url);
        StatusMessage = $"Share URL copied: {url}";
    }

    private void LoadFavorites()
    {
        try
        {
            if (File.Exists(FavoritesPath))
            {
                var list = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(FavoritesPath));
                if (list is not null)
                    _favorites = new HashSet<string>(list, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch
        {
            _favorites = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private void SaveFavorites()
    {
        try
        {
            Directory.CreateDirectory(App.AppDataFolder);
            File.WriteAllText(FavoritesPath, JsonSerializer.Serialize(_favorites.ToList()));
        }
        catch
        {
            // Favorites are best-effort; never crash the app over them.
        }
    }
}
