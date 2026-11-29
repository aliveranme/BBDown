using BBDown.Core;
using BBDown.Core.Fetcher;

namespace BBDown.Tests;

public class FavListFetcherTests
{
    private const string FolderPath = "/x/v3/fav/folder/created/list-all";
    private const string ResourcesPath = "/x/v3/fav/resource/list";
    private const string VideoPath = "/x/web-interface/view";

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task ListNewAids_ScansPastKnownPagesWithoutRequestingVideoDetails(bool defaultFolder, bool fullScan)
    {
        using var server = new FakeBilibiliApiServer();
        server.Register(FolderPath, """{"code":0,"data":{"list":[{"id":42}]}}""");
        server.Register(ResourcesPath, "pn", "1", """
            {"code":0,"data":{"info":{"media_count":100},"medias":[{"id":100,"page":5,"attr":0}]}}
            """);
        server.Register(ResourcesPath, "pn", "2", """
            {"code":0,"data":{"medias":[{"id":"200","page":3,"attr":0},{"id":201,"page":1,"attr":1},
            {"page":2,"attr":0},{"id":203,"page":2,"attr":0}]}}
            """);
        server.Register(ResourcesPath, "pn", "3", """
            {"code":0,"data":{"medias":[{"id":200,"page":3,"attr":0},{"id":202,"page":1,"attr":0}]}}
            """);
        server.Register(ResourcesPath, "pn", "4", """{"code":0,"data":{"medias":null}}""");
        var fetcher = new FavListFetcher(new FixtureApiTransport(server));

        var aids = await fetcher.ListNewAidsAsync(defaultFolder ? "favId::51" : "favId:42:51",
            new HashSet<string> { "100" }, fullScan);

        Assert.Equal(["200", "203", "202"], aids);
        if (defaultFolder)
        {
            Assert.Equal(FolderPath, server.Requests[0].Path);
            Assert.Equal("51", FakeBilibiliApiServer.GetQueryValue(server.Requests[0].Query, "up_mid"));
        }
        var listRequests = server.Requests.Skip(defaultFolder ? 1 : 0).ToArray();
        Assert.Equal(["1", "2", "3", "4"], listRequests.Select(r => FakeBilibiliApiServer.GetQueryValue(r.Query, "pn")));
        Assert.All(listRequests, request =>
        {
            Assert.Equal(ResourcesPath, request.Path);
            Assert.Equal("42", FakeBilibiliApiServer.GetQueryValue(request.Query, "media_id"));
        });
    }

    [Fact]
    public async Task ListNewAids_PropagatesPagingApiErrors()
    {
        using var server = new FakeBilibiliApiServer();
        server.Register(ResourcesPath, "pn", "1", """
            {"code":0,"data":{"info":{"media_count":21},"medias":[{"id":100,"page":1}]}}
            """);
        server.Register(ResourcesPath, "pn", "2", """{"code":-404,"message":"unavailable"}""");
        var fetcher = new FavListFetcher(new FixtureApiTransport(server));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fetcher.ListNewAidsAsync("favId:42:51", new HashSet<string>(), fullScan: false));

        Assert.Contains("第 2 页", error.Message);
        Assert.Contains("-404", error.Message);
    }

    [Fact]
    public async Task FetchAsync_StillExpandsPartsAndReturnsFolderMetadata()
    {
        using var server = new FakeBilibiliApiServer();
        server.Register(ResourcesPath, "pn", "1", """
            {"code":0,"data":{"info":{"media_count":21,"title":" Collection ","intro":" Overview ","ctime":5},
            "medias":[{"id":200,"title":"Video","intro":"Introduction","page":2,"attr":0}]}}
            """);
        server.Register(ResourcesPath, "pn", "2", """
            {"code":0,"data":{"medias":[{"id":201,"page":1,"attr":0,"ugc":{"first_cid":101}}]}}
            """);
        server.Register(VideoPath, "aid", "200", """
            {"code":0,"data":{"owner":{},"pic":"video-cover",
            "pages":[{"page":1,"cid":99,"part":"one","duration":8},{"page":2,"cid":100,"part":"two","duration":9}]}}
            """);
        var fetcher = new FavListFetcher(new FixtureApiTransport(server));

        var info = await fetcher.FetchAsync("favId:42:51");

        Assert.Equal("Collection", info.Title);
        Assert.Equal("Overview", info.Desc);
        Assert.Equal(5, info.PubTime);
        Assert.Equal([1, 2, 3], info.PagesInfo.Select(p => p.index));
        Assert.Equal(["99", "100", "101"], info.PagesInfo.Select(p => p.cid));
        Assert.Equal(["Video_P1_one", "Video_P2_two"], info.PagesInfo.Take(2).Select(p => p.title));
        Assert.Equal([ResourcesPath, VideoPath, ResourcesPath], server.Requests.Select(r => r.Path));
    }

    [Fact]
    public void FactoryMakesFavoritesAvailableToSubscriptionListing()
    {
        Assert.IsAssignableFrom<IAidLister>(FetcherFactory.CreateFetcher("favId:42:51", false));
    }
}
