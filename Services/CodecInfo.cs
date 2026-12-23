using System.Text;
using LibVLCSharp.Shared;

namespace ArchVideo.Services;

/// <summary>
/// Converts libVLC FourCC values and track descriptors into human-readable strings.
/// This mirrors how VLC's own info panel maps codec identifiers to names.
/// </summary>
public static class CodecInfo
{
    private static readonly Dictionary<string, string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        // video
        ["h264"] = "H.264 / AVC", ["avc1"] = "H.264 / AVC", ["avc3"] = "H.264 / AVC",
        ["hev1"] = "H.265 / HEVC", ["hvc1"] = "H.265 / HEVC",
        ["vp09"] = "VP9", ["vp90"] = "VP9", ["av01"] = "AV1", ["vp80"] = "VP8",
        ["mp4v"] = "MPEG-4", ["mpg1"] = "MPEG-1", ["mpg2"] = "MPEG-2", ["mp2v"] = "MPEG-2",
        ["vc-1"] = "VC-1", ["wmv3"] = "WMV3", ["wvc1"] = "WMV3", ["theo"] = "Theora",
        ["mjpg"] = "MJPEG", ["dav1"] = "AV1",
        // audio
        ["mp4a"] = "AAC", ["aac"] = "AAC", ["ac-3"] = "AC-3 (Dolby Digital)",
        ["ec-3"] = "E-AC-3 (Dolby Digital Plus / Atmos)", ["eac3"] = "E-AC-3 (Dolby Digital Plus / Atmos)",
        ["mlp "] = "TrueHD (Dolby Atmos)", ["mlpa"] = "TrueHD (Dolby Atmos)", ["trhd"] = "TrueHD (Dolby Atmos)",
        ["dts "] = "DTS", ["dtsc"] = "DTS", ["dtsh"] = "DTS-HD", ["dtsl"] = "DTS-HD MA",
        ["opus"] = "Opus", ["vorb"] = "Vorbis", [".mp3"] = "MP3", ["mp3 "] = "MP3",
        ["flac"] = "FLAC", ["alac"] = "ALAC", ["wmav"] = "WMA", ["wmap"] = "WMA Pro",
        ["pcm "] = "PCM", ["s16l"] = "PCM", ["s24l"] = "PCM", ["f32l"] = "PCM",
        // subtitle
        ["srt "] = "SRT", ["srt"] = "SRT", ["ass "] = "ASS/SSA", ["ssa "] = "ASS/SSA",
        ["subp"] = "VobSub", ["pgs "] = "PGS", ["tx3g"] = "TX3G",
    };

    public static string FourCCToString(uint codec)
    {
        if (codec == 0) return "—";
        var bytes = new[]
        {
            (byte)(codec & 0xFF),
            (byte)((codec >> 8) & 0xFF),
            (byte)((codec >> 16) & 0xFF),
            (byte)((codec >> 24) & 0xFF),
        };

        var printable = true;
        foreach (var b in bytes)
        {
            if (b < 0x20 || b > 0x7E) { printable = false; break; }
        }

        return printable ? Encoding.ASCII.GetString(bytes) : $"0x{codec:X8}";
    }

    public static string FriendlyCodec(uint codec)
    {
        var fourcc = FourCCToString(codec).TrimEnd();
        return Known.TryGetValue(fourcc, out var name) ? name : fourcc;
    }

    public static string Describe(MediaTrack track)
    {
        var codec = FriendlyCodec(track.Codec);
        return track.TrackType switch
        {
            TrackType.Video => DescribeVideo(track, codec),
            TrackType.Audio => DescribeAudio(track, codec),
            TrackType.Text => DescribeSubtitle(track, codec),
            _ => codec,
        };
    }

    private static string DescribeVideo(MediaTrack track, string codec)
    {
        var v = track.Data.Video;
        var parts = new List<string> { codec };
        if (v.Width > 0 && v.Height > 0) parts.Add($"{v.Width}×{v.Height}");
        if (v.FrameRateNum > 0 && v.FrameRateDen > 0)
        {
            var fps = (double)v.FrameRateNum / v.FrameRateDen;
            parts.Add($"{fps:0.###} fps");
        }
        if (track.Bitrate > 0) parts.Add($"{track.Bitrate / 1000.0:0} kb/s");
        if (!string.IsNullOrWhiteSpace(track.Description) && track.Description != codec) parts.Add(track.Description);
        return string.Join(" · ", parts);
    }

    private static string DescribeAudio(MediaTrack track, string codec)
    {
        var a = track.Data.Audio;
        var parts = new List<string> { codec };
        if (a.Channels > 0) parts.Add(ChannelName(a.Channels));
        if (a.Rate > 0) parts.Add($"{a.Rate} Hz");
        if (track.Bitrate > 0) parts.Add($"{track.Bitrate / 1000.0:0} kb/s");
        if (!string.IsNullOrWhiteSpace(track.Language)) parts.Add(track.Language);
        return string.Join(" · ", parts);
    }

    private static string DescribeSubtitle(MediaTrack track, string codec)
    {
        if (!string.IsNullOrWhiteSpace(track.Language)) return $"{codec} · {track.Language}";
        return codec;
    }

    public static string ChannelName(uint channels) => channels switch
    {
        1 => "mono",
        2 => "stereo",
        6 => "5.1",
        8 => "7.1",
        _ => $"{channels} ch",
    };

    public static string OrientationName(VideoOrientation orientation) => orientation switch
    {
        VideoOrientation.TopLeft => "0°",
        VideoOrientation.TopRight => "flipped horizontally",
        VideoOrientation.BottomLeft => "flipped vertically",
        VideoOrientation.BottomRight => "180°",
        VideoOrientation.LeftTop => "transposed",
        VideoOrientation.LeftBottom => "90° CW",
        VideoOrientation.RightTop => "90° CCW",
        VideoOrientation.RightBottom => "anti-transposed",
        _ => "unknown",
    };
}
