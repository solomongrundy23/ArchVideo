namespace ArchVideo.Models;

public sealed class AppSettings
{
    public int Volume { get; set; } = 80;          // 0-100 (libVLC scale)
    public bool Muted { get; set; }
    public double Speed { get; set; } = 1.0;
    public bool AudioPassthrough { get; set; }      // Dolby Atmos / DD+ / TrueHD / DTS-HD via HDMI/SPDIF
    public bool ToneMapping { get; set; } = true;   // HDR -> SDR tone mapping
    public string Theme { get; set; } = "Dark";
    public bool ShowSidebar { get; set; } = false;
    public bool AutoHideTransport { get; set; } = true;
    public bool Loop { get; set; }
    public bool Shuffle { get; set; }
    public string AspectRatio { get; set; } = "Default";
    public string? LastFile { get; set; }
    public double LastPosition { get; set; }        // seconds
    public List<string> Playlist { get; set; } = new();
    public int PlaylistIndex { get; set; }
}
