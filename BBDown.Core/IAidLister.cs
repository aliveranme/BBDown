namespace BBDown.Core;

/// <summary>
/// 轻量条目枚举：只列出条目对应的视频 aid，**不展开分P详情**。
///
/// sub check 的增量扫描只关心"有哪些 aid、哪些还没下载过"；走
/// <see cref="IFetcher.FetchAsync"/> 会为每个投稿再发一次详情请求
/// （<see cref="Fetcher.SpaceVideoFetcher"/>：投稿数量级请求 + 120ms 间隔，
/// 单订阅就要十秒以上，大 UP 主是分钟级且显著加重风控），
/// 而每个新 aid 的下载（DoWorkAsync → av{aid}）本来就会各自重新解析一次。
///
/// <see cref="Fetcher.SpaceVideoFetcher"/> 可在整页命中历史时结束 <c>mid:</c> 增量扫描。
/// <see cref="Fetcher.FavListFetcher"/> 扫描收藏夹的所有列表页，因为收藏夹顺序可以变动。
/// </summary>
public interface IAidLister
{
    /// <summary>
    /// 按列表顺序列出尚未下载过的 aid。
    /// </summary>
    /// <param name="id">目标标识，如 <c>mid:163637592</c>。</param>
    /// <param name="known">已成功下载过的 aid 集合（订阅历史）。</param>
    /// <param name="fullScan">true = 不做提前结束，翻完所有页（CLI: <c>sub check --full-scan</c>）。</param>
    Task<List<string>> ListNewAidsAsync(string id, IReadOnlySet<string> known, bool fullScan, CancellationToken cancellationToken = default);
}
