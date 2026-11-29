using BBDown.Core.Entity;
using static BBDown.Core.Entity.Entity;

namespace BBDown.Tests;

public sealed class DownloadFinalizerTests : IDisposable
{
    private readonly DirectoryInfo _workDir = Directory.CreateTempSubdirectory("bbdown-mux-finalizer-");

    [Theory]
    [InlineData(1, "partial")]
    [InlineData(0, null)]
    [InlineData(0, "")]
    public async Task FailedMux_PreservesExistingOutputAndCleansInputs(int exitCode, string? muxedContent)
    {
        var request = CreateRequest() with { FastSkipChecked = false };
        File.WriteAllText(request.SavePath, "existing output");
        var finalizer = new DownloadFinalizer((_, outputPath, _) =>
        {
            if (muxedContent is not null) File.WriteAllText(outputPath, muxedContent);
            return Task.FromResult(exitCode);
        }, ResolveWorkPath, _ => { });

        Assert.Equal(MuxOutcome.Failed, await finalizer.RunAsync(request));

        Assert.Equal("existing output", File.ReadAllText(request.SavePath));
        Assert.False(Directory.Exists(ResolveWorkPath(request.Page.aid)));
        AssertNoMuxingFiles();
    }

    [Fact]
    public async Task CancellationBeforeMux_CleansInputsWithoutStartingMux()
    {
        var request = CreateRequest();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var finalizer = new DownloadFinalizer(
            (_, _, _) => throw new InvalidOperationException("mux should not start"), ResolveWorkPath, _ => { });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => finalizer.RunAsync(request, cancellation.Token));

        Assert.False(File.Exists(request.SavePath));
        Assert.False(Directory.Exists(ResolveWorkPath(request.Page.aid)));
        AssertNoMuxingFiles();
    }

    [Fact]
    public async Task CancelledMux_DiscardsCandidateAndPreservesExistingOutput()
    {
        var request = CreateRequest() with { FastSkipChecked = false };
        File.WriteAllText(request.SavePath, "existing output");
        using var cancellation = new CancellationTokenSource();
        var finalizer = new DownloadFinalizer((_, outputPath, _) =>
        {
            File.WriteAllText(outputPath, "candidate");
            cancellation.Cancel();
            return Task.FromResult(0);
        }, ResolveWorkPath, _ => { });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => finalizer.RunAsync(request, cancellation.Token));

        Assert.Equal("existing output", File.ReadAllText(request.SavePath));
        Assert.False(Directory.Exists(ResolveWorkPath(request.Page.aid)));
        AssertNoMuxingFiles();
    }

    [Fact]
    public async Task MuxThrows_CleansInputsAndUnpublishedCandidate()
    {
        var request = CreateRequest();
        var finalizer = new DownloadFinalizer((_, outputPath, _) =>
        {
            File.WriteAllText(outputPath, "unpublished output");
            throw new IOException("mux failure");
        }, ResolveWorkPath, _ => { });

        await Assert.ThrowsAsync<IOException>(() => finalizer.RunAsync(request));
        Assert.False(File.Exists(request.SavePath));
        Assert.False(Directory.Exists(ResolveWorkPath(request.Page.aid)));
        AssertNoMuxingFiles();
    }

    [Fact]
    public async Task CancellationAfterCommit_DoesNotReportAnAlreadyPublishedFileAsCancelled()
    {
        var request = CreateRequest();
        using var cancellation = new CancellationTokenSource();
        var finalizer = new DownloadFinalizer((_, outputPath, _) =>
        {
            File.WriteAllText(outputPath, "muxed output");
            return Task.FromResult(0);
        }, ResolveWorkPath, _ =>
        {
            Assert.True(File.Exists(request.SavePath));
            cancellation.Cancel();
        });

        Assert.Equal(MuxOutcome.Succeeded, await finalizer.RunAsync(request, cancellation.Token));

        Assert.Equal("muxed output", File.ReadAllText(request.SavePath));
        Assert.False(Directory.Exists(ResolveWorkPath(request.Page.aid)));
    }

    private DownloadFinalizationRequest CreateRequest()
    {
        var page = new Page { index = 1, aid = "1", cid = "2", epid = "", title = "", dur = 10, res = "", pubTime = 0 };
        var info = new VInfo { Title = "", Desc = "", Pic = "", PubTime = 0, PagesInfo = [page] };
        var parsed = new ParsedResult();
        parsed.VideoTracks.Add(new Video { id = "80", dfn = "1080P", baseUrl = "", codecs = "AVC" });
        parsed.AudioTracks.Add(new Audio { id = "30280", dfn = "M4A", baseUrl = "", codecs = "M4A", bandwidth = 100, dur = 10 });
        Directory.CreateDirectory(ResolveWorkPath(page.aid));

        return new DownloadFinalizationRequest(
            UseMp4box: false,
            Options: new MyOption(),
            Page: page,
            VideoInfo: info,
            SelectedPagesInfo: [page],
            ParsedResult: parsed,
            Description: "",
            Title: "",
            CoverPath: CreateInput("1/cover.jpg"),
            Lang: "",
            SubtitleInfo: [new Subtitle { lan = "en", url = "", path = CreateInput("1/sub.srt") }],
            AudioMaterial: [new AudioMaterial("extra", "", CreateInput("1/extra.m4a"))],
            VideoPath: CreateInput("1/video.mp4"),
            AudioPath: CreateInput("1/audio.m4a"),
            SavePath: ResolveWorkPath("out.mp4"),
            IsHevc: false,
            VideoOnly: false,
            AudioOnly: false,
            Bangumi: false,
            FastSkipChecked: true,
            RelatedTask: null);
    }

    private string ResolveWorkPath(string path) => Path.Combine(_workDir.FullName, path);

    private string CreateInput(string path)
    {
        var fullPath = ResolveWorkPath(path);
        File.WriteAllText(fullPath, "input");
        return fullPath;
    }

    private void AssertNoMuxingFiles() => Assert.Empty(_workDir.GetFiles("*.muxing-*"));

    public void Dispose() => _workDir.Delete(recursive: true);
}
