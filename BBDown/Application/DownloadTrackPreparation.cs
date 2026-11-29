using System.Collections.Generic;
using System.Linq;

using static BBDown.Core.Entity.Entity;

using BBDown.Core;
using BBDown.Core.Entity;

namespace BBDown;

internal partial class Program
{
    private static (bool IsDash, bool? EarlyResult) PrepareDashTracks(
        ParsedResult parsedResult,
        MyOption options,
        Page page,
        Dictionary<string, byte> encodingPriority,
        Dictionary<string, int> dfnPriority)
    {
        bool isDash = (parsedResult.VideoTracks.Any() || parsedResult.AudioTracks.Any()) && !parsedResult.Clips.Any();
        if (!isDash) return (false, null);

        if (parsedResult.VideoTracks.Count == 0)
        {
            Logger.LogWarn("没有找到符合要求的视频流");
            if (options.VideoOnly) return (true, false);
        }
        if (parsedResult.AudioTracks.Count == 0)
        {
            Logger.LogWarn("没有找到符合要求的音频流");
            if (options.AudioOnly) return (true, false);
        }

        if (options.AudioOnly)
            parsedResult.VideoTracks.Clear();
        if (options.VideoOnly)
        {
            parsedResult.AudioTracks.Clear();
            parsedResult.BackgroundAudioTracks.Clear();
            parsedResult.RoleAudioList.Clear();
        }

        parsedResult.VideoTracks = SortTracks(
            parsedResult.VideoTracks, dfnPriority, encodingPriority, options.VideoAscending);
        parsedResult.AudioTracks = SortTracks(
            parsedResult.AudioTracks, encodingPriority, options.AudioAscending);
        parsedResult.BackgroundAudioTracks = SortTracks(
            parsedResult.BackgroundAudioTracks, encodingPriority, options.AudioAscending);
        foreach (var role in parsedResult.RoleAudioList)
            role.audio = SortTracks(role.audio, encodingPriority, options.AudioAscending);

        if (!options.HideStreams)
            PrintAllTracksInfo(parsedResult, page.dur, options.OnlyShowInfo);

        return (true, options.OnlyShowInfo ? true : null);
    }

    private static string SelectFlvQuality(List<string> dfns)
    {
        int index = 0;
        dfns.ForEach(key => Logger.LogColor($"{index++}.{AppSettings.QualityMap.GetValueOrDefault(key, $"未知({key})")}"));
        Logger.Log("请选择最想要的清晰度(输入序号): ", false);
        Console.ForegroundColor = ConsoleColor.Cyan;
        int videoIndex = ReadIntSafe();
        // 索引等于 count 也越界；非法输入回退到首档。
        if (videoIndex >= dfns.Count || videoIndex < 0) videoIndex = 0;
        Console.ResetColor();
        return dfns[videoIndex];
    }

    private static bool? PrepareFlvTracks(
        ParsedResult parsedResult,
        MyOption options,
        Dictionary<string, byte> encodingPriority,
        Dictionary<string, int> dfnPriority)
    {
        // DRM 内容没有可用的 FLV 流：给出账号侧的可操作提示（仅当解析结果确实标记为 DRM，
        // 避免把普通的"无 FLV 流"误导成"需要大会员"）
        if (parsedResult.IsDrm && options.AutoDecryptDrm)
        {
            Logger.LogError("此视频需要大会员登录才能获取完整DRM内容。");
            Logger.LogError("请先运行: BBDown login  或使用 --cookie 参数");
            return false;
        }

        var clips = parsedResult.Clips;
        parsedResult.VideoTracks = SortTracks(
            parsedResult.VideoTracks, dfnPriority, encodingPriority, options.VideoAscending);
        Logger.Log($"共计{parsedResult.VideoTracks.Count}条流(共有{clips.Count}个分段).");
        int displayIndex = 0;
        foreach (var video in parsedResult.VideoTracks)
        {
            var kbps = video.dur > 0 ? video.size / 1024 / video.dur * 8 : 0;
            Logger.LogColor(BuildTrackLine($"{displayIndex++}. ", video.dfn, video.res, video.codecs, video.fps,
                $"~{kbps:00} kbps", BBDownUtil.FormatFileSize(video.size)), false);
            if (options.OnlyShowInfo) clips.ForEach(Console.WriteLine);
        }

        return options.OnlyShowInfo ? true : null;
    }
}
