# 常见问题与故障排查 (FAQ & Troubleshooting)

> 本文档汇总了使用 BBDown 过程中最常见的异常报错、成因分析、解决方案与排障技巧。

---

## 1. 混流与外部依赖问题

### Q1: 提示 `找不到可执行的ffmpeg文件` 或 `ffmpeg/mp4box 未找到`？
- **故障成因**：BBDown 采用音视频分离下载，需要外部混流程序（FFmpeg 或 MP4Box）合并为最终 MP4 容器。
- **解决方案**：
  1. 下载 [FFmpeg](https://ffmpeg.org/download.html)（Windows 推荐 Gyan Builds）。
  2. 将 `ffmpeg.exe` 放置在与 `BBDown.exe` 相同的目录下，或将其所在目录加入系统环境变量 `PATH`。
  3. 亦可在运行时显式传入 `--ffmpeg-path "/path/to/ffmpeg"`。

### Q2: 杜比视界 (Dolby Vision) 混流后画面发绿、偏色或播放黑屏？
- **故障成因**：旧版本 FFmpeg（< 5.0）对杜比视界 Profile 8 / Profile 5 元数据的容器封装支持不完整。
- **解决方案**：
  1. 升级 FFmpeg 至 **5.0 或更高版本**。
  2. 或者改用 MP4Box 混流：安装 MP4Box 并追加 `--use-mp4box` 参数。

---

## 2. 跨平台与运行时环境

### Q3: Linux / macOS 下执行 `login` 报错 `The type initializer for 'Gdip' threw an exception`？
- **故障成因**：二维码控制台渲染依赖底层 GDI+ 图像图形库，非 Windows 系统默认缺少 `libgdiplus`。
- **解决方案**：
  - **Debian / Ubuntu**: `sudo apt-get install -y libgdiplus`
  - **CentOS / RHEL**: `sudo yum install -y libgdiplus`
  - **macOS**: `brew install mono-libgdiplus`
  - *免安装替代方案*：在 Windows 本地登录生成 `BBDown.data` 后复制到服务器使用，或通过 `-c "SESSDATA=..."` 手动传参。

---

## 3. 画质、权限与账号问题

### Q4: 为什么下载的视频最高只有 480P / 720P，无法下载 1080P60 / 4K / 8K？
- **故障成因**：B 站对未登录游客限制了清晰度；部分 1080P+ 及高帧率画质仅对大会员开放。
- **解决方案**：
  - 执行 `BBDown login`（或 `BBDown logintv`）扫码登录拥有大会员权限的账号。
  - 确认登录成功后再次执行下载即可获取对应高画质。

### Q5: 提示 `[警告] 充电专属视频，接口只返回了试看片段` 并主动退出？
- **故障成因**：目标视频为 UP 主充电专属视频，但当前登录账号未为该 UP 充电。
- **解决方案**：
  - 登录已为该 UP 充电的账号后重新下载。
  - 若确实需要保存前几分钟试看内容，追加 `--allow-preview` 参数。

### Q6: 解析 UP 主空间全部投稿时非常缓慢？
- **故障成因**：B 站空间列表接口仅返回稿件元数据，BBDown 需为每个稿件单独请求详情以展开多分 P 结构。
- **优化建议**：
  - 配合 `-p 1-20` 先分批解析下载。
  - 配合 `--save-archives-to-file` 记录已完成历史，防止重复解析。

### Q7: 解析番剧、课程或收藏夹时显示 B 站 API `code` / `message` 错误？
- **故障成因**：B 站接口返回了账号、区域、内容权限或风控错误；错误码不代表可用的空播放信息。
- **解决方案**：先阅读错误消息并确认当前账号有权访问内容；需要登录时运行 `BBDown login`，遇到临时风控时稍后重试。
- **`v_voucher` 人机验证**：若错误信息为 `接口触发B站风控人机验证：playurl 返回 v_voucher 凭据`，说明 B 站对该播放请求要求人机验证（常见于短时间高频请求）。BBDown 会自动退避重试（默认 3 次）；持续出现时请稍后重试，或在浏览器打开对应视频完成人机验证后再运行。INTL 接口分两轮请求，若仅后一轮被风控，已解析到的轨道会保留并继续下载（日志中有 Warn 记录），不会整页失败。

### Q8: 提示 `存在播放限制，接口返回不可播放`，但我账号有大会员，网页也能正常播放？
- BBDown 优先处理非空的 `limit_play_reason`（如 `AREA_LIMIT`、`PAY_LIMIT`、`VIP_LIMIT`、`TIME_LOCK`）。若同时返回试看或不可播状态，控制台仍会提示播放范围。限制原因为空时，按下表处理 `play_detail`。`play_detail` 缺失或为空时，读取 `result.play_video_type` 的 `whole`、`preview` 或 `none`，包括没有 `play_check` 的响应。

  | `play_detail` | 含义 | BBDown 行为 |
  | --- | --- | --- |
  | `PLAY_WHOLE` | 整片可播（正常响应） | 放行，继续解析下载 |
  | `PLAY_PREVIEW` | 只下发试看片段 | 控制台 Warn 提示后抛出"仅提供试看片段"并中止 |
  | `PLAY_NONE` | 对当前账号完全不可播放 | 控制台 Warn 提示后抛出"完全不可播放"并中止 |

- **解决方案**：
  - 如果限制原因为空且 `play_detail=PLAY_WHOLE` 仍报错，请升级到 1.7.10 或更新版本。
  - `PLAY_PREVIEW`：说明这份响应只给了试看片段。Web 模式用 `BBDown login` 确认登录态，TV 模式用 `BBDown logintv` 登录，再检查会员权限。
  - `PLAY_NONE`：常见于未登录、内容已下架或受地区限制；换有权限的账号后重试。

---

## 4. 下载速度与网络连接

### Q9: 下载速度慢、频繁断流或卡在 99%？
- **优化技巧**：
  1. **开启强制 HTTP**：追加 `--force-http`（部分运营商 CDN 对 HTTP 流限速策略更宽松）。
  2. **调整分片大小**：修改分片大小 `--thread-segment-size 10` 或 `--thread-segment-size 30`。
  3. **使用 TV 接口**：追加 `-t`（TV 接口采用不同的 CDN 调度策略）。
  4. **改用 aria2c**：安装 aria2 并追加 `--use-aria2c`。
  5. **更换 UPOS 调度服务器**：通过 `--upos-host` 指定更优的骨干 CDN 节点。

### Q10: 修改分片大小后为什么重新下载？aria2c 的文件长度已到 100% 为什么还要恢复？

- 多线程分片的起点随 `--thread-segment-size` 变化。BBDown 会在续传清单中记录实际分片大小；旧布局或缺少布局信息的旧版清单不能证明分片偏移正确，因此会重新下载该轨道分片。布局一致时仍从已下载前缀续传，单线程和 aria2c 不受该布局字段影响。
- aria2c 可以提前分配整份文件的空间，磁盘上的长度不代表所有块已经收到。只要 `.aria2` 控制文件还在，BBDown 就会保留它并调用 aria2c 恢复；不要为了让长度检查通过而删除控制文件。
- 多线程下载中某一分片失败后，其余在途分片会取消并释放资源，错误仍报告导致本次下载失败的原因。

### Q11: APP 接口提示 `grpc-status` 错误，或 DRM 解密时原文件被保留？

- gRPC 的业务状态独立于 HTTP 状态，HTTP 200 仍可能代表权限拒绝或服务端错误。BBDown 会报告响应头或尾部中的 `grpc-status`；例如 7 表示权限拒绝，应检查当前账号、播放权限和接口状态。
- DRM 输出先写入本次唯一临时文件，验证成功后才替换原媒体。解密器失败、超时、取消、无有效输出或文件被占用时任务会报失败；原文件保留，本次临时输出被清理。请关闭占用文件的程序、确认密钥/工具配置后重试。

### Q12: 下载报 403 或 404 或提示替换后的服务器下载失败？

- **原因**：`--force-replace-host` 默认开启，BBDown 会把下载地址换到备用镜像 `upos-sz-mirrorcoso1.bilivideo.com`（指定 `--upos-host` 时换到该主机）。镜像覆盖不全：热门新视频通常可用，部分旧稿件和大会员影片会返回 404；有的镜像会 302 到 PCDN 主机，BBDown 出于凭据安全不跟随媒体重定向。
- **当前行为**：替换后的服务器在探测或下载阶段返回 HTTP 错误、未跟随的跳转，或发生连接、响应读取故障时，BBDown 会提示并用原始地址重试一次。使用 `--use-aria2c` 时，aria2c 报告的网络及远端错误也会触发回退。
- **海外网络**：部分稿件的原始地址为 `upos-hz-mirrorakam.akamaized.net`。该源可能只接受闭区间 Range，1.7.11 及更早版本在回退或直连时可能遇到 `403, Forbidden`。新版支持闭区间探测和下载。单线程的闭区间响应如果缺少资源总长，会改用开放区间验证文件完整性。
- **仍然失败**：用 `--upos-host` 换一个镜像，例如 `upos-sz-mirrorali.bilivideo.com`；或加 `--force-replace-host false` 直接使用原始地址。

---

## 5. 如何获取详细调试日志以反馈 Issue？

遇到未知异常或解析错误时，可在命令末尾追加 `--debug` 参数：

```bash
BBDown --debug "<URL>"
```

控制台将输出包含完整 HTTP 请求头、响应载荷及异常调用栈的调试日志。在 [GitHub Issues](https://github.com/aliveranme/BBDown/issues) 提交反馈时附上该日志将极大提高问题定位效率。

---

### 🧭 快速跳转

| 上一篇 | 目录导航 | 下一篇 |
| :--- | :---: | ---: |
| ⬅️ [开发者指南与编译构建](Developer-Guide) | 📑 [返回目录](Home) | [知识库首页](Home) ➡️ |
