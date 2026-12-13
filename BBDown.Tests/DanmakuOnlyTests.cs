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
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    public async Task NormalOrInfoOnly_ContinuesToStreamParsing(bool danmakuOnly, bool full, bool infoOnly)
    {
        var request = CreateRequest(Program.SinglePageDefaultSavePath);
        request.Job.Options.DanmakuOnly = danmakuOnly;
        request.Job.Options.DanmakuOnlyFull = full;
        request.Job.Options.OnlyShowInfo = infoOnly;
        var result = await Program.TryDownloadDanmakuOnlyAsync(request, "series",
            (_, _, _, _, _, _, _) => throw new InvalidOperationException(), CancellationToken.None);
        Assert.Null(result);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FullMode_UsesNestedPathAndPreservesXmlWhenFiltered(bool alsoSample)
    {
        var dir = Directory.CreateTempSubdirectory("bbdown-full-");
        Config.ApplyToCurrentAsyncFlow(Config.Current with { WorkDir = dir.FullName });
        var request = CreateRequest("<videoTitle>/<cid>");
        var options = request.Job.Options;
        options.DanmakuOnly = alsoSample;
        options.DanmakuOnlyFull = true;
        options.DanmakuFilter = "隐藏";
        var task = new DownloadTask("1", "input", 0);
        DanmakuUtil.DanmakuItem[] items =
        [
            new(["1", "1", "25", "16777215", "1", "0", "abc", "1"], "保留<&>"),
            new(["2", "1", "25", "16777215", "1", "0", "def", "2"], "隐藏"),
        ];
        try
        {
            var result = await Program.TryDownloadDanmakuOnlyAsync(request, "series",
                async (path, _, opts, _, _, _, token) => await Program.SaveDanmakuOutputsAsync(
                    path, items, opts, BBDownDanmakuFormatInfo.DefaultFormats, task, token), CancellationToken.None);

            Assert.True(result);
            var xml = Path.Combine(dir.FullName, "series", "102.xml");
            var ass = Path.ChangeExtension(xml, ".ass");
            Assert.Equal(2, task.SavePaths.Count);
            var back = DanmakuUtil.ParseXml(xml)!;
            Assert.Equal(2, back.Length);
            Assert.Equal("保留<&>", back[0].Content);
            var text = await File.ReadAllTextAsync(ass);
            Assert.Contains("保留<&>", text);
            Assert.DoesNotContain("隐藏", text);
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FullMode_NoNewOutputPreservesOldFilesAndDoesNotReportSuccess(bool empty)
    {
        var dir = Directory.CreateTempSubdirectory("bbdown-existing-");
        var xml = Path.Combine(dir.FullName, "test.xml");
        var ass = Path.ChangeExtension(xml, ".ass");
        var task = new DownloadTask("1", "input", 0);
        var options = new MyOption { DanmakuOnlyFull = true, DanmakuFilterUser = "abc" };
        try
        {
            await File.WriteAllTextAsync(xml, "old xml");
            await File.WriteAllTextAsync(ass, "old ass");
            DanmakuUtil.DanmakuItem[] items = empty ? [] :
                [new(["1", "1", "25", "16777215", "1", "0", "abc", "1"], "用户弹幕")];
            var produced = await Program.SaveDanmakuOutputsAsync(Path.ChangeExtension(xml, ".mp4"), items, options,
                empty ? BBDownDanmakuFormatInfo.DefaultFormats : [BBDownDanmakuFormat.Ass], task, CancellationToken.None);

            Assert.False(produced);
            Assert.Empty(task.SavePaths);
            Assert.Equal("old xml", await File.ReadAllTextAsync(xml));
            Assert.Equal("old ass", await File.ReadAllTextAsync(ass));
        }
        finally
        {
            dir.Delete(true);
        }
    }
}
