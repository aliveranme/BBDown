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

    /// <summary>空段说明已到末尾，立即停止翻段而不是把剩余段都请求一遍。</summary>
    [Fact]
    public async Task FetchFullAsync_StopsWhenSegmentIsEmpty()
    {
        using var server = new FakeBilibiliApiServer();
        server.Register(DmSegMobilePath, AppHelper.PackMessage(new DmSegMobileReply().ToByteArray()), "0");

        var items = await DanmakuFetcher.FetchFullAsync(
            new FixtureApiTransport(server), "170001", "999", durSeconds: 3600, CancellationToken.None);

        Assert.Empty(items);
        Assert.Equal(4, server.Requests.Count); // 首批 4 段并发，全空即收敛
    }

    /// <summary>完整模式的 XML 产物由内存回写，必须能被现有的采样版解析路径读回同构数据。</summary>
    [Fact]
    public async Task SaveAsXmlAsync_RoundTripsThroughParseXml()
    {
        var path = Path.Combine(Path.GetTempPath(), $"bbdown-danmaku-{Guid.NewGuid():N}.xml");
        DanmakuUtil.DanmakuItem[] items =
        [
            new(["12.34", "1", "25", "16777215", "1600000000", "1", "abc", "123"], "正常弹幕"),
        ];

        try
        {
            await DanmakuUtil.SaveAsXmlAsync(items, path);
            var back = Assert.Single(DanmakuUtil.ParseXml(path)!);
            Assert.Equal("正常弹幕", back.Content);
            Assert.Equal("12.34,1,25,16777215,1600000000,1,abc,123", back.P);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }
}
