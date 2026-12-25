using ArchVideo.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace ArchVideo;

public sealed partial class MainWindow
{
    private static readonly string[] VideoExtensions =
    {
        ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".flv", ".webm", ".ts", ".m2ts", ".mts",
        ".mpg", ".mpeg", ".m4v", ".3gp", ".3g2", ".ogv", ".ogm", ".vob", ".divx", ".asf",
        ".rm", ".rmvb", ".m2v", ".m1v", ".mpv", ".mxf",
    };

    private static readonly string[] SubtitleExtensions =
    {
        ".srt", ".ass", ".ssa", ".sub", ".vtt", ".idx",
    };

    private static readonly HashSet<string> VideoExtensionSet =
        new(VideoExtensions, StringComparer.OrdinalIgnoreCase);

    private readonly SemaphoreSlim _addPathsGate = new(1, 1);

    private nint Hwnd => WindowNative.GetWindowHandle(this);

    // ===================== Startup arguments =====================

    private void LoadStartupArgs()
    {
        try
        {
            var args = Environment.GetCommandLineArgs();
            if (args.Length <= 1) return;

            var paths = new List<string>();
            var folders = new List<string>();
            for (var i = 1; i < args.Length; i++)
            {
                var arg = args[i];
                if (File.Exists(arg)) paths.Add(arg);
                else if (Directory.Exists(arg)) folders.Add(arg);
            }

            if (folders.Count == 0)
            {
                if (paths.Count > 0) PlayStartupPaths(paths);
                return;
            }

            // Recursive folder enumeration can be slow (network drives, huge folders),
            // so it never runs on the UI thread during startup.
            _ = LoadStartupFoldersAsync(paths, folders);
        }
        catch { }
    }

    private void PlayStartupPaths(List<string> paths)
    {
        AddPaths(paths, autoPlayFirst: false);
        var index = FindIndexByPath(paths[0]);
        if (index >= 0) PlayAt(index, autoPlay: true);
    }

    private async Task LoadStartupFoldersAsync(List<string> paths, List<string> folders)
    {
        BeginPreparing();
        try
        {
            foreach (var folder in folders)
            {
                var scanned = await Task.Run(() => ScanFolder(folder));
                if (_isClosed) return;
                paths.AddRange(scanned);
            }

            if (paths.Count == 0 || _isClosed) return;

            await AddPathsAsync(paths, autoPlayFirst: false);
            if (_isClosed) return;

            var index = FindIndexByPath(paths[0]);
            if (index >= 0) PlayAt(index, autoPlay: true);
        }
        catch { }
        finally
        {
            EndPreparing();
        }
    }

    // ===================== Open =====================

    private async void OpenButton_Click(object sender, RoutedEventArgs e)
    {
        await AddFilesAsync();
    }

    private async void OpenFolderButton_Click(object sender, RoutedEventArgs e)
    {
        await AddFolderAsync();
    }

    private async void AddSubtitleButton_Click(object sender, RoutedEventArgs e)
    {
        await AddSubtitleAsync();
    }

    private async Task AddFilesAsync()
    {
        try
        {
            var picker = new FileOpenPicker { ViewMode = PickerViewMode.List, SuggestedStartLocation = PickerLocationId.VideosLibrary };
            foreach (var ext in VideoExtensions) picker.FileTypeFilter.Add(ext);
            InitializeWithWindow.Initialize(picker, Hwnd);

            var files = await picker.PickMultipleFilesAsync();
            if (files == null || files.Count == 0) return;

            var paths = files.Select(f => f.Path).ToList();
            var showPreparing = _current == null;
            if (showPreparing) BeginPreparing();
            try
            {
                await AddPathsAsync(paths);
            }
            finally
            {
                if (showPreparing) EndPreparing();
            }
        }
        catch { }
    }

