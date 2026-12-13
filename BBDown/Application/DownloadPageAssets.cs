using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using static BBDown.Core.Entity.Entity;

using BBDown.Core;
using BBDown.Core.Util;

namespace BBDown;

internal partial class Program
{
    private static async Task<(List<Subtitle> SubtitleInfo, bool? EarlyResult)> PreparePageAssetsAsync(
        Page page,
        MyOption options,
        string title,
        string pic,
        string savePathFormat,
        int pagesCount,
        long pubTime,
        string apiType,
        DownloadTask? relatedTask,
        CancellationToken cancellationToken)
    {
        if (options.OnlyShowInfo) return ([], null);

        // 两种"仅弹幕"模式都跳过封面/章节/字幕这些装饰性资源。
        bool danmakuOnlyMode = options.IsDanmakuOnly;

        var workAidDir = PathUtil.ResolveWorkPath(page.aid);
        if (!Directory.Exists(workAidDir)) Directory.CreateDirectory(workAidDir);

        var coverPath = PathUtil.ResolveWorkPath($"{page.aid}/{page.aid}.jpg");
        if (!options.SkipCover && !options.SubOnly && !File.Exists(coverPath) && !danmakuOnlyMode && !options.CoverOnly)
        {
            // 封面是装饰性资源：下载失败只降级为警告，不应进入页面重试循环。
            try
            {
                await BBDownDownloadUtil.DownloadFileAsync(pic == "" ? page.cover! : pic, coverPath, new BBDownDownloadUtil.DownloadConfig(), cancellationToken);
            }
            catch (Exception ex) when (ExceptionPolicies.IsTransportFailure(ex))
            {
                if (cancellationToken.IsCancellationRequested) throw;
                Logger.LogWarn($"封面下载失败（已跳过）: {ex.Message}");
            }
        }

        bool includeChapters = !options.SkipMux && !options.SubOnly && !danmakuOnlyMode && !options.CoverOnly;
        bool includeSubtitles = !options.SkipSubtitle && !danmakuOnlyMode && !options.CoverOnly;
        if (includeChapters) Logger.LogDebug("尝试获取章节信息...");
        if (includeSubtitles) Logger.LogDebug("获取字幕...");
        var (points, subtitleInfo) = await SubUtil.GetPlayerMetadataAsync(
            page.aid, page.cid, page.epid, page.index, options.UseIntlApi, includeChapters, includeSubtitles, cancellationToken);
        page.points = points;

        bool anyProductProduced = false;
        if (includeSubtitles)
        {
            if (options.SkipAi && subtitleInfo.Any())
            {
                Logger.Log("跳过下载AI字幕");
                subtitleInfo = subtitleInfo.Where(s => !s.lan.StartsWith("ai-")).ToList();
            }

            var downloadedSubtitles = new List<Subtitle>();
            foreach (Subtitle subtitle in subtitleInfo)
            {
                Logger.Log($"下载字幕 {subtitle.lan} => {SubUtil.GetSubtitleCode(subtitle.lan).Item2}...");
                Logger.LogDebug("下载：{0}", subtitle.url);
                if (!await TryDownloadSubtitleAsync(subtitle, cancellationToken, degradeOnFailure: !options.SubOnly))
                    continue;

                downloadedSubtitles.Add(subtitle);
                if (options.SubOnly && File.Exists(subtitle.path) && await BBDownUtil.HasTextContentAsync(subtitle.path!, cancellationToken))
                {
                    var outputSubtitlePath = PathUtil.ResolveWorkPath(
                        FormatSavePath(savePathFormat, title, null, null, page, pagesCount, apiType, pubTime));
                    var directory = Path.GetDirectoryName(outputSubtitlePath);
                    if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                        Directory.CreateDirectory(directory);

                    // ASS 保留 .ass 扩展名，JSON 字幕转成 SRT；语言标签来自服务器，需净化文件名。
                    var subtitleExtension = Path.GetExtension(subtitle.path)
                        .Equals(".ass", StringComparison.OrdinalIgnoreCase) ? "ass" : "srt";
                    outputSubtitlePath = Path.ChangeExtension(
                        outputSubtitlePath,
                        $".{PathUtil.GetValidFileName(subtitle.lan)}.{subtitleExtension}");
                    File.Move(subtitle.path, outputSubtitlePath, true);
                    relatedTask?.AddSavePath(outputSubtitlePath);
                    anyProductProduced = true;
                }
            }

            // 混流只接收成功落盘的字幕，避免嵌入或清理不存在的文件。
            subtitleInfo = downloadedSubtitles;
        }

        if (!options.SubOnly) return (subtitleInfo, null);

        var aidDirectory = PathUtil.ResolveWorkPath(page.aid);
        if (Directory.Exists(aidDirectory) && Directory.GetFiles(aidDirectory).Length == 0)
        {
            try { Directory.Delete(aidDirectory, true); } catch (Exception ex) when (ExceptionPolicies.IsBestEffortFailure(ex)) { }
        }

        if (!anyProductProduced)
        {
            Logger.LogWarn("SubOnly 模式未生成任何字幕文件");
            return (subtitleInfo, false);
        }

        return (subtitleInfo, true);
    }

