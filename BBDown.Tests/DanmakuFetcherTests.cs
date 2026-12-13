using BBDown.Core;
using BBDown.Core.Protobuf;
using BBDown.Core.Util;
using Google.Protobuf;

namespace BBDown.Tests;

public class DanmakuFetcherTests
{
    private const string DmSegMobilePath = "/bilibili.community.service.dm.v1.DM/DmSegMobile";

    private static DmSegMobileReply SampleReply() => new()
    {
        Elems =
        {
            new DanmakuElem
            {
                Progress = 12340,
                Mode = 4,
                Fontsize = 25,
                Color = 16777215,
                MidHash = "abc",
                Content = "底部弹幕",
                Ctime = 1600000000,
                Pool = 1,
                IdStr = "123",
            },
        },
    };

    /// <summary>720 秒需要 2 段；每段都被拉取并合并，elem 字段按 XML p 属性顺序还原。</summary>
    [Fact]
    public async Task FetchFullAsync_PullsEverySegmentAndMapsElems()
    {
        using var server = new FakeBilibiliApiServer();
        server.Register(DmSegMobilePath, AppHelper.PackMessage(SampleReply().ToByteArray()), "0");

        var items = await DanmakuFetcher.FetchFullAsync(
            new FixtureApiTransport(server), "170001", "999", durSeconds: 720, CancellationToken.None);

        Assert.Equal(2, server.Requests.Count);
        Assert.All(server.Requests, request =>
        {
            Assert.Equal(DmSegMobilePath, request.Path);
            Assert.Equal("POST", request.Method);
        });

        var item = items[0];
        Assert.Equal(2, items.Length);
        Assert.Equal("底部弹幕", item.Content);
        Assert.Equal(3, item.DanmakuMode); // 模式 4 = 底部弹幕
        Assert.Equal("FFFFFF", item.Color);
        Assert.Equal("abc", item.MidHash);
        Assert.Equal(12.34, item.Second, 3); // progress 毫秒 → 秒
        Assert.Equal("0:00:12.34", item.StartTime);
        Assert.Equal("12.34,4,25,16777215,1600000000,1,abc,123", item.P);
    }

    /// <summary>时长未知时，整批为空才停止探测。</summary>
    [Fact]
    public async Task FetchFullAsync_UnknownDurationStopsAfterEmptyBatch()
    {
        using var server = new FakeBilibiliApiServer();
        server.Register(DmSegMobilePath, AppHelper.PackMessage(new DmSegMobileReply().ToByteArray()), "0");

        var items = await DanmakuFetcher.FetchFullAsync(
            new FixtureApiTransport(server), "170001", "999", durSeconds: 0, CancellationToken.None);

        Assert.Empty(items);
        Assert.Equal(4, server.Requests.Count); // 首批 4 段并发，全空即收敛
    }

    private sealed class SegmentTransport(Func<long, byte[]> respond) : IApiTransport
    {
        public List<long> Indices { get; } = [];

        public Task<string> GetStringAsync(string url, CancellationToken token = default, bool rejectHtml = true)
            => throw new NotSupportedException();

        public Task<byte[]> PostAsync(string url, byte[] body, Dictionary<string, string>? headers, CancellationToken token = default)
        {
            var request = DmSegMobileReq.Parser.ParseFrom(AppHelper.ReadMessage(body));
            Assert.Equal(170001L, request.Pid);
            Assert.Equal(999L, request.Oid);
            Assert.Equal(1, request.Type);
            Indices.Add(request.SegmentIndex);
            return Task.FromResult(respond(request.SegmentIndex));
        }
    }

    [Fact]
    public async Task FetchFullAsync_KnownDurationKeepsSparseLastSegment()
    {
        var transport = new SegmentTransport(i => i == 5 ? AppHelper.PackMessage(SampleReply().ToByteArray()) : new byte[5]);
        var items = await DanmakuFetcher.FetchFullAsync(transport, "170001", "999", 1441, CancellationToken.None);
        Assert.Single(items);
        Assert.Equal(new long[] { 1, 2, 3, 4, 5 }, transport.Indices);
    }

    [Fact]
    public async Task FetchFullAsync_AcceptsEmptyCompressedFrameAndFallsBackToNumericId()
    {
        var reply = SampleReply();
        reply.Elems[0].ClearIdStr();
        reply.Elems[0].Id = 9876543210L;
        var transport = new SegmentTransport(i => i == 1 ? [1, 0, 0, 0, 0] : AppHelper.PackMessage(reply.ToByteArray()));
        var items = await DanmakuFetcher.FetchFullAsync(transport, "170001", "999", 361, CancellationToken.None);
        Assert.EndsWith(",9876543210", Assert.Single(items).P);
    }

    [Theory]
    [InlineData("0200000000")]
    [InlineData("0000000003")]
    public async Task FetchFullAsync_RejectsInvalidFrames(string hex)
    {
        var transport = new SegmentTransport(_ => Convert.FromHexString(hex));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            DanmakuFetcher.FetchFullAsync(transport, "170001", "999", 360, CancellationToken.None));
    }

    [Fact]
    public async Task FetchFullAsync_CancelledBeforeDispatch()
    {
        var transport = new SegmentTransport(_ => new byte[5]);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            DanmakuFetcher.FetchFullAsync(transport, "170001", "999", 360, new CancellationToken(true)));
        Assert.Empty(transport.Indices);
    }

    /// <summary>完整模式的 XML 产物由内存回写，必须能被现有的采样版解析路径读回同构数据。</summary>
    [Theory]
    [InlineData("正常弹幕", "正常弹幕")]
    [InlineData("😀\u0001<&>", "😀\uFFFD<&>")]
    public async Task SaveAsXmlAsync_RoundTripsThroughParseXml(string content, string expected)
    {
        var path = Path.Combine(Path.GetTempPath(), $"bbdown-danmaku-{Guid.NewGuid():N}.xml");
        DanmakuUtil.DanmakuItem[] items =
        [
            new(["12.34", "1", "25", "16777215", "1600000000", "1", "abc", "123"], content),
        ];

        try
        {
            await DanmakuUtil.SaveAsXmlAsync(items, path);
            var back = Assert.Single(DanmakuUtil.ParseXml(path)!);
            Assert.Equal(expected, back.Content);
            Assert.Equal("12.34,1,25,16777215,1600000000,1,abc,123", back.P);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }
}
