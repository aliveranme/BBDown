using System.Buffers.Binary;
using BBDown.Core.Protobuf;
using Google.Protobuf;
using System.Globalization;

namespace BBDown.Core.Util;

/// <summary>通过 DmSegMobile 按播放时间分段获取弹幕，复用 DmView 的传输和重试策略。</summary>
public static class DanmakuFetcher
{
    /// <summary>每段覆盖的时长（秒），与 B 站播放器/移动端一致。</summary>
    private const int SegmentSeconds = 360;

    private const int MaxConcurrency = 4;

    /// <summary>Page.dur 为 0（互动视频、国际版番剧）时的段数上限：100 段 = 10 小时。</summary>
    private const int MaxUnknownSegments = 100;

    private const string DmSegMobileUrl = "https://app.biliapi.net/bilibili.community.service.dm.v1.DM/DmSegMobile";

    public static Task<DanmakuUtil.DanmakuItem[]> FetchFullAsync(string aid, string cid, int durSeconds, CancellationToken token)
        => FetchFullAsync(HttpApiTransport.Instance, aid, cid, durSeconds, token);

    internal static async Task<DanmakuUtil.DanmakuItem[]> FetchFullAsync(
        IApiTransport transport, string aid, string cid, int durSeconds, CancellationToken token)
    {
        if (!long.TryParse(cid, NumberStyles.None, CultureInfo.InvariantCulture, out long oid) || oid <= 0)
            throw new InvalidOperationException("cid 无效，无法请求分段弹幕");
        long pid = long.TryParse(aid, NumberStyles.None, CultureInfo.InvariantCulture, out long parsedAid) ? parsedAid : 0;

        int segments = durSeconds > 0 ? 1 + (durSeconds - 1) / SegmentSeconds : MaxUnknownSegments;
        var items = new List<DanmakuUtil.DanmakuItem>();
        for (int start = 1; start <= segments; start += MaxConcurrency)
        {
            token.ThrowIfCancellationRequested();
            var batch = Enumerable.Range(start, Math.Min(MaxConcurrency, segments - start + 1))
                .Select(index => FetchSegmentAsync(transport, pid, oid, index, token))
                .ToArray();

            // WhenAll 保留请求顺序。已知时长时，前面的整批空段也不能说明后面没有弹幕。
            var replies = await Task.WhenAll(batch);
            token.ThrowIfCancellationRequested();
            if (durSeconds <= 0 && replies.All(reply => reply.Elems.Count == 0)) break;
            foreach (var reply in replies)
            {
                foreach (var elem in reply.Elems)
                    items.Add(ToItem(elem));
            }
        }
        return items.ToArray();
    }

    private static async Task<DmSegMobileReply> FetchSegmentAsync(
        IApiTransport transport, long pid, long oid, int index, CancellationToken token)
    {
        var request = new DmSegMobileReq { Oid = oid, Type = 1, SegmentIndex = index };
        if (pid > 0) request.Pid = pid;

        byte[] payload = AppHelper.PackMessage(request.ToByteArray());
        byte[] body = await transport.PostAsync(DmSegMobileUrl, payload, headers: null, token: token);
        // 单次请求应返回一帧。长度不符时不能把截断的响应解析为空段。
        if (body.Length < 5 || BinaryPrimitives.ReadInt32BigEndian(body.AsSpan(1)) != body.Length - 5)
            throw new InvalidDataException($"第 {index} 段弹幕的 gRPC 帧长度不正确");

        // PackMessage 对空 protobuf 也可能只写压缩标志和零长度，不影响其他接口的严格校验。
        if (body.Length == 5 && body[0] == 1)
            return new DmSegMobileReply();

        return DmSegMobileReply.Parser.ParseFrom(AppHelper.ReadMessage(body));
    }

    /// <summary>
    /// 转成与弹幕 XML 同构的 p 属性：进度,模式,字号,颜色,ctime,弹幕池,midHash,rowID。
    /// progress 是毫秒而 XML 是秒，必须用不变文化格式化小数点——DanmakuItem 按 InvariantCulture 反向解析。
    /// </summary>
    private static DanmakuUtil.DanmakuItem ToItem(DanmakuElem elem)
    {
        string[] attrs =
        [
            (elem.Progress / 1000.0).ToString("0.###", CultureInfo.InvariantCulture),
            elem.Mode.ToString(CultureInfo.InvariantCulture),
            elem.Fontsize.ToString(CultureInfo.InvariantCulture),
            elem.Color.ToString(CultureInfo.InvariantCulture),
            elem.Ctime.ToString(CultureInfo.InvariantCulture),
            elem.Pool.ToString(CultureInfo.InvariantCulture),
            elem.MidHash,
            string.IsNullOrEmpty(elem.IdStr) && elem.HasId ? elem.Id.ToString(CultureInfo.InvariantCulture) : elem.IdStr,
        ];
        return new DanmakuUtil.DanmakuItem(attrs, elem.Content);
    }
}
