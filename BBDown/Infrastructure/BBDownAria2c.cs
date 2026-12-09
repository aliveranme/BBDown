using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BBDown.Core.Util;

namespace BBDown;

static class BBDownAria2c
{
    public static string ARIA2C = "aria2c";

    /// <summary>aria2c 外部进程执行器。默认用系统进程实现，测试可注入假进程。</summary>
    public static IExternalProcessRunner ProcessRunner { get; set; } = new SystemProcessRunner();

    public static async Task<int> RunCommandCodeAsync(string command, string args, string? stdinContent = null, CancellationToken token = default)
    {
        // 参数仍以命令行字符串传入（aria2c 的 --aria2c-args 是整串配置），
        // 这里切分成逐项 argv 交给执行器——统一超时、整树终止与输出限流。
        var spec = new ExternalProcessSpec
        {
            FileName = command,
            Arguments = CommandLineSplitter.Split(args),
            StandardInput = stdinContent,
            ToolDisplayName = command,
            // aria2c 的进度输出走 stdout，量很大，这里不转发（保持原行为：不重定向）。
            // 进程级兜底超时 6 小时：aria2c 自带网络层超时（--timeout 默认 60s 读超时 +
            // --max-tries 默认 5 次）会在网络挂死后自行退出，正常大文件下载远小于此值；
            // 但极端场景（aria2c 进程完全挂死/僵死）下无兜底会永久阻塞 CLI、并在 serve
            // 模式下永久占住并发下载槽（SemaphoreSlim 槽位释放只发生在任务结束）。此值
            // 只作"进程僵死"的最后防线，不构成正常下载的时限。
            TimeoutMs = 6 * 60 * 60 * 1000,
        };
        return await ProcessRunner.RunAsync(spec, token);
    }

    public static async Task DownloadFileByAria2cAsync(string url, string path, string extraArgs, CancellationToken token = default)
    {
        // URL、请求头、目标路径都通过 aria2 的 input-file 传入，而非命令行参数。
        // Cookie 里含 SESSDATA 等登录凭据，放进命令行会被本机其他用户从进程列表
        // （ps / /proc）直接读到；Unix 走 stdin（既不进 ps 也不落盘），Windows 因
        // 控制文件收尾缺陷改用用户临时文件（见下方平台分流说明）。
        // input-file 格式：URI 单独一行，其后缩进行为该 URI 的专属选项。
        // URL 与 Cookie 都是外部输入（API 响应/用户配置）：换行即 input-file 的指令行
        // 分隔符，不剥离可注入任意 aria2c 指令行（新 URI/all-proxy/dir 等，RF-21）。
        var input = new StringBuilder();
        input.Append(url.Replace("\r", "").Replace("\n", "")).Append('\n');
        if (!url.Contains("platform=android_tv_yst") && !url.Contains("platform=android"))
            input.Append("  header=Referer: https://www.bilibili.com\n");
        input.Append($"  header=User-Agent: {HTTPUtil.GetUserAgent(null)}\n");
        if (!string.IsNullOrEmpty(Core.Config.Current.Cookie))
            input.Append("  header=Cookie: ").Append(Core.Config.Current.Cookie.Replace("\r", "").Replace("\n", "")).Append('\n');
        var dir = Path.GetDirectoryName(path);
        input.Append("  dir=").Append(string.IsNullOrEmpty(dir) ? "." : dir).Append('\n');
        input.Append("  out=").Append(Path.GetFileName(path)).Append('\n');

        // 退出码必须校验：非零退出（连接失败/限速中止/磁盘满等）即便产物文件恰好存在，
        // 也可能是残缺内容被误当成成功进入混流。用户取消/超时由执行器抛
        // OperationCanceledException/TimeoutException，这里只处理正常结束后的非零码。
        // --continue=true 断点续传：中断留下的 .aria2 控制文件让下次运行从中断处续传，
        // 而非在 --allow-overwrite 下每次从头重下。
        //
        // 输入文件传递方式按平台分流：Windows 上 aria2 1.37.0 的 --input-file=-
        // 无法正常收尾控制文件——中断和成功都会留下 *.aria2__temp 而没有 *.aria2，
        // 断点续传失效；更糟的是预分配后的等长产物会被 PrepareAria2cTarget 误判为
        // 已完成（见 BBDownDownloadUtil 的 __temp 守卫）。改用用户临时目录下的输入
        // 文件后控制文件恢复正常；文件仅存活于本次 aria2 进程期间，失败路径在 finally
        // 删除。Unix 保持 stdin（控制文件行为正常，且 Cookie 不落盘）。
        string? inputFile = null;
        try
        {
            string inputArgument;
            string? stdinContent;
            if (OperatingSystem.IsWindows())
            {
                inputFile = Path.Combine(Path.GetTempPath(), $"bbdown-aria2-{Guid.NewGuid():N}.txt");
                // 写完即关闭：aria2c 以普通只读方式打开输入文件。临时文件仅存活于本次
                // aria2 进程期间，正常/失败/取消路径都在 finally 删除；进程被强杀时可能
                // 残留，但文件名随机且位于当前用户 %TEMP%。
                await File.WriteAllTextAsync(inputFile, input.ToString(), new UTF8Encoding(false), token);
                inputArgument = $"--input-file=\"{inputFile}\"";
                stdinContent = null;
            }
            else
            {
                inputArgument = "--input-file=-";
                stdinContent = input.ToString();
            }

            int code = await RunCommandCodeAsync(ARIA2C,
                $"--auto-file-renaming=false --download-result=hide --allow-overwrite=true --continue=true --console-log-level=warn -x16 -s16 -j16 -k5M {extraArgs} {inputArgument}",
                stdinContent, token);
            if (code != 0)
            {
                var message = $"aria2c 下载失败，退出码 {code}（{DescribeAria2cExitCode(code)}），目标: {path}";
                if (code is 2 or 3 or 4 or 5 or 6 or 8 or 19 or 22 or 23 or 24 or 29)
                    throw new DownloadTransportException(message);
                throw new InvalidOperationException(message);
            }
        }
        finally
        {
            if (inputFile is not null)
            {
                try { if (File.Exists(inputFile)) File.Delete(inputFile); }
                catch (IOException) { /* 临时文件删除失败不影响下载结果 */ }
                catch (UnauthorizedAccessException) { /* 同上 */ }
            }
        }
    }

    /// <summary>aria2c 常见退出码的中文释义，用于错误信息可读化。</summary>
    private static string DescribeAria2cExitCode(int code) => code switch
    {
        1 => "未知错误",
        2 => "超时",
        3 => "资源不存在（如 HTTP 404）",
        4 => "达到资源不存在的错误次数上限",
        5 => "因下载速度过慢被中止",
        6 => "网络问题",
        7 => "存在未完成的下载",
        8 => "服务器不支持断点续传",
        9 => "磁盘空间不足",
        13 => "文件已存在",
        16 => "无法创建或截断文件",
        17 => "文件 I/O 错误",
        18 => "无法创建目录",
        19 => "域名解析失败",
        22 => "HTTP 响应头异常",
        23 => "重定向过多",
        24 => "HTTP 认证失败",
        28 => "参数错误",
        29 => "服务器过载或维护中",
        _ => "未知错误",
    };
}
