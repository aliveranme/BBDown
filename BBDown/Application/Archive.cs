using System;
using System.Buffers;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using BBDown.Core;
namespace BBDown;

internal partial class Program
{
    private static readonly SemaphoreSlim fileLock = new(1, 1);
    internal const int ArchiveReadBufferSize = 16 * 1024;

    public static async Task SaveAidToFileAsync(string aid, CancellationToken cancellationToken)
    {
        await fileLock.WaitAsync(cancellationToken);
        try
        {
            string filePath = Path.Combine(APP_DIR, "BBDown.archives");
            var dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);
            Logger.LogDebug("文件路径：{0}", filePath);
            await File.AppendAllTextAsync(filePath, $"{aid}|", cancellationToken);
        }
        finally
        {
            fileLock.Release();
        }
    }

    public static async Task<bool> CheckAidFromFileAsync(string aid, CancellationToken cancellationToken)
    {
        await fileLock.WaitAsync(cancellationToken);
        try
        {
            string filePath = Path.Combine(APP_DIR, "BBDown.archives");
            if (!File.Exists(filePath)) return false;
            Logger.LogDebug("文件路径：{0}", filePath);
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                ArchiveReadBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
            using var reader = new StreamReader(stream, Encoding.UTF8,
                detectEncodingFromByteOrderMarks: true, bufferSize: ArchiveReadBufferSize, leaveOpen: true);
            return await ContainsArchiveAidAsync(reader, aid, cancellationToken);
        }
        finally
        {
            fileLock.Release();
        }
    }

    internal static async Task<bool> ContainsArchiveAidAsync(TextReader reader, string aid, CancellationToken cancellationToken)
    {
        if (aid.Contains('|')) return false;

        string entry = $"|{aid}|";
        int overlap = entry.Length - 1;
        var buffer = ArrayPool<char>.Shared.Rent(ArchiveReadBufferSize + overlap + 1);
        // 归档开头和结尾也作为条目边界。
        buffer[0] = '|';
        int retained = 1;
        try
        {
            int read;
            while ((read = await reader.ReadAsync(buffer.AsMemory(retained, ArchiveReadBufferSize), cancellationToken)) > 0)
            {
                int length = retained + read;
                var chunk = buffer.AsSpan(0, length);
                if (chunk.IndexOf(entry.AsSpan()) >= 0) return true;

                // 保留可能跨越下一次读取的条目前缀。
                retained = Math.Min(length, overlap);
                chunk[^retained..].CopyTo(buffer);
            }

            buffer[retained] = '|';
            return buffer.AsSpan(0, retained + 1).IndexOf(entry.AsSpan()) >= 0;
        }
        finally
        {
            ArrayPool<char>.Shared.Return(buffer);
        }
    }
}
