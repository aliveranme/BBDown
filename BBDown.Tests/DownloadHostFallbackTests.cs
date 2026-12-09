using System.Net;
using BBDown;
using BBDown.Core;
using BBDown.Core.Entity;
using static BBDown.Core.Entity.Entity;

namespace BBDown.Tests;

/// <summary>
/// HandlePcdn 替换 host 后的回退：替换目标（备用镜像/手动 CDN）拒绝或无法提供某条流时，
/// 下载必须改用替换前的原始地址重试一次，而不是让整页下载失败。生产实测：
/// upos-sz-mirrorcoso1.bilivideo.com 对 2021 年旧稿件与大会员影片整片 404；
/// upos-sz-mirrorhw 302 到 PCDN 主机（媒体客户端不跟随重定向）；页面级重试每轮都
/// 重新替换、永不恢复，最终"共 1 个分P下载失败"。
/// </summary>
[Collection("PathLockCollection")]
public class DownloadHostFallbackTests
{
    private const string OriginalHost = "cn-bj-fx-01-01.bilivideo.com";
    private const string BackupHost = "upos-sz-mirrorcoso1.bilivideo.com";

    private static HttpRequestException NotFound() => Status(HttpStatusCode.NotFound);

    private static HttpRequestException Status(HttpStatusCode status) =>
        new($"Response status code does not indicate success: {(int)status}.", null, status);

    private static bool Fallback(Exception ex, CancellationToken token = default)
        => DownloadPageExecutor.ShouldFallbackToOriginalHost(
            $"https://{OriginalHost}/v.m4s", $"https://{BackupHost}/v.m4s", ex, token);

    // ---------- 回退判定真值矩阵 ----------

    [Fact]
    public void Fallback_NotFound_AndHostWasReplaced()
        => Assert.True(Fallback(NotFound()));

    [Fact]
    public void Fallback_NotFound_ButHostUnchanged()
        => Assert.False(DownloadPageExecutor.ShouldFallbackToOriginalHost(
            $"https://{OriginalHost}/v.m4s", $"https://{OriginalHost}/v.m4s", NotFound()));

    [Fact]
    public void Fallback_NotFound_ButOriginalMissing()
        => Assert.False(DownloadPageExecutor.ShouldFallbackToOriginalHost(
            null, $"https://{BackupHost}/v.m4s", NotFound()));

    /// <summary>
    /// 任意 HTTP 状态都回退：403（签名/鉴权不认替换后的主机）、302（镜像跳 PCDN，媒体
    /// 客户端不跟随）、500/567（镜像故障，下载层自身重试已耗尽）。
    /// </summary>
    [Theory]
    [InlineData(403)]
    [InlineData(302)]
    [InlineData(500)]
    [InlineData(567)]
    public void Fallback_AnyHttpStatus_AndHostWasReplaced(int status)
        => Assert.True(Fallback(Status((HttpStatusCode)status)));

    /// <summary>连接/DNS 失败（无状态码）：镜像下线或不可达，同样回退。</summary>
    [Fact]
    public void Fallback_ConnectionFailure_AndHostWasReplaced()
        => Assert.True(Fallback(new HttpRequestException("connection refused")));

    /// <summary>HttpClient 超时（TaskCanceledException 且用户未取消）：镜像黑洞，回退。</summary>
    [Fact]
    public void Fallback_HttpClientTimeout_AndHostWasReplaced()
        => Assert.True(Fallback(new TaskCanceledException("timeout")));

