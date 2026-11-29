using System;
using System.Collections.Generic;
using System.Linq;
using BBDown.Core.Entity;
using static BBDown.Core.Entity.Entity;

namespace BBDown;

internal sealed class DashTrackSelection
{
    private readonly record struct VideoIdentity(string Id, string Codecs, string? Resolution, string? FrameRate);
    private readonly record struct AudioIdentity(string Id, string Codecs);
    private readonly record struct TrackChoice<T>(
        T Identity, long Bandwidth, string? MediaIdentity, bool HasAlternatives, bool HasSameBitrateAlternatives);

    private readonly TrackChoice<VideoIdentity>? _video;
    private readonly TrackChoice<AudioIdentity>? _audio;

    internal int DubbingAudioIndex { get; }

    internal DashTrackSelection(ParsedResult tracks, int videoIndex, int audioIndex)
    {
        _video = Capture(tracks.VideoTracks, videoIndex, GetVideoIdentity, item => item.bandwidth, item => item.baseUrl);
        _audio = Capture(tracks.AudioTracks, audioIndex, GetAudioIdentity, item => item.bandwidth, item => item.baseUrl);

        // 背景音和角色配音沿用菜单选定的音频序号。
        DubbingAudioIndex = audioIndex;
    }

    internal (int VideoIndex, int AudioIndex) Resolve(ParsedResult tracks)
    {
        int videoIndex = _video is { } video
            ? FindIndex(tracks.VideoTracks, video, GetVideoIdentity, item => item.bandwidth, item => item.baseUrl)
            : 0;
        if (videoIndex < 0)
            throw new InvalidOperationException("重试时未找到之前选择的视频流");

        int audioIndex = _audio is { } audio
            ? FindIndex(tracks.AudioTracks, audio, GetAudioIdentity, item => item.bandwidth, item => item.baseUrl)
            : 0;
        if (audioIndex < 0)
            throw new InvalidOperationException("重试时未找到之前选择的音频流");

        return (videoIndex, audioIndex);
    }

    private static TrackChoice<TIdentity>? Capture<TTrack, TIdentity>(List<TTrack> tracks, int selectedIndex,
        Func<TTrack, TIdentity> getIdentity, Func<TTrack, long> getBandwidth, Func<TTrack, string> getUrl)
        where TTrack : class
        where TIdentity : struct, IEquatable<TIdentity>
    {
        var selected = tracks.ElementAtOrDefault(selectedIndex);
        if (selected is null) return null;

        var identity = getIdentity(selected);
        var bandwidth = getBandwidth(selected);
        var mediaIdentity = GetMediaIdentity(getUrl(selected));
        bool hasAlternatives = false;
        bool hasSameBitrateAlternatives = false;
        for (int index = 0; index < tracks.Count; index++)
        {
            var track = tracks[index];
            if (index == selectedIndex || !getIdentity(track).Equals(identity)) continue;
            bool sameBitrate = getBandwidth(track) == bandwidth;
            if (sameBitrate && mediaIdentity is not null && GetMediaIdentity(getUrl(track)) == mediaIdentity) continue;
            hasAlternatives = true;
            hasSameBitrateAlternatives |= sameBitrate;
        }

        return new(identity, bandwidth, mediaIdentity, hasAlternatives, hasSameBitrateAlternatives);
    }

    // CDN、签名和码率可能刷新。媒体标识一致时优先保留原轨道，再使用码率判别。
    private static int FindIndex<TTrack, TIdentity>(List<TTrack> tracks, TrackChoice<TIdentity> selected,
        Func<TTrack, TIdentity> getIdentity, Func<TTrack, long> getBandwidth, Func<TTrack, string> getUrl)
        where TIdentity : struct, IEquatable<TIdentity>
    {
        int matchingIndex = -1;
        int bitrateIndex = -1;
        int mediaIndex = -1;
        long matchingBandwidth = 0;
        string? matchingMedia = null;
        string? bitrateMedia = null;
        bool hasAlternatives = selected.HasAlternatives;
        bool needsMediaIdentity = selected.HasSameBitrateAlternatives;
        for (int index = 0; index < tracks.Count; index++)
        {
            var track = tracks[index];
            if (!getIdentity(track).Equals(selected.Identity)) continue;

            var bandwidth = getBandwidth(track);
            var mediaIdentity = GetMediaIdentity(getUrl(track));
            if (mediaIdentity is not null && mediaIdentity == selected.MediaIdentity)
            {
                if (bandwidth == selected.Bandwidth) return index;
                if (mediaIndex < 0) mediaIndex = index;
            }

            if (matchingIndex < 0)
            {
                matchingIndex = index;
                matchingBandwidth = bandwidth;
                matchingMedia = mediaIdentity;
            }
            else if (bandwidth != matchingBandwidth || mediaIdentity is null || mediaIdentity != matchingMedia)
            {
                hasAlternatives = true;
            }

            if (bandwidth != selected.Bandwidth) continue;
            if (bitrateIndex < 0)
            {
                bitrateIndex = index;
                bitrateMedia = mediaIdentity;
            }
            else if (mediaIdentity is null || mediaIdentity != bitrateMedia)
            {
                needsMediaIdentity = true;
            }
        }

        if (mediaIndex >= 0) return mediaIndex;
        if (bitrateIndex >= 0) return needsMediaIdentity ? -1 : bitrateIndex;
        return hasAlternatives ? -1 : matchingIndex;
    }

    private static string? GetMediaIdentity(string url)
    {
        if (url.StartsWith("//", StringComparison.Ordinal)) url = "https:" + url;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            return null;

        var identity = BBDownDownloadUtil.StableResourceIdentity(uri.PathAndQuery);
        return identity.Length > 1 ? identity : null;
    }

    private static VideoIdentity GetVideoIdentity(Video track)
        => new(track.id, track.codecs, track.res, track.fps);

    private static AudioIdentity GetAudioIdentity(Audio track)
        => new(track.id, track.codecs);
}
