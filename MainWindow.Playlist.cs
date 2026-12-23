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

    private nint Hwnd => WindowNative.GetWindowHandle(this);

    // ===================== Startup arguments =====================

    private void LoadStartupArgs()
    {
        try
        {
            var args = Environment.GetCommandLineArgs();
            if (args.Length <= 1) return;

            var paths = new List<string>();
            for (var i = 1; i < args.Length; i++)
            {
                var arg = args[i];
                if (File.Exists(arg)) paths.Add(arg);
                else if (Directory.Exists(arg)) paths.AddRange(ScanFolder(arg));
            }

            if (paths.Count == 0) return;

            AddPaths(paths);
            var index = FindIndexByPath(paths[0]);
            if (index >= 0) PlayAt(index, autoPlay: true);
        }
        catch { }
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

            AddPaths(files.Select(f => f.Path));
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

            var paths = ScanFolder(folder.Path);
            AddPaths(paths);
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

    private static IEnumerable<string> ScanFolder(string folder)
    {
        var result = new List<string>();
        try
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*.*", SearchOption.AllDirectories))
            {
                if (VideoExtensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
                {
                    result.Add(file);
                }
            }
        }
        catch { }
        return result;
    }

    // ===================== Playlist =====================

    private void AddPaths(IEnumerable<string> paths)
    {
        var added = 0;
        foreach (var path in paths)
        {
            if (FindIndexByPath(path) >= 0) continue;
            _view.Add(new VideoItem(path));
            added++;
        }

        if (added == 0) return;
        UpdatePlaylistCount();

        if (_current == null && _view.Count > 0)
        {
            PlayAt(0, autoPlay: false);
        }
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
        _comboPath = null;
        _engine.Load(_current.FilePath, autoPlay);
        UpdatePlaylistCount();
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
        var next = idx + 1;
        if (next >= _view.Count)
        {
            if (!fromUser) return;
            next = 0;
        }
        PlayAt(next, autoPlay: true);
    }

    private void PlayPrevious(bool fromUser)
    {
        if (_view.Count == 0) return;

        var idx = _current != null ? _view.IndexOf(_current) : 0;
        var prev = idx - 1;
        if (prev < 0) prev = fromUser ? _view.Count - 1 : 0;
        PlayAt(prev, autoPlay: true);
    }

    private void PlayNextShuffle()
    {
        if (_shuffleBag.Count == 0)
        {
            _shuffleBag.AddRange(_view.Where(v => v != _current));
        }
        if (_shuffleBag.Count == 0) return;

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
            DragOverlay.Visibility = Visibility.Visible;
        }
    }

    private void RootGrid_DragLeave(object sender, DragEventArgs e)
    {
        DragOverlay.Visibility = Visibility.Collapsed;
    }

    private async void RootGrid_Drop(object sender, DragEventArgs e)
    {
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
        await ProcessDropAsync(e);
    }

    private async Task ProcessDropAsync(DragEventArgs e)
    {
        DragOverlay.Visibility = Visibility.Collapsed;
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;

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
                        paths.AddRange(ScanFolder(folder.Path));
                        break;
                }
            }
            AddPaths(paths);
        }
        catch { }
    }
}
