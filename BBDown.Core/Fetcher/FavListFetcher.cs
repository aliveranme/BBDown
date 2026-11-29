using BBDown.Core.Entity;
using BBDown.Core.Util;
using System.Text.Json;
using static BBDown.Core.Entity.Entity;


namespace BBDown.Core.Fetcher;

/// <summary>
/// 收藏夹解析
/// https://space.bilibili.com/3/favlist
///
/// </summary>
public class FavListFetcher : IFetcher, IAidLister
{
    private const int PageSize = 20;
    private readonly IApiTransport _transport;

    public FavListFetcher() : this(HttpApiTransport.Instance) { }

    internal FavListFetcher(IApiTransport transport) => _transport = transport;

    public async Task<VInfo> FetchAsync(string id, CancellationToken cancellationToken = default)
    {
        int index = 1;
        List<Page> pagesInfo = new();
        // 翻页去重集合：Contains 是 O(n)，翻页几十页时 O(n²) 拖慢解析；Page 已实现
        // Equals/GetHashCode（按 aid+cid+epid），HashSet 去重与 Contains 语义一致。
        HashSet<Page> seenPages = new();

        var failures = new List<string>();

        async Task ProcessPageAsync(JsonElement pageData)
        {
            foreach (var m in AvailableItems(pageData))
            {
                var pageCount = m.GetInt32Safe("page");
                if (pageCount > 1)
                {
                    try
                    {
                        var tmpInfo = await new NormalInfoFetcher(_transport).FetchAsync(m.GetValueAsStringSafe("id"), cancellationToken);
                        foreach (var item in tmpInfo.PagesInfo)
                        {
                            Page p = new(index++, item)
                            {
                                title = m.GetValueAsStringSafe("title") + $"_P{item.index}_{item.title}",
                                cover = tmpInfo.Pic,
                                desc = m.GetValueAsStringSafe("intro")
                            };
                            // 翻页边界条目重复出现时 index 已自增：命中重复需回退一位，
                            // 否则 Page.index 出现空洞（与 MediaListFetcher/SeriesListFetcher 一致）
                            if (!seenPages.Add(p))
                            {
                                index--;
                                continue;
                            }
                            pagesInfo.Add(p);
                        }
                    }
                    // 单个多P稿件失效（删除/私密/风控）不应中断整个收藏夹解析，
                    // 但真正的用户取消必须向上传播中止整个流程——否则取消被吞成
                    // "某个稿件解析失败"，批量下载会在取消信号下继续空转。
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    // TimeoutException（RF-49）：E1 修复后重试耗尽的超时统一抛它，
                    // 单稿件超时按"记 failures 跳过"降级，不中止整收藏夹解析。
                    catch (Exception ex) when (ex is HttpRequestException or JsonException or KeyNotFoundException
                                                  or InvalidOperationException or TaskCanceledException or TimeoutException)
                    {
                        // id/title 是服务器原文（可含 CRLF/ANSI）：与 RF-54/RF-70 同族过
                        // SanitizeServerText 后再记入失败列表（下方 LogWarn 会原样落日志）。
                        failures.Add($"aid={JsonElementExtensions.SanitizeServerText(m.GetValueAsStringSafe("id"))} ({JsonElementExtensions.SanitizeServerText(m.GetValueAsStringSafe("title"))}): {ex.Message}");
                    }
                }
                else
                {
                    var ugcElem = m.TryGetPropertySafe("ugc");
                    var upperElem = m.TryGetPropertySafe("upper");
                    Page p = new()
                    {
                        index = index++,
                        aid = m.GetValueAsStringSafe("id"),
                        cid = ugcElem?.GetValueAsStringSafe("first_cid") ?? "",
                        epid = "",
                        title = m.GetValueAsStringSafe("title"), //epid
                        dur = m.GetInt32Safe("duration"),
                        res = "",
                        pubTime = m.GetInt64Safe("pubtime"),
                        cover = m.GetValueAsStringSafe("cover"),
                        desc = m.GetValueAsStringSafe("intro"),
                        ownerName = upperElem?.GetValueAsStringSafe("name") ?? "",
                        ownerMid = upperElem?.GetValueAsStringSafe("mid") ?? "",
                    };
                    if (!seenPages.Add(p)) { index--; continue; }
                    pagesInfo.Add(p);
                }
            }
        }

        var (title, intro, pubTime) = await VisitFolderPagesAsync(id, ProcessPageAsync, cancellationToken);

        if (failures.Count > 0)
        {
            Logger.LogWarn($"收藏夹中有 {failures.Count} 个稿件无法解析，已跳过：");
            foreach (var f in failures.Take(10)) Logger.LogWarn("  " + f, time: false);
            if (failures.Count > 10) Logger.LogWarn($"  ...另有 {failures.Count - 10} 个", time: false);
        }

        var info = new VInfo
        {
            Title = title.Trim(),
            Desc = intro.Trim(),
            Pic = "",
            PubTime = pubTime,
            PagesInfo = pagesInfo,
            IsBangumi = false
        };

        return info;
    }

