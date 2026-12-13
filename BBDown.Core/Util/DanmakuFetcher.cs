using BBDown.Core.Protobuf;
using Google.Protobuf;
using System.Globalization;

namespace BBDown.Core.Util;

/// <summary>
/// 完整版弹幕：逐段拉取播放器实际使用的 DmSegMobile 分段接口。
/// 采样版 https://comment.bilibili.com/{cid}.xml 只返回热门弹幕，完整数据必须按段全部拉齐再合并。
/// 与 SubUtil 的 DmView 调用同一套帧封装与传输层，重试、代理、--insecure、UA 全部继承。
/// </summary>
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
        if (!long.TryParse(cid, NumberStyles.None, CultureInfo.InvariantCulture, out long oid))
            throw new InvalidOperationException($"cid 非数字，无法请求分段弹幕: {cid}");
        long pid = long.TryParse(aid, NumberStyles.None, CultureInfo.InvariantCulture, out long parsedAid) ? parsedAid : 0;

        int segments = durSeconds > 0 ? (durSeconds + SegmentSeconds - 1) / SegmentSeconds : MaxUnknownSegments;
        var elems = new List<DanmakuElem>();
        for (int start = 1; start <= segments; start += MaxConcurrency)
        {
            // 批内并发：单次 Future.wait 等价物。超出末尾的段返回空 elems，据此收敛。
            var batch = Enumerable.Range(start, Math.Min(MaxConcurrency, segments - start + 1))
                .Select(index => FetchSegmentAsync(transport, pid, oid, index, token))
                .ToArray();

            bool anyContent = false;
            foreach (var reply in await Task.WhenAll(batch))
            {
                if (reply.Elems.Count == 0) continue;
                anyContent = true;
                elems.AddRange(reply.Elems);
            }
            if (!anyContent) break;
        }

        return elems.Select(ToItem).ToArray();
    }

    private static async Task<DmSegMobileReply> FetchSegmentAsync(
        IApiTransport transport, long pid, long oid, int index, CancellationToken token)
    {
        var request = new DmSegMobileReq { Oid = oid, Type = 1, SegmentIndex = index };
        if (pid > 0) request.Pid = pid;

        byte[] payload = AppHelper.PackMessage(request.ToByteArray());
        byte[] body = await transport.PostAsync(DmSegMobileUrl, payload, headers: null, token: token);
        // 空 protobuf（0 字节）被 gzip 后仍是非空帧；但服务端对越界段可能直接回 0 载荷帧，
        // 而 AppHelper.ReadMessage 把"gzip 帧解压后为空"判为畸形数据。越过末尾的段本就是空，
        // 在这里归一为空回复，让分段循环按"无内容"收敛，而不是把正常终局抛成异常。
        if (body.Length == 5 && System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(body.AsSpan(1, 4)) == 0)
            return new DmSegMobileReply();

        return new MessageParser<DmSegMobileReply>(() => new DmSegMobileReply()).ParseFrom(AppHelper.ReadMessage(body));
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
            elem.IdStr,
        ];
        return new DanmakuUtil.DanmakuItem(attrs, elem.Content);
    }
}