    /// <summary>用户取消不回退：取消必须原样上抛，不能被"换个地址再试"吞掉。</summary>
    [Fact]
    public void Fallback_UserCancelled_NoFallback()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.False(Fallback(new TaskCanceledException("cancelled"), cts.Token));
        Assert.False(Fallback(NotFound(), cts.Token));
    }

    /// <summary>本地 IO 失败（磁盘满等）不回退：换地址也无济于事。</summary>
    [Fact]
    public void Fallback_NonHttpException_NoFallback()
        => Assert.False(Fallback(new IOException("disk")));

    // ---------- 页面下载编排接线 ----------

    /// <summary>
    /// 视频/音频均被替换且替换目标 404：各自回退到原始地址并成功，下载顺序为
    /// [视频@替换, 视频@原始, 音频@替换, 音频@原始]，页面结果为成功。
    /// </summary>
    [Fact]
    public async Task ReplacedHost404_FallsBackToOriginal_PerTrack_AndSucceeds()
    {
        var (executor, context, urls) = BuildPage(url =>
            url.Contains(BackupHost, StringComparison.Ordinal) ? NotFound() : null);

        var result = await executor.DownloadDashPageAsync(context, 0, 0);

        Assert.True(result);
        Assert.Equal(new[]
        {
            $"https://{BackupHost}/v.m4s",
            $"https://{OriginalHost}/v.m4s",
            $"https://{BackupHost}/a.m4s",
            $"https://{OriginalHost}/a.m4s",
        }, urls);
    }

    /// <summary>
    /// 替换目标与原地址都 404：回退只发生一次，第二次失败按原路径向上传播
    ///（页面级重试接手），不再有第三次尝试、后续轨道也不开始。
    /// </summary>
    [Fact]
    public async Task ReplacedHost404_OriginalAlso404_PropagatesAfterSingleFallback()
    {
        var (executor, context, urls) = BuildPage(_ => NotFound());

        await Assert.ThrowsAsync<HttpRequestException>(() => executor.DownloadDashPageAsync(context, 0, 0));

        Assert.Equal(new[]
        {
            $"https://{BackupHost}/v.m4s",
            $"https://{OriginalHost}/v.m4s",
        }, urls);
    }

    /// <summary>未开启替换（地址未变）时 404 不得触发回退：行为与旧版一致，只尝试一次。</summary>
    [Fact]
    public async Task UnreplacedHost404_NoFallback()
    {
        var (executor, context, urls) = BuildPage(_ => NotFound(), forceReplace: false);

        await Assert.ThrowsAsync<HttpRequestException>(() => executor.DownloadDashPageAsync(context, 0, 0));

        Assert.Equal(new[] { $"https://{OriginalHost}/v.m4s" }, urls);
    }

    /// <summary>
    /// 替换目标 403（实测 BV1R5411A7ff：镜像拒绝、原地址可下）：同样按轨回退原地址并成功。
    /// </summary>
    [Fact]
    public async Task ReplacedHost403_FallsBackToOriginal_PerTrack_AndSucceeds()
    {
        var (executor, context, urls) = BuildPage(url =>
            url.Contains(BackupHost, StringComparison.Ordinal) ? Status(HttpStatusCode.Forbidden) : null);

        var result = await executor.DownloadDashPageAsync(context, 0, 0);

        Assert.True(result);
        Assert.Equal(new[]
        {
            $"https://{BackupHost}/v.m4s",
            $"https://{OriginalHost}/v.m4s",
            $"https://{BackupHost}/a.m4s",
            $"https://{OriginalHost}/a.m4s",
        }, urls);
    }

    [Fact]
    public async Task ReplacedHostRange403_AfterSuccessfulProbe_FallsBackWithMultiThread()
    {
        const int size = 256 * 1024;
        using var mirror = new DownloadSizeProbeTests.RangeProbeServer(
            size, headLength: size, failureStatus: HttpStatusCode.Forbidden);
        using var origin = new DownloadSizeProbeTests.RangeProbeServer(size);
        var dir = DownloadSizeProbeTests.NewTempDir();
        var target = Path.Combine(dir, "video.mp4");
        var original = Config.Current;
        try
        {
            Config.Apply(original with { MaxRetryCount = 1, RetryDelayMs = 0, ThreadSegmentSizeMb = 1 });
            var (executor, context, urls) = BuildPage((url, token) =>
                BBDownDownloadUtil.MultiThreadDownloadAndMergeAsync(
                    new Uri(url).Host == BackupHost ? mirror.Url : origin.Url,
                    target, new BBDownDownloadUtil.DownloadConfig { MultiThread = true }, token));
            context.ParsedResult.AudioTracks.Clear();

            Assert.True(await executor.DownloadDashPageAsync(context, 0, 0));
            Assert.Equal(new[] { $"https://{BackupHost}/v.m4s", $"https://{OriginalHost}/v.m4s" }, urls);
            Assert.Equal(new[] { "HEAD", $"GET bytes=0-{size - 1}" }, mirror.Requests);
            Assert.Equal(origin.PayloadHash, TestHash.ComputeSha256Hex(await File.ReadAllBytesAsync(target)));
        }
        finally
        {
            Config.Apply(original);
            Directory.Delete(dir, true);
        }
    }

    /// <summary>替换后遇到本地 IO 失败：不回退（换地址无济于事），只尝试一次并上抛。</summary>
    [Fact]
    public async Task ReplacedHostLocalIoFailure_NoFallback()
    {
        var (executor, context, urls) = BuildPage(_ => new IOException("disk full"));

        await Assert.ThrowsAsync<IOException>(() => executor.DownloadDashPageAsync(context, 0, 0));

        Assert.Equal(new[] { $"https://{BackupHost}/v.m4s" }, urls);
    }

    [Fact]
    public async Task RemappedMainAudioDoesNotChangeTheDubbingAudioOrdinal()
    {
        var (executor, context, urls) = BuildPage(_ => null, forceReplace: false);
        context.ParsedResult.AudioTracks.Add(Track("selected-audio"));
        context.ParsedResult.BackgroundAudioTracks = [Track("selected-background"), Track("other-background")];
        context.ParsedResult.RoleAudioList =
        [
            new AudioMaterialInfo
            {
                title = "角色",
                personName = "",
                path = "voice.m4a",
                audio = [Track("selected-voice"), Track("other-voice")]
            }
        ];

        var result = await executor.DownloadDashPageAsync(context, 0, audioIndex: 1, dubbingAudioIndex: 0);

        Assert.True(result);
        Assert.Equal(new[] { "v", "selected-audio", "selected-background", "selected-voice" }
            .Select(name => $"https://{OriginalHost}/{name}.m4s"), urls);

        static Audio Track(string id) => new()
        {
            id = id,
            dfn = id,
            codecs = "M4A",
            bandwidth = 100,
            dur = 10,
            baseUrl = $"https://{OriginalHost}/{id}.m4s"
        };
    }

    private static (DownloadPageExecutor Executor, PageExecutionContext Context, List<string> Urls) BuildPage(
        Func<string, Exception?> failFor,
        bool forceReplace = true)
        => BuildPage((url, _) =>
        {
            var ex = failFor(url);
            return ex is null ? Task.CompletedTask : Task.FromException(ex);
        }, forceReplace);

    /// <summary>构造最小的 DASH 分P下载环境：单条视频轨 + 单条音频轨，SkipMux 使流程止于下载。</summary>
    private static (DownloadPageExecutor Executor, PageExecutionContext Context, List<string> Urls) BuildPage(
        Func<string, CancellationToken, Task> downloadTrack,
        bool forceReplace = true)
    {
        var video = new Video { id = "v", dfn = "1080P", baseUrl = $"https://{OriginalHost}/v.m4s", codecs = "HEVC" };
        var audio = new Audio
        {
            id = "a",
            dfn = "M4A",
            baseUrl = $"https://{OriginalHost}/a.m4s",
            codecs = "M4A",
            bandwidth = 100,
            dur = 10,
        };
        var parsed = new ParsedResult();
        parsed.VideoTracks.Add(video);
        parsed.AudioTracks.Add(audio);

        var options = new MyOption { SkipMux = true, ForceReplaceHost = forceReplace };
        var urls = new List<string>();

        var services = new DownloadPageExecutionServices
        {
            BackupHost = BackupHost,
            FormatSavePath = (_, _, _, _, _, _, _, _) => "out.mp4",
            DownloadDanmakuAsync = (_, _, _, _, _, _, _) => Task.FromResult<bool?>(null),
            DownloadCoverOnlyAsync = (_, _, _, _, _, _) => Task.FromResult(false),
            TrySkipExistingOutput = (_, _, _, _, _, _) => false,
            PrintSelectedTrackInfo = (_, _, _) => { },
            // 与生产同构：UposHost 非空即替换 host；回退所需的原地址由执行器在替换前自行捕获
            HandlePcdn = (opts, v, a) =>
            {
                if (opts.UposHost == "") return;
                if (v is not null) v.baseUrl = SwapHost(v.baseUrl, opts.UposHost);
                if (a is not null) a.baseUrl = SwapHost(a.baseUrl, opts.UposHost);
            },
            DownloadTrackAsync = (url, _, _, token) =>
            {
                urls.Add(url);
                return downloadTrack(url, token);
            },
            DecryptDrmAsync = (_, _, _, _, _) => Task.CompletedTask,
        };

        var page = new Page { index = 1, aid = "1", cid = "2", epid = "", title = "t", dur = 10, res = "1080P", pubTime = 0 };
        var context = new PageExecutionContext
        {
            Page = page,
            Options = options,
            VideoInfo = new VInfo { Title = "t", Desc = "", Pic = "", PubTime = 0, PagesInfo = [page] },
            SelectedPagesInfo = [page],
            ParsedResult = parsed,
            Description = "",
            Title = "t",
            Pic = "",
            CoverPath = "cover.jpg",
            Lang = "",
            SubtitleInfo = [],
            AudioMaterial = [],
            DownloadConfig = new BBDownDownloadUtil.DownloadConfig(),
            Finalizer = new DownloadFinalizer((_, _, _) => Task.FromResult(0), p => p, _ => { }),
            DownloadDanmaku = false,
            DownloadDanmakuFormats = [],
            SavePathFormat = "out.mp4",
            PagesCount = 1,
            ApiType = "app",
            PubTime = 0,
            RelatedTask = null,
            CancellationToken = CancellationToken.None,
        };

        return (new DownloadPageExecutor(services), context, urls);
    }

    private static string SwapHost(string url, string host)
    {
        var uri = new Uri(url);
        return $"https://{host}{uri.AbsolutePath}";
    }
}
