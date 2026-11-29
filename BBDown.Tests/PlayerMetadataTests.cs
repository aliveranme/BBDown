using BBDown.Core;
using BBDown.Core.Protobuf;
using BBDown.Core.Util;
using Google.Protobuf;
using static BBDown.Core.Entity.Entity;

namespace BBDown.Tests;

public class PlayerMetadataTests
{
    private const string WebPlayerPath = "/x/player/wbi/v2";
    private const string WebViewPath = "/x/web-interface/view";
    private const string AppDmViewPath = "/bilibili.community.service.dm.v1.DM/DmView";

    [Fact]
    public async Task LoggedInChaptersAndSubtitlesShareOneSignedRequest()
    {
        using var server = new FakeBilibiliApiServer();
        server.Register(WebPlayerPath, """
            {"code":0,"data":{"view_points":[{"content":"Opening","from":1,"to":3}],
            "subtitle":{"subtitles":[{"lan":"en","subtitle_url":"//example.com/en.json"}]}}}
            """);

        var result = await GetMetadataAsync(server);

        var request = Assert.Single(server.Requests);
        Assert.Equal(WebPlayerPath, request.Path);
        Assert.Equal("170001", FakeBilibiliApiServer.GetQueryValue(request.Query, "aid"));
        Assert.Equal("999", FakeBilibiliApiServer.GetQueryValue(request.Query, "cid"));
        Assert.Contains("w_rid=", request.Query);
        var point = Assert.Single(result.Points);
        Assert.Equal(("Opening", 1, 3), (point.title, point.start, point.end));
        Assert.Equal("https://example.com/en.json", Assert.Single(result.Subtitles).url);
    }

    [Fact]
    public async Task MissingSubtitleMetadataFallsBackAndPreservesChapters()
    {
        using var server = new FakeBilibiliApiServer();
        server.Register(WebPlayerPath, """
            {"code":0,"data":{"view_points":[{"content":"Opening","from":1,"to":3}]}}
            """);
        server.Register(WebViewPath, """
            {"code":0,"data":{"subtitle":{"list":[{"lan":"en","subtitle_url":"//example.com/fallback.json"}]}}}
            """);

        var result = await GetMetadataAsync(server);

        Assert.Equal([WebPlayerPath, WebViewPath], server.Requests.Select(request => request.Path));
        Assert.Equal("Opening", Assert.Single(result.Points).title);
        Assert.Equal("https://example.com/fallback.json", Assert.Single(result.Subtitles).url);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AppSubtitlesServeAsFallbackOrAnonymousFirstChoice(bool loggedIn)
    {
        using var server = new FakeBilibiliApiServer();
        server.Register(WebPlayerPath, "invalid JSON");
        server.Register(WebViewPath, """{"code":0,"data":{}}""");
        var reply = new DmViewReply
        {
            Subtitle = new VideoSubtitle
            {
                Subtitles = { new SubtitleItem { Lan = "en", SubtitleUrl = "//example.com/app.json" } }
            }
        };
        server.Register(AppDmViewPath, AppHelper.PackMessage(reply.ToByteArray()), "0");

        var result = await GetMetadataAsync(server, includeChapters: loggedIn, loggedIn: loggedIn);

        string[] expectedPaths = loggedIn ? [WebPlayerPath, WebViewPath, AppDmViewPath] : [AppDmViewPath];
        Assert.Equal(expectedPaths, server.Requests.Select(request => request.Path));
        Assert.Equal("POST", server.Requests[^1].Method);
        Assert.Empty(result.Points);
        Assert.Equal("https://example.com/app.json", Assert.Single(result.Subtitles).url);
    }

    [Fact]
    public async Task MalformedChaptersDoNotDiscardSubtitleResponse()
    {
        using var server = new FakeBilibiliApiServer();
        server.Register(WebPlayerPath, """
            {"code":0,"data":{"view_points":null,"subtitle":{"subtitles":[]}}}
            """);

        var result = await GetMetadataAsync(server);

        Assert.Equal(WebPlayerPath, Assert.Single(server.Requests).Path);
        Assert.Empty(result.Points);
        Assert.Empty(result.Subtitles);
    }

    [Theory]
    [InlineData(true, false, 1)]
    [InlineData(false, true, 1)]
    [InlineData(false, false, 0)]
    public async Task FetchesOnlyRequestedMetadata(bool includeChapters, bool includeSubtitles, int requestCount)
    {
        using var server = new FakeBilibiliApiServer();
        server.Register(WebPlayerPath, """
            {"code":0,"data":{"view_points":[{"content":"Opening","from":1,"to":3}],
            "subtitle":{"subtitles":[{"lan":"en","subtitle_url":"//example.com/en.json"}]}}}
            """);

        var result = await GetMetadataAsync(server, includeChapters, includeSubtitles);

        Assert.Equal(requestCount, server.Requests.Count);
        Assert.Equal(includeChapters, result.Points.Count > 0);
        Assert.Equal(includeSubtitles, result.Subtitles.Count > 0);
    }

    [Fact]
    public async Task CancellationDoesNotFallBack()
    {
        using var server = new FakeBilibiliApiServer();
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => GetMetadataAsync(server, token: cancellation.Token));

        Assert.Empty(server.Requests);
    }

    private static async Task<(List<ViewPoint> Points, List<Subtitle> Subtitles)> GetMetadataAsync(
        FakeBilibiliApiServer server, bool includeChapters = true, bool includeSubtitles = true, bool loggedIn = true, CancellationToken token = default)
    {
        Config.ApplyToCurrentAsyncFlow(Config.Current with { Cookie = loggedIn ? "SESSDATA=fixture" : "", Wbi = "fixture_key" });
        return await SubUtil.GetPlayerMetadataAsync(new FixtureApiTransport(server), "170001", "999", "", 1,
            intl: false, includeChapters, includeSubtitles, token);
    }
}
