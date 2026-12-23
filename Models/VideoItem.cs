using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;

namespace ArchVideo.Models;

public sealed class VideoItem : INotifyPropertyChanged
{
    private string _title;
    private string _format;
    private TimeSpan _duration;
    private string _resolution = string.Empty;
    private bool _isPlaying;
    private bool _isUnplayable;

    public VideoItem(string filePath)
    {
        FilePath = filePath;
        _title = Path.GetFileNameWithoutExtension(filePath);
        _format = Path.GetExtension(filePath).TrimStart('.').ToUpperInvariant();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string FilePath { get; }
    public string FileName => Path.GetFileName(FilePath);
    public string Title => _title;
    public string DisplayTitle => string.IsNullOrWhiteSpace(_title) ? Path.GetFileNameWithoutExtension(FilePath) : _title;
    public string FormatText => _format;
    public string ResolutionText => string.IsNullOrWhiteSpace(_resolution) ? "—" : _resolution;
    public string TooltipText => FilePath;
    public TimeSpan Duration => _duration;
    public bool IsEnriched { get; private set; }

    public string DurationText => _duration > TimeSpan.Zero
        ? (_duration.TotalHours >= 1 ? _duration.ToString(@"h\:mm\:ss") : _duration.ToString(@"m\:ss"))
        : "—";

    public string MetaText
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(_resolution)) parts.Add(_resolution);
            if (_duration > TimeSpan.Zero) parts.Add(DurationText);
            parts.Add(_format);
            return string.Join(" · ", parts);
        }
    }

    public bool IsPlaying
    {
        get => _isPlaying;
        set
        {
            if (_isPlaying == value) return;
            _isPlaying = value;
            Raise(nameof(IsPlaying));
            Raise(nameof(PlayingVisibility));
        }
    }

    public Visibility PlayingVisibility => _isPlaying ? Visibility.Visible : Visibility.Collapsed;
    public bool IsUnplayable => _isUnplayable;

    public void MarkUnplayable()
    {
        if (_isUnplayable) return;
        _isUnplayable = true;
        Raise(nameof(IsUnplayable));
    }

    public void ClearUnplayable()
    {
        if (!_isUnplayable) return;
        _isUnplayable = false;
        Raise(nameof(IsUnplayable));
    }

    public void ApplyMeta(TimeSpan duration, string resolution)
    {
        _duration = duration;
        if (!string.IsNullOrWhiteSpace(resolution)) _resolution = resolution;
        IsEnriched = true;
        Raise(nameof(Duration));
        Raise(nameof(DurationText));
        Raise(nameof(ResolutionText));
        Raise(nameof(MetaText));
    }

    private void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
