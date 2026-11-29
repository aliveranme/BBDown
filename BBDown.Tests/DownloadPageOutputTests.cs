using BBDown.Core;
using BBDown.Core.Entity;
using BBDown.Core.Util;
using static BBDown.Core.Entity.Entity;

namespace BBDown.Tests;

public class DownloadPageOutputTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AudioOnly_UsesM4aForExistingOutputCheck(bool flv, bool audioExists)
    {
        var workDir = Directory.CreateTempSubdirectory("bbdown-audio-output-");
        var original = Config.Current;
        Config.ApplyToCurrentAsyncFlow(original with { WorkDir = workDir.FullName });
        try
        {
            const string inputUrl = "https://example.test/track";
            var videoPath = Path.Combine(workDir.FullName, "out.mp4");
            var audioPath = Path.Combine(workDir.FullName, "out.m4a");
            var existingPath = audioExists ? audioPath : videoPath;
            await File.WriteAllTextAsync(existingPath, "existing");
            var checkedPaths = new List<string>();
            var downloadUrls = new List<string>();
            var services = new DownloadPageExecutionServices
            {
                BackupHost = "",
                FormatSavePath = (_, _, _, _, _, _, _, _) => "out.mp4",
                DownloadDanmakuAsync = (_, _, _, _, _, _, _) => Task.FromResult<bool?>(null),
                DownloadCoverOnlyAsync = (_, _, _, _, _, _) => Task.FromResult(false),
                TrySkipExistingOutput = (path, _, _, _, _, _) =>
                {
                    checkedPaths.Add(path);
                    return File.Exists(path) && new FileInfo(path).Length > 0;
                },
                PrintSelectedTrackInfo = (_, _, _) => { },
                HandlePcdn = (_, _, _) => { },
                DownloadTrackAsync = (url, path, _, token) =>
                {
                    downloadUrls.Add(url);
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    return File.WriteAllTextAsync(path, "track", token);
                },
                DecryptDrmAsync = (_, _, _, _, _) => Task.CompletedTask,
            };
            var parsed = new ParsedResult();
            if (flv)
                parsed.VideoTracks.Add(new Video { id = "80", dfn = "1080P", baseUrl = inputUrl, codecs = "AVC" });
            else
                parsed.AudioTracks.Add(new Audio { id = "30280", dfn = "M4A", baseUrl = inputUrl, codecs = "M4A", bandwidth = 100, dur = 10 });

            var page = new Page { index = 1, aid = "1", cid = "2", epid = "", title = "", dur = 10, res = "", pubTime = 0 };
            var context = new PageExecutionContext
            {
                Page = page,
                Options = new MyOption { AudioOnly = true },
                VideoInfo = new VInfo { Title = "", Desc = "", Pic = "", PubTime = 0, PagesInfo = [page] },
                SelectedPagesInfo = [page],
                ParsedResult = parsed,
                Description = "",
                Title = "",
                Pic = "",
                CoverPath = "",
                Lang = "",
                SubtitleInfo = [],
                AudioMaterial = [],
                DownloadConfig = new BBDownDownloadUtil.DownloadConfig(),
                Finalizer = new DownloadFinalizer(async (request, path, token) =>
                {
                    Assert.Equal(audioPath, request.SavePath);
                    await File.WriteAllTextAsync(path, "new audio", token);
                    return 0;
                }, PathUtil.ResolveWorkPath, _ => { }),
                DownloadDanmaku = false,
                DownloadDanmakuFormats = [],
                SavePathFormat = "out.mp4",
                PagesCount = 1,
                ApiType = "web",
                PubTime = 0,
                RelatedTask = null,
                CancellationToken = CancellationToken.None,
            };
            var executor = new DownloadPageExecutor(services);

            var succeeded = flv
                ? await executor.DownloadFlvPageAsync(context, [inputUrl], 0)
                : await executor.DownloadDashPageAsync(context, 0, 0);

            Assert.True(succeeded);
            Assert.Equal(audioPath, Assert.Single(checkedPaths));
            if (audioExists)
                Assert.Empty(downloadUrls);
            else
                Assert.Equal(inputUrl, Assert.Single(downloadUrls));
            Assert.Equal("existing", await File.ReadAllTextAsync(existingPath));
            Assert.Equal(audioExists ? "existing" : "new audio", await File.ReadAllTextAsync(audioPath));
        }
        finally
        {
            Config.ApplyToCurrentAsyncFlow(original);
            workDir.Delete(recursive: true);
        }
    }
}
