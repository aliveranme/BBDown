using BBDown.Core;
using BBDown.Core.Entity;
using BBDown.Core.Util;
using static BBDown.Core.Entity.Entity;

namespace BBDown.Tests;

public sealed class DownloadOrchestratorWorkspaceTests : IDisposable
{
    private readonly DirectoryInfo _workDir = Directory.CreateTempSubdirectory("bbdown-page-workspace-");

    [Theory]
    [InlineData("1", "1", false)]
    [InlineData("1", "2", true)]
    [InlineData("2", "2", false)]
    public async Task SharedAidWorkspace_SerializesPageExecutionAcrossOutputPaths(
        string secondAid, string secondCid, bool useWorkDirAlias)
    {
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string? firstContentsAtCleanup = null;
        var first = CreateOrchestrator(async (request, _) =>
        {
            Assert.Equal("first-output", request.SavePathFormat);
            var cover = WriteCover(request.Page.aid, "first");
            firstEntered.SetResult();
            await releaseFirst.Task;
            firstContentsAtCleanup = File.ReadAllText(cover);
            File.Delete(cover);
            return true;
        });
        var second = CreateOrchestrator((request, _) =>
        {
            Assert.Equal("second-output", request.SavePathFormat);
            WriteCover(request.Page.aid, "second");
            secondEntered.SetResult();
            return Task.FromResult(true);
        });

        string otherWorkDir = useWorkDirAlias
            ? Path.Combine(_workDir.CreateSubdirectory("alias").FullName, "..")
            : _workDir.FullName;
        var firstWork = RunAsync(first, CreateJob("1", "1", "first-output"), _workDir.FullName);
        Task secondWork;
        bool secondEnteredWhileFirstHeldWorkspace;
        try
        {
            await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            secondWork = RunAsync(second, CreateJob(secondAid, secondCid, "second-output"), otherWorkDir);
            secondEnteredWhileFirstHeldWorkspace = secondEntered.Task.IsCompleted;
        }
        finally
        {
            releaseFirst.TrySetResult();
        }

        await Task.WhenAll(firstWork, secondWork).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(secondAid != "1", secondEnteredWhileFirstHeldWorkspace);
        Assert.True(secondEntered.Task.IsCompleted);
        Assert.Equal("first", firstContentsAtCleanup);
    }

    [Fact]
    public async Task CancelledWorkspaceWait_DoesNotRunPageOrLeaveLockRegistered()
    {
        var initialLocks = BBDownDownloadUtil.ActivePathLockCount;
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = CreateOrchestrator(async (_, _) =>
        {
            await releaseFirst.Task;
            return true;
        });
        var secondWasCalled = false;
        var second = CreateOrchestrator((_, _) =>
        {
            secondWasCalled = true;
            return Task.FromResult(true);
        });
        var job = CreateJob("1", "1", "out");
        var firstWork = RunAsync(first, job, _workDir.FullName);
        try
        {
            using var cancellation = new CancellationTokenSource();
            var secondWork = RunAsync(second, job, _workDir.FullName, cancellation.Token);
            await cancellation.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => secondWork.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.False(secondWasCalled);
        }
        finally
        {
            releaseFirst.TrySetResult();
            await firstWork.WaitAsync(TimeSpan.FromSeconds(5));
        }

        await RunAsync(second, job, _workDir.FullName).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(secondWasCalled);
        Assert.Equal(initialLocks, BBDownDownloadUtil.ActivePathLockCount);
    }

    [Fact]
    public async Task PageWorkspace_CanAcquireFileLockForSamePath()
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var pageRan = false;
        var orchestrator = CreateOrchestrator((request, token) => BBDownDownloadUtil.RunWithPathLockAsync(
            PathUtil.ResolveWorkPath(request.Page.aid), () =>
            {
                pageRan = true;
                return Task.FromResult(true);
            }, token));

        await RunAsync(orchestrator, CreateJob("1", "1", "out"), _workDir.FullName, cancellation.Token);

        Assert.True(pageRan);
    }

    private static DownloadOrchestrator CreateOrchestrator(Func<PageDownloadRequest, CancellationToken, Task<bool>> page)
        => new((_, _, _) => null,
            (template, _, _, _) => template,
            (_, _) => Task.FromResult(false),
            (_, _) => Task.CompletedTask,
            page,
            (_, _, _, _) => Task.CompletedTask,
            _ => { },
            _ => { });

    private static DownloadPagesRequest CreateJob(string aid, string cid, string output)
    {
        var page = new Page { index = 1, aid = aid, cid = cid, epid = "", title = "", dur = 0, res = "", pubTime = 0 };
        var info = new VInfo { Title = "", Desc = "", Pic = "", PubTime = 0, PagesInfo = [page] };
        return new DownloadPagesRequest(new MyOption { FilePattern = output }, info, [], [], null, false, [],
            "input", "", "", 0, "", null);
    }

    private static async Task RunAsync(DownloadOrchestrator orchestrator, DownloadPagesRequest job, string workDir,
        CancellationToken token = default)
    {
        Config.ApplyToCurrentAsyncFlow(Config.Current with { WorkDir = workDir });
        await orchestrator.RunAsync(job, token);
    }

    private static string WriteCover(string aid, string contents)
    {
        var workDir = PathUtil.ResolveWorkPath(aid);
        Directory.CreateDirectory(workDir);
        var cover = Path.Combine(workDir, "cover.jpg");
        File.WriteAllText(cover, contents);
        return cover;
    }

    public void Dispose() => _workDir.Delete(recursive: true);
}