    /// <summary>
    /// 下载并处理弹幕。返回 null 表示继续常规视频下载；DanmakuOnly/DanmakuOnlyFull 模式返回产物是否成功。
    /// DASH 与 FLV 共用此路径，避免两处弹幕清理与产物登记逻辑发生漂移。
    /// </summary>
    private static async Task<bool?> DownloadDanmakuAsync(
        string savePath,
        Page page,
        MyOption options,
        BBDownDownloadUtil.DownloadConfig downloadConfig,
        BBDownDanmakuFormat[] downloadDanmakuFormats,
        DownloadTask? relatedTask,
        CancellationToken cancellationToken)
    {
        var danmakuXmlPath = Path.ChangeExtension(savePath, ".xml");
        DanmakuUtil.DanmakuItem[]? danmakus;
        if (options.DanmakuOnlyFull)
        {
            Logger.Log("正在下载完整弹幕(分段接口)...");
            danmakus = await DanmakuFetcher.FetchFullAsync(page.aid, page.cid, page.dur, cancellationToken);
            Logger.Log($"分段接口返回 {danmakus.Length} 条弹幕");
        }
        else
        {
            Logger.Log("正在下载弹幕Xml文件");
            var danmakuUrl = $"https://comment.bilibili.com/{page.cid}.xml";
            await BBDownDownloadUtil.DownloadFileAsync(danmakuUrl, danmakuXmlPath, downloadConfig, cancellationToken);
            danmakus = DanmakuUtil.ParseXml(danmakuXmlPath);
        }

        var danmakuProduced = await SaveDanmakuOutputsAsync(
            savePath, danmakus, options, downloadDanmakuFormats, relatedTask, cancellationToken);
        if (!options.IsDanmakuOnly) return null;

        // aid 目录按稿件共享，仅清理空目录，保留中断的可续传分片和并发任务产物。
        var aidDir = PathUtil.ResolveWorkPath(page.aid);
        try { Directory.Delete(aidDir); } catch (Exception ex) when (ExceptionPolicies.IsBestEffortFailure(ex)) { }

        if (!danmakuProduced)
        {
            Logger.LogWarn("DanmakuOnly 模式未生成任何弹幕文件");
            return false;
        }

        return true;
    }

    internal static async Task<bool> SaveDanmakuOutputsAsync(
        string savePath, DanmakuUtil.DanmakuItem[]? items, MyOption options,
        BBDownDanmakuFormat[] formats, DownloadTask? relatedTask, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var xmlPath = Path.ChangeExtension(savePath, ".xml");
        bool keepXml = formats.Contains(BBDownDanmakuFormat.Xml);
        // 只有采样模式下载了原始 XML。分段模式不能清理其他任务或上次运行留下的 XML。
        if (!options.DanmakuOnlyFull && (!keepXml || items is not { Length: > 0 }))
        {
            try { File.Delete(xmlPath); } catch (Exception ex) when (ExceptionPolicies.IsBestEffortFailure(ex)) { }
        }
        if (items is not { Length: > 0 })
        {
            Logger.Log(items is null ? "弹幕 XML 解析失败" : "当前视频没有弹幕");
            return false;
        }

        bool produced = false;
        if (keepXml)
        {
            if (options.DanmakuOnlyFull)
                await WriteDanmakuFileAsync(xmlPath, path => DanmakuUtil.SaveAsXmlAsync(items, path, token), token);
            if (File.Exists(xmlPath))
            {
                if (options.IsDanmakuOnly) relatedTask?.AddSavePath(xmlPath);
                produced = true;
            }
        }

        if (formats.Contains(BBDownDanmakuFormat.Ass))
        {
            var filtered = DanmakuUtil.Filter(items, options.DanmakuFilter, options.DanmakuFilterUser);
            if (filtered.Length == 0)
            {
                Logger.Log("过滤后没有剩余弹幕, 跳过Ass保存");
                return produced;
            }
            var assPath = Path.ChangeExtension(savePath, ".ass");
            Logger.Log($"正在保存弹幕Ass文件{(filtered.Length < items.Length ? $"(过滤掉 {items.Length - filtered.Length} 条)" : "")}...");
            await WriteDanmakuFileAsync(assPath, path => DanmakuUtil.SaveAsAssAsync(filtered, path, token), token);
            if (options.IsDanmakuOnly) relatedTask?.AddSavePath(assPath);
            produced = true;
        }
        return produced;
    }

