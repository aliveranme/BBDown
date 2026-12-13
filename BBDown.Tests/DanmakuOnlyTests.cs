using BBDown.Core;
using BBDown.Core.Entity;
using static BBDown.Core.Entity.Entity;

namespace BBDown.Tests;

public class DanmakuOnlyTests
{
    private static PageDownloadRequest CreateRequest(string pattern)
    {
        var pages = Enumerable.Range(1, 12).Select(i => new Page
        {
            index = i,
            aid = "1",
            cid = (100 + i).ToString(),
            epid = "",
            title = $"part{i}",
            dur = 10,
            res = "",
            pubTime = 0
        }).ToList();
        var info = new VInfo { Title = "series", Desc = "", Pic = "", PubTime = 0, PagesInfo = pages };
        var options = new MyOption { DanmakuOnly = true, ForceHttp = true };
        var job = new DownloadPagesRequest(options, info, [], [], null, true, [BBDownDanmakuFormat.Xml],
            "input", "", "", 0, "web", null);
        return new PageDownloadRequest(job, pages[1], [pages[1]], pattern);
    }

    [Theory]
    [InlineData(Program.MultiPageDefaultSavePath, "series/[P02]part2.mp4", true)]
    [InlineData("<dfn>/<pageNumberWithZero>-<cid>", "02-102.mp4", false)]
    [InlineData("<videoTitle>/<audioCodecs>", "series/102.mp4", null)]
    public async Task DanmakuOnly_UsesPageMetadataAndReturnsDownloadResult(string pattern, string expected, bool? result)
    {
        var request = CreateRequest(pattern);
        var workDir = Path.Combine(Path.GetTempPath(), "bbdown-danmaku");
        Config.ApplyToCurrentAsyncFlow(Config.Current with { WorkDir = workDir });
        using var cancellation = new CancellationTokenSource();
        int calls = 0;
        var actual = await Program.TryDownloadDanmakuOnlyAsync(request, "series",
            (path, page, options, config, formats, _, token) =>
            {
                calls++;
                Assert.Equal(Path.GetFullPath(expected, workDir), Path.GetFullPath(path));
                Assert.Same(request.Page, page);
                Assert.Same(request.Job.Options, options);
                Assert.True(config.ForceHttp);
                Assert.Equal(BBDownDanmakuFormat.Xml, Assert.Single(formats));
                Assert.Equal(cancellation.Token, token);
                return Task.FromResult(result);
            }, cancellation.Token);

        Assert.Equal(1, calls);
        Assert.Equal(result ?? false, actual);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task NormalOrInfoOnly_ContinuesToStreamParsing(bool danmakuOnly, bool infoOnly)
    {
        var request = CreateRequest(Program.SinglePageDefaultSavePath);
        request.Job.Options.DanmakuOnly = danmakuOnly;
        request.Job.Options.OnlyShowInfo = infoOnly;
        var result = await Program.TryDownloadDanmakuOnlyAsync(request, "series",
            (_, _, _, _, _, _, _) => throw new InvalidOperationException(), CancellationToken.None);
        Assert.Null(result);
    }
}