    public async Task<List<string>> ListNewAidsAsync(
        string id, IReadOnlySet<string> known, bool fullScan, CancellationToken cancellationToken = default)
    {
        // 收藏夹可重新排序，每次扫描都翻到末页，已下载的一页仍可能排在新稿件之前。
        var aids = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        await VisitFolderPagesAsync(id, pageData =>
        {
            foreach (var item in AvailableItems(pageData))
            {
                string aid = item.GetValueAsStringSafe("id");
                if (string.IsNullOrEmpty(aid)) continue;
                // 与完整解析构造 Page 时使用的 aid 规范化一致，兼容已有订阅历史。
                aid = PathUtil.SanitizePathSegment(aid);
                if (!known.Contains(aid) && seen.Add(aid)) aids.Add(aid);
            }
            return Task.CompletedTask;
        }, cancellationToken);
        return aids;
    }

    private async Task<(string Title, string Intro, long PubTime)> VisitFolderPagesAsync(
        string id, Func<JsonElement, Task> visitPage, CancellationToken cancellationToken)
    {
        // UrlResolver 产出的形式是 favId:{fid}:{mid}。
        var parts = id[6..].Split(':', 2);
        var favId = parts[0];
        var mid = parts.Length > 1 ? parts[1] : throw new ArgumentException("收藏夹ID格式错误，期望 favId:收藏夹ID:用户ID");
        if (favId == "")
        {
            var api = $"https://api.bilibili.com/x/v3/fav/folder/created/list-all?up_mid={mid}";
            using var favDoc = JsonDocument.Parse(await _transport.GetStringAsync(api, cancellationToken));
            FetcherJson.ThrowIfApiError(favDoc.RootElement, "获取默认收藏夹失败");
            if (!favDoc.RootElement.TryGetProperty("data", out var favData) || favData.ValueKind != JsonValueKind.Object)
                throw new InvalidOperationException("获取默认收藏夹失败: 响应缺少 data 节点");
            var firstFav = favData.EnumerateArraySafe("list").FirstOrDefault();
            if (firstFav.ValueKind == JsonValueKind.Undefined)
                throw new InvalidOperationException("该用户没有创建收藏夹");
            favId = firstFav.GetValueAsStringSafe("id");
        }

        string ResourceUrl(int page) =>
            $"https://api.bilibili.com/x/v3/fav/resource/list?media_id={favId}&pn={page}&ps={PageSize}&order=mtime&type=2&tid=0&platform=web";

        using var firstDocument = JsonDocument.Parse(await _transport.GetStringAsync(ResourceUrl(1), cancellationToken));
        FetcherJson.ThrowIfApiError(firstDocument.RootElement, "获取收藏夹失败");
        if (!firstDocument.RootElement.TryGetProperty("data", out var firstData) || firstData.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("获取收藏夹失败: 响应缺少 data 节点");
        var info = firstData.GetPropertySafe("info");
        int totalPage = (int)Math.Ceiling((double)info.GetInt32Safe("media_count") / PageSize);
        var metadata = (info.GetValueAsStringSafe("title"), info.GetValueAsStringSafe("intro"), info.GetInt64Safe("ctime"));

        // 逐页等待回调完成后再释放 JsonDocument。
        await visitPage(firstData);
        for (int page = 2; page <= totalPage; page++)
        {
            using var document = JsonDocument.Parse(await _transport.GetStringAsync(ResourceUrl(page), cancellationToken));
            FetcherJson.ThrowIfApiError(document.RootElement, $"获取收藏夹第 {page} 页失败");
            if (!document.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
                throw new InvalidOperationException($"获取收藏夹第 {page} 页失败: 响应数据为空");
            // 空页意味着接口声明的页数可能与实际不符，停止后续翻页。
            if (!data.EnumerateArraySafe("medias").Any())
            {
                Logger.LogWarn($"收藏夹第 {page} 页无任何稿件，提前结束翻页（media_count 可能与实际不符）");
                break;
            }
            await visitPage(data);
        }
        return metadata;
    }

    private static IEnumerable<JsonElement> AvailableItems(JsonElement pageData)
        => pageData.EnumerateArraySafe("medias").Where(item => item.GetInt32Safe("attr") == 0);
}