    // 同目录临时文件写完再替换，避免取消或转换失败时截断已有文件。
    private static Task WriteDanmakuFileAsync(string path, Func<string, Task> write, CancellationToken token)
        => BBDownDownloadUtil.RunWithPathLockAsync(path, async () =>
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            var temp = Path.Combine(directory ?? "", $".{Guid.NewGuid():N}.tmp");
            try
            {
                await write(temp);
                token.ThrowIfCancellationRequested();
                File.Move(temp, path, overwrite: true);
            }
            finally
            {
                try { File.Delete(temp); } catch (Exception ex) when (ExceptionPolicies.IsBestEffortFailure(ex)) { }
            }
        }, token);

    /// <summary>执行仅下载封面的早退路径，并记录实际产物。</summary>
    private static async Task<bool> DownloadCoverOnlyAsync(
        string savePath,
        string pic,
        Page page,
        BBDownDownloadUtil.DownloadConfig downloadConfig,
        DownloadTask? relatedTask,
        CancellationToken cancellationToken)
    {
        var coverUrl = pic == "" ? page.cover! : pic;
        if (string.IsNullOrEmpty(coverUrl))
        {
            Logger.LogWarn("CoverOnly 模式无封面资源可下载");
            return false;
        }

        var coverPath = Path.ChangeExtension(savePath, Path.GetExtension(coverUrl));
        await BBDownDownloadUtil.DownloadFileAsync(coverUrl, coverPath, downloadConfig, cancellationToken);
        var aidDir = PathUtil.ResolveWorkPath(page.aid);
        if (Directory.Exists(aidDir) && Directory.GetFiles(aidDir).Length == 0)
        {
            try { Directory.Delete(aidDir, true); } catch (Exception ex) when (ExceptionPolicies.IsBestEffortFailure(ex)) { }
        }
        relatedTask?.AddSavePath(coverPath);
        return true;
    }

    /// <summary>
    /// 若最终文件已存在，记录跳过结果并清理本次获取的装饰性文件。
    /// DASH 与 FLV 保留各自原有的空 aid 目录清理条件。
    /// </summary>
    private static bool TrySkipExistingOutput(
        string savePath,
        string aid,
        string coverPath,
        List<Subtitle> subtitleInfo,
        DownloadTask? relatedTask,
        bool cleanupEmptyAidDir)
    {
        if (!File.Exists(savePath) || new FileInfo(savePath).Length == 0) return false;

        Logger.Log($"{savePath}已存在, 跳过下载...");
        relatedTask?.AddSavePath(savePath);
        // 封面可能刚下载完成，短暂文件占用不应把成功跳过翻成页面重试。
        try { if (File.Exists(coverPath)) File.Delete(coverPath); }
        catch (Exception ex) when (ExceptionPolicies.IsBestEffortFailure(ex)) { }
        foreach (var subtitle in subtitleInfo)
        {
            try { if (File.Exists(subtitle.path)) File.Delete(subtitle.path); }
            catch (Exception ex) when (ExceptionPolicies.IsBestEffortFailure(ex)) { }
        }
        var aidDir = PathUtil.ResolveWorkPath(aid);
        DownloadFileCleanup.DeleteResidualChapterFiles(aidDir);
        if (cleanupEmptyAidDir && Directory.Exists(aidDir) && Directory.GetFiles(aidDir).Length == 0)
        {
            try { Directory.Delete(aidDir, true); } catch (Exception ex) when (ExceptionPolicies.IsBestEffortFailure(ex)) { }
        }

        return true;
    }
}