    private async Task AddFolderAsync()
    {
        try
        {
            var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.VideosLibrary };
            picker.FileTypeFilter.Add("*");
            InitializeWithWindow.Initialize(picker, Hwnd);

            var folder = await picker.PickSingleFolderAsync();
            if (folder == null) return;

            var folderPath = folder.Path;
            var showPreparing = _current == null;
            if (showPreparing) BeginPreparing();
            try
            {
                var paths = await Task.Run(() => ScanFolder(folderPath));
                if (_isClosed) return;
                await AddPathsAsync(paths);
            }
            finally
            {
                if (showPreparing) EndPreparing();
            }
        }
        catch { }
    }

    private async Task AddSubtitleAsync()
    {
        try
        {
            var picker = new FileOpenPicker { ViewMode = PickerViewMode.List };
            foreach (var ext in SubtitleExtensions) picker.FileTypeFilter.Add(ext);
            InitializeWithWindow.Initialize(picker, Hwnd);

            var file = await picker.PickSingleFileAsync();
            if (file == null) return;

            _engine.AddSubtitle(file.Path);
        }
        catch { }
    }

    private static List<string> ScanFolder(string folder)
    {
        var result = new List<string>();
        try
        {
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                ReturnSpecialDirectories = false,
                // Skip junctions/symlinks so recursive scanning cannot loop.
                AttributesToSkip = System.IO.FileAttributes.ReparsePoint,
            };
            foreach (var file in Directory.EnumerateFiles(folder, "*", options))
            {
                if (VideoExtensionSet.Contains(Path.GetExtension(file)))
                {
                    result.Add(file);
                }
            }
        }
        catch { }
        return result;
    }

    // ===================== Playlist =====================

    /// <summary>
    /// Adds files to the playlist asynchronously. Item creation and deduplication happen
    /// off the UI thread for large batches, and insertion is chunked so animations keep running.
    /// </summary>
    private async Task AddPathsAsync(IEnumerable<string> paths, bool autoPlayFirst = true)
    {
        var list = paths as IList<string> ?? paths.ToList();
        if (list.Count == 0) return;

        await _addPathsGate.WaitAsync();
        try
        {
            if (_isClosed) return;

            var existing = new HashSet<string>(_view.Select(v => v.FilePath), StringComparer.OrdinalIgnoreCase);
            List<VideoItem> newItems;
            if (list.Count <= 64)
            {
                newItems = BuildNewItems(list, existing);
            }
            else
            {
                newItems = await Task.Run(() => BuildNewItems(list, existing));
                if (_isClosed) return;
            }

            var added = 0;
            foreach (var item in newItems)
            {
                _view.Add(item);
                added++;
                if ((added & 0x7F) == 0)
                {
                    UpdatePlaylistCount();
                    await Task.Delay(1);
                    if (_isClosed) return;
                }
            }

            if (added > 0) UpdatePlaylistCount();

            // Play the first requested file when nothing is loaded. This also covers
            // re-opening a file that is already in the playlist (for example after Stop).
            if (!autoPlayFirst || _current != null) return;

            var target = -1;
            foreach (var path in list)
            {
                target = FindIndexByPath(path);
                if (target >= 0) break;
            }
            if (target < 0 && _view.Count > 0) target = 0;
            if (target >= 0) PlayAt(target, autoPlay: true);
        }
        finally
        {
            _addPathsGate.Release();
        }
    }

    private static List<VideoItem> BuildNewItems(IList<string> list, HashSet<string> existing)
    {
        var result = new List<VideoItem>(list.Count);
        foreach (var path in list)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            if (existing.Add(path)) result.Add(new VideoItem(path));
        }
        return result;
    }

    private void AddPaths(IEnumerable<string> paths, bool autoPlayFirst = true)
    {
        if (paths is not IList<string> list) list = paths.ToList();

        var added = 0;
        foreach (var path in list)
        {
            if (FindIndexByPath(path) >= 0) continue;
            _view.Add(new VideoItem(path));
            added++;
        }

        if (added > 0) UpdatePlaylistCount();

        // Play the first requested file when nothing is loaded. This also covers
        // re-opening a file that is already in the playlist (for example after Stop).
        if (!autoPlayFirst || _current != null) return;

        var target = -1;
        foreach (var path in list)
        {
            target = FindIndexByPath(path);
            if (target >= 0) break;
        }
        if (target < 0 && _view.Count > 0) target = 0;
        if (target >= 0) PlayAt(target, autoPlay: true);
    }

    private int FindIndexByPath(string path)
    {
        for (var i = 0; i < _view.Count; i++)
        {
            if (string.Equals(_view[i].FilePath, path, StringComparison.OrdinalIgnoreCase)) return i;
        }
        return -1;
    }

    private void UpdatePlaylistCount() => PlaylistCountText.Text = _view.Count.ToString();

    private void PlaylistList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is VideoItem item)
        {
            PlayAt(_view.IndexOf(item), autoPlay: true);
        }
    }

    private void ClearPlaylistButton_Click(object sender, RoutedEventArgs e)
    {
        _engine.Unload();
        if (_current != null) _current.IsPlaying = false;
        _current = null;
        _pendingSeekSeconds = null;
        _seekTargetSeconds = null;
        _seekLockUntil = default;
        _comboPath = null;
        _hideTimer.Stop();
        SetTransportHidden(false);
        try { PlaylistList.SelectedIndex = -1; } catch { }
        _view.Clear();
        _shuffleBag.Clear();
        UpdatePlaylistCount();
        UpdatePlaybackUi();
    }

    // ===================== Navigation =====================

    private void PlayFile(string path, bool autoPlay)
    {
        var idx = FindIndexByPath(path);
        if (idx >= 0)
        {
            PlayAt(idx, autoPlay);
            return;
        }

        var item = new VideoItem(path);
        _view.Add(item);
        UpdatePlaylistCount();
        PlayAt(_view.Count - 1, autoPlay);
    }

    private void PlayAt(int index, bool autoPlay)
    {
        if (index < 0 || index >= _view.Count) return;

        if (_current != null) _current.IsPlaying = false;
        _current = _view[index];
        _current.ClearUnplayable();
        _current.IsPlaying = true;

        _pendingSeekSeconds = null;
        _seekTargetSeconds = null;
        _seekLockUntil = default;
        _comboPath = null;
        _hideTimer.Stop();
        SetTransportHidden(false);

        try
        {
            PlaylistList.SelectedIndex = index;
            PlaylistList.ScrollIntoView(_current);
        }
        catch { }

        var loadingName = Path.GetFileName(_current.FilePath);
        LoadingDetail.Text = string.IsNullOrWhiteSpace(loadingName) ? "Подготовка файла" : loadingName;

        _ = _engine.LoadAsync(_current.FilePath, autoPlay);
        UpdatePlaylistCount();
        UpdatePlaybackUi();
    }

    private void PlayNext(bool fromUser)
    {
        if (_view.Count == 0) return;

        if (_settings.Shuffle)
        {
            PlayNextShuffle();
            return;
        }

        var idx = _current != null ? _view.IndexOf(_current) : -1;

        if (!fromUser)
        {
            for (var i = idx + 1; i < _view.Count; i++)
            {
                if (_view[i].IsUnplayable) continue;
                PlayAt(i, autoPlay: true);
                return;
            }
            return;
        }

        var start = Math.Max(idx, -1);
        for (var n = 1; n <= _view.Count; n++)
        {
            var i = start + n;
            if (i >= _view.Count) i -= _view.Count;
            if (_view[i].IsUnplayable) continue;
            PlayAt(i, autoPlay: true);
            return;
        }
    }

    private void PlayPrevious(bool fromUser)
    {
        if (_view.Count == 0) return;

        var idx = _current != null ? _view.IndexOf(_current) : 0;
        for (var n = 1; n <= _view.Count; n++)
        {
            var i = idx - n;
            if (i < 0)
            {
                if (!fromUser)
                {
                    i = 0;
                }
                else
                {
                    i += _view.Count;
                }
            }
            if (_view[i].IsUnplayable) continue;
            PlayAt(i, autoPlay: true);
            return;
        }
    }

    private void PlayNextShuffle()
    {
        var candidates = _view.Where(v => v != _current && !v.IsUnplayable).ToList();
        if (candidates.Count == 0) return;

        _shuffleBag.RemoveAll(v => !_view.Contains(v) || v.IsUnplayable || v == _current);
        if (_shuffleBag.Count == 0)
        {
            _shuffleBag.AddRange(candidates);
        }

        var item = _shuffleBag[Random.Shared.Next(_shuffleBag.Count)];
        _shuffleBag.Remove(item);
        PlayAt(_view.IndexOf(item), autoPlay: true);
    }

    // ===================== Drag & drop =====================

    private void RootGrid_DragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            SetDragOverlayVisible(true);
        }
    }

    private void RootGrid_DragLeave(object sender, DragEventArgs e)
    {
        SetDragOverlayVisible(false);
    }

    private async void RootGrid_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        await ProcessDropAsync(e);
    }

    private void PlaylistList_DragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
        }
    }

    private async void PlaylistList_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        await ProcessDropAsync(e);
    }

    private async Task ProcessDropAsync(DragEventArgs e)
    {
        SetDragOverlayVisible(false);
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;

        var showPreparing = _current == null;
        if (showPreparing) BeginPreparing();
        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            var paths = new List<string>();
            foreach (var item in items)
            {
                switch (item)
                {
                    case StorageFile file:
                        paths.Add(file.Path);
                        break;
                    case StorageFolder folder:
                        var folderPath = folder.Path;
                        if (string.IsNullOrWhiteSpace(folderPath)) break;
                        var scanned = await Task.Run(() => ScanFolder(folderPath));
                        paths.AddRange(scanned);
                        break;
                }
            }

            if (!_isClosed) await AddPathsAsync(paths);
        }
        catch { }
        finally
        {
            if (showPreparing) EndPreparing();
        }
    }
}
