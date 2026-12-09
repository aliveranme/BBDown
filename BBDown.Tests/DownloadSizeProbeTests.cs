using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using BBDown;
using BBDown.Core;

namespace BBDown.Tests;

/// <summary>
/// 媒体大小探测与 Range 形态：海外源 upos-hz-mirrorakam.akamaized.net 实测只接受闭区间
/// Range（bytes=a-b），HEAD、无 Range 的 GET、开放区间 bytes=N- 一律 403。此前探测只有
/// HEAD → 无 Range GET 两步、单线程下载发 bytes=0-，在该源上整轨失败；替换 host 后回退
/// 原地址的路径也因此永远走不通（"替换后的服务器返回404，改用原始地址……403 Forbidden"）。
/// </summary>
[Collection("PathLockCollection")]
public class DownloadSizeProbeTests
{
    private const int PayloadSize = 256 * 1024;

    [Fact]
    public async Task MultiThread_ClosedRangeOnlyOrigin_ProbesViaRangedGet_AndSucceeds()
    {
        using var server = new RangeProbeServer(PayloadSize);
        var dir = NewTempDir();
        var target = Path.Combine(dir, "video.mp4");
        var original = Config.Current.ThreadSegmentSizeMb;
        try
        {
            Config.Apply(Config.Current with { ThreadSegmentSizeMb = 1 });
            await BBDownDownloadUtil.MultiThreadDownloadAndMergeAsync(
                server.Url, target, new BBDownDownloadUtil.DownloadConfig { MultiThread = true }, CancellationToken.None);

            Assert.Equal(server.PayloadHash, TestHash.ComputeSha256Hex(await File.ReadAllBytesAsync(target)));
            // HEAD 被拒后由 bytes=0-0 拿到总长，随后按闭区间分片下载
            Assert.Equal(new[] { "HEAD", "GET bytes=0-0", $"GET bytes=0-{PayloadSize - 1}" }, server.Requests);
            Assert.Equal(0, server.RejectedGets);
            Assert.Equal(0, BBDownDownloadUtil.ActivePathLockCount);
        }
        finally
        {
            Config.Apply(Config.Current with { ThreadSegmentSizeMb = original });
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task SingleThread_ClosedRangeOnlyOrigin_SendsClosedRange_AndSucceeds()
    {
        using var server = new RangeProbeServer(PayloadSize);
        var dir = NewTempDir();
        var target = Path.Combine(dir, "video.mp4");
        try
        {
            await BBDownDownloadUtil.DownloadFileAsync(
                server.Url, target, new BBDownDownloadUtil.DownloadConfig(), CancellationToken.None);

            Assert.Equal(server.PayloadHash, TestHash.ComputeSha256Hex(await File.ReadAllBytesAsync(target)));
            // 总长已知时单线程也发闭区间，不再发会被 403 的 bytes=0-
            Assert.Equal(new[] { "HEAD", "GET bytes=0-0", $"GET bytes=0-{PayloadSize - 1}" }, server.Requests);
            Assert.Equal(0, server.RejectedGets);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Theory]
    [InlineData(PayloadSize)]
    [InlineData(PayloadSize / 4)]
    public async Task SingleThread_ClosedRangeWithUnknownTotal_VerifiesWithOpenRange(int headLength)
    {
        using var server = new RangeProbeServer(PayloadSize, headLength: headLength, omitTotal: true);
        var dir = NewTempDir();
        var target = Path.Combine(dir, "video.mp4");
        var original = Config.Current;
        try
        {
            Config.Apply(original with { MaxRetryCount = 1, RetryDelayMs = 0 });
            var download = BBDownDownloadUtil.DownloadFileAsync(
                server.Url, target, new BBDownDownloadUtil.DownloadConfig(), CancellationToken.None);

            if (headLength == PayloadSize)
            {
                await download;
                Assert.Equal(server.PayloadHash, TestHash.ComputeSha256Hex(await File.ReadAllBytesAsync(target)));
            }
            else
            {
                await Assert.ThrowsAsync<IOException>(() => download);
                Assert.False(File.Exists(target));
            }
            Assert.Equal(new[] { "HEAD", $"GET bytes=0-{headLength - 1}", "GET bytes=0-" }, server.Requests);
        }
        finally
        {
            Config.Apply(original);
            Directory.Delete(dir, true);
        }
    }

    /// <summary>
    /// 三种探测形态全部被拒时，最后一种的异常（含状态码）原样抛出：页面层的 host 回退
    /// 依赖 HttpRequestException.StatusCode 判定，不能被吞成 0 长度或包装成别的异常。
    /// </summary>
    [Fact]
    public async Task Probe_AllKindsRejected_PropagatesStatusCode()
    {
        using var server = new RangeProbeServer(PayloadSize, failureStatus: HttpStatusCode.NotFound);
        var dir = NewTempDir();
        try
        {
            var ex = await Assert.ThrowsAsync<HttpRequestException>(() => BBDownDownloadUtil.DownloadFileAsync(
                server.Url, Path.Combine(dir, "video.mp4"), new BBDownDownloadUtil.DownloadConfig(), CancellationToken.None));

            Assert.Equal(HttpStatusCode.NotFound, ex.StatusCode);
            Assert.Equal(new[] { "HEAD", "GET bytes=0-0", "GET" }, server.Requests);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void ReadProbeTotalSize_PartialContent_UsesContentRangeTotal_NotChunkLength()
    {
        var headers = NewContentHeaders();
        headers.ContentLength = 1;
        headers.ContentRange = new ContentRangeHeaderValue(0, 0, 11543892);

        Assert.Equal(11543892, BBDownDownloadUtil.ReadProbeTotalSize(HttpStatusCode.PartialContent, headers));
    }

    [Fact]
    public void ReadProbeTotalSize_PartialContent_UnknownTotal_IsZero()
    {
        var headers = NewContentHeaders();
        headers.ContentLength = 1;
        headers.ContentRange = new ContentRangeHeaderValue(0, 0); // bytes 0-0/*

        Assert.Equal(0, BBDownDownloadUtil.ReadProbeTotalSize(HttpStatusCode.PartialContent, headers));
    }

    [Fact]
    public void ReadProbeTotalSize_Ok_UsesContentLength()
    {
        var headers = NewContentHeaders();
        headers.ContentLength = 4096;

        Assert.Equal(4096, BBDownDownloadUtil.ReadProbeTotalSize(HttpStatusCode.OK, headers));
    }

    [Fact]
    public void ReadProbeTotalSize_NoLength_IsZero()
        => Assert.Equal(0, BBDownDownloadUtil.ReadProbeTotalSize(HttpStatusCode.OK, NewContentHeaders()));

    [Fact]
    public void SizeProbeOrder_HeadThenRangedGetThenPlainGet()
        => Assert.Equal(
            new[] { BBDownDownloadUtil.SizeProbeKind.Head, BBDownDownloadUtil.SizeProbeKind.RangedGet, BBDownDownloadUtil.SizeProbeKind.PlainGet },
            BBDownDownloadUtil.SizeProbeOrder);

    private static HttpContentHeaders NewContentHeaders()
    {
        var headers = new ByteArrayContent([]).Headers;
        headers.ContentLength = null;
        return headers;
    }

    internal static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "bbdown-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>
    /// 默认模拟只接受闭区间的海外源。提供 HEAD 长度时，同时接受开放区间。
    /// 可指定 GET 失败状态或省略 206 的总长，覆盖镜像和占位长度的情形。
    /// </summary>
    internal sealed class RangeProbeServer : IDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly CancellationTokenSource _cts = new();
        private readonly byte[] _payload;
        private readonly int? _headLength;
        private readonly bool _omitTotal;
        private readonly HttpStatusCode? _failureStatus;
        private readonly ConcurrentQueue<string> _requests = new();
        private readonly Task _loop;
        private int _rejectedGets;

        public string Url { get; }
        public string PayloadHash { get; }
        public string[] Requests => _requests.ToArray();
        /// <summary>被 403 拒绝的 GET 次数（无 Range / 开放区间）：修复后的下载路径不应再发出。</summary>
        public int RejectedGets => Volatile.Read(ref _rejectedGets);

        public RangeProbeServer(int size, int? headLength = null, bool omitTotal = false, HttpStatusCode? failureStatus = null)
        {
            _payload = new byte[size];
            new Random(23).NextBytes(_payload);
            PayloadHash = TestHash.ComputeSha256Hex(_payload);
            _headLength = headLength;
            _omitTotal = omitTotal;
            _failureStatus = failureStatus;
            var prefix = $"http://127.0.0.1:{TestPort.Allocate()}/";
            Url = prefix + "file";
            _listener.Prefixes.Add(prefix);
            _listener.Start();
            _loop = Task.Run(async () =>
            {
                try
                {
                    while (!_cts.IsCancellationRequested)
                    {
                        var ctx = await _listener.GetContextAsync();
                        try { await RespondAsync(ctx); }
                        catch { /* 客户端中止：忽略 */ }
                    }
                }
                catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException) { /* 服务停止 */ }
            });
        }

        private async Task RespondAsync(HttpListenerContext ctx)
        {
            var resp = ctx.Response;
            var range = ctx.Request.Headers["Range"];
            _requests.Enqueue(ctx.Request.HttpMethod == "HEAD"
                ? "HEAD"
                : string.IsNullOrEmpty(range) ? "GET" : $"GET {range}");

            if (ctx.Request.HttpMethod == "HEAD")
            {
                if (_headLength is { } headLength)
                    resp.ContentLength64 = headLength;
                else
                    resp.StatusCode = (int)(_failureStatus ?? HttpStatusCode.Forbidden);
                resp.Close();
                return;
            }

            var bounds = string.IsNullOrEmpty(range) ? null : range.Replace("bytes=", "").Split('-');
            bool acceptsRange = bounds is { Length: 2 } && bounds[0] != "" && (bounds[1] != "" || _headLength is not null);
            if (_failureStatus is not null || !acceptsRange)
            {
                Interlocked.Increment(ref _rejectedGets);
                resp.StatusCode = (int)(_failureStatus ?? HttpStatusCode.Forbidden);
                resp.Close();
                return;
            }

            int from = int.Parse(bounds![0]);
            int to = string.IsNullOrEmpty(bounds[1]) ? _payload.Length - 1 : Math.Min(int.Parse(bounds[1]), _payload.Length - 1);
            string total = _omitTotal ? "*" : _payload.Length.ToString(CultureInfo.InvariantCulture);
            int count = to - from + 1;
            resp.StatusCode = 206;
            resp.ContentLength64 = count;
            resp.AddHeader("Content-Range", $"bytes {from}-{to}/{total}");
            await resp.OutputStream.WriteAsync(_payload.AsMemory(from, count), _cts.Token);
            resp.Close();
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { _listener.Stop(); } catch { }
            _listener.Close();
            try { _loop.Wait(TimeSpan.FromSeconds(2)); } catch { }
            _cts.Dispose();
        }
    }
}
