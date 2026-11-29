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
    private readonly record struct TrackChoice<T>(T Identity, long Bandwidth, bool HasAlternatives);

    private readonly TrackChoice<VideoIdentity>? _video;
    private readonly TrackChoice<AudioIdentity>? _audio;

    internal int DubbingAudioIndex { get; }

    internal DashTrackSelection(ParsedResult tracks, int videoIndex, int audioIndex)
    {
        var video = tracks.VideoTracks.ElementAtOrDefault(videoIndex);
        if (video is not null)
        {
            var identity = GetVideoIdentity(video);
            _video = new(identity, video.bandwidth, tracks.VideoTracks.Count(item => GetVideoIdentity(item) == identity) > 1);
        }

        var audio = tracks.AudioTracks.ElementAtOrDefault(audioIndex);
        if (audio is not null)
        {
            var identity = GetAudioIdentity(audio);
            _audio = new(identity, audio.bandwidth, tracks.AudioTracks.Count(item => GetAudioIdentity(item) == identity) > 1);
        }

        // 背景音和角色配音沿用菜单选定的音频序号。
        DubbingAudioIndex = audioIndex;
    }

    internal (int VideoIndex, int AudioIndex) Resolve(ParsedResult tracks)
    {
        int videoIndex = _video is { } video
            ? FindIndex(tracks.VideoTracks, item => GetVideoIdentity(item) == video.Identity, item => item.bandwidth,
                video.Bandwidth, video.HasAlternatives)
            : 0;
        if (videoIndex < 0)
            throw new InvalidOperationException("重试时未找到之前选择的视频流");

        int audioIndex = _audio is { } audio
            ? FindIndex(tracks.AudioTracks, item => GetAudioIdentity(item) == audio.Identity, item => item.bandwidth,
                audio.Bandwidth, audio.HasAlternatives)
            : 0;
        if (audioIndex < 0)
            throw new InvalidOperationException("重试时未找到之前选择的音频流");

        return (videoIndex, audioIndex);
    }

    // 重新解析可能刷新媒体地址、时长或码率。码率仅用于区分同清晰度、同编码参数的多个轨道。
    private static int FindIndex<T>(List<T> tracks, Func<T, bool> matchesIdentity, Func<T, long> getBandwidth,
        long selectedBandwidth, bool hadAlternatives)
    {
        int matchingIndex = -1;
        int exactIndex = -1;
        bool hasAlternatives = hadAlternatives;
        for (int index = 0; index < tracks.Count; index++)
        {
            var track = tracks[index];
            if (!matchesIdentity(track)) continue;
            hasAlternatives |= matchingIndex >= 0;
            matchingIndex = index;
            if (getBandwidth(track) != selectedBandwidth) continue;
            if (exactIndex >= 0) return -1;
            exactIndex = index;
        }

        if (exactIndex >= 0) return exactIndex;
        return hasAlternatives ? -1 : matchingIndex;
    }

    private static VideoIdentity GetVideoIdentity(Video track)
        => new(track.id, track.codecs, track.res, track.fps);

    private static AudioIdentity GetAudioIdentity(Audio track)
        => new(track.id, track.codecs);
}
