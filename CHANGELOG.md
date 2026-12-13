# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

---

## [3.9.1] - 2026-12-13

### 优化

- `RemoteSizeService`：抽出 `CreateHeadRequest` / `CreateRangedGetRequest` 两个请求工厂，替换 4 处重复构造；合并 `SizeCacheKey` 与 `UrlForLog` 的地址截取逻辑；用 `FailureMemo<TKey>` 统一「按条目」与「按最终 URL」两套失败冷却；用 `PruneCache` 统一两层缓存的裁剪流程；用 `TryStageSize` 合并同步与后台持久化的「暂存旧值 → 写库 → 失败回滚」。
- `ProbeService`：`StartProbe` 与 `StartClearStreamInfo` 合并为同一启动路径 `StartBackground`，两处相同的任务收尾合并为 `FinishRun`，任务登记合并为 `TrackTask`；会话判定合并为 `AnySessionPlaying`（保留「零会话时不跳过探测」的原有语义）；`ComputeSummary` 由三次遍历改为单次遍历，不再为统计反复读取 `.strm` 文件。
- `PrunePlaybackProbeAttempts` 超限时一次性裁剪到 7/8，修掉高频播放场景下记录表的缓慢增长。
- `MediaSourceInterceptor` / `PlaybackStateInterceptor` 的后台探测调度统一走 `ProbeService.ScheduleFromScope`；同一次取源只计算一次 `HasStreamInfo` 与 `IsProbeUnsupported`，减少一轮 `.strm` 文件读取。
- 删除未使用的 `LiveTvDirectPlay.IsEligibleSource`；`PluginConfiguration` 补齐默认值常量（`DefaultEnableAutoProbe`、`MaxConcurrentProbes = MinConcurrentProbes`）。

### 安全

- 修复 7 处 `Plugin.Instance?.Configuration.X` 的空引用缺口：`?.` 只保护了 `Instance`，`Configuration` 为空时会直接抛异常。
- 远端重定向逐跳校验 scheme，非 `http(s)` 立即中止并记录原因；`LookupAsync` 增加同样的 scheme 前置校验，不再依赖 `HttpClient` 抛异常兜底。
- `StreamTargetPolicy` 补上 IPv4-compatible IPv6（`::a.b.c.d`）的内嵌地址提取；`AllowPrivateNetworkTargets = false` 时不再放行 `::127.0.0.1` 这类写法。
- 远端 URL 增加 8192 字符上限，`.strm` 首行读取、`Location` 归一化与错误响应回显三处同时生效，避免被投毒的 `.strm` 撑大响应头、内存或日志。
- `LogSafe` 增加 `U+2028` / `U+2029`、零宽字符与双向控制符过滤，堵住日志行伪造与视觉欺骗。
- `.strm` 缓存键按平台选择大小写策略：Windows 维持忽略大小写，其他平台改为序数比较，Linux 上不再串用 `A.strm` 与 `a.strm` 的远端地址。
- `WarnIfStreamInfoMissing` 补充 `sources` 判空，与同文件其他调用点保持一致。
- 检测到代理环境变量且未允许私网目标时，启动日志新增一条告警：出站经代理会绕过连接期地址过滤，私网防护仅剩请求前 DNS 校验。
- `ProbeService.Dispose` 幂等化，避免同一实例被两个 descriptor 重复释放。

### 变更

- 移除全部源码注释（`.cs` / `.js` / `.html`）；`csproj`、`build.yaml` 与 CI 配置中的说明性注释保留。

### 验证

- `dotnet build` 通过（0 警告 0 错误）；`node --check` 通过配置页脚本语法校验。
- 新增 `LogSafeTests`，并为 `StreamTargetPolicyTests`、`RemoteSizeHttpTests`、`StrmDirectRedirectTests`、`StrmItemTests` 各补充一至两组安全回归用例。

---

## [3.9.0] - 2026-12-13

### 新增

- STRM 302 直连：通过 MVC 全局 `IAsyncActionFilter` 拦截 `/Videos|Audio/{itemId}/stream[.{container}]` 的 `static=true` 请求，直接返回 302 到 `.strm` 内的远端 URL，媒体字节不再经过 Jellyfin 中转。
  - 仅处理 `.strm` 且 `static=true` 的 GET；转码、remux、内嵌字幕抽取、黑名单客户端与非 `.strm` 条目全部回退原生链路。
  - 过滤器继承取流 action 的授权元数据；Jellyfin 12.x 的 `/Videos|Audio/{id}/stream` 本身没有 `[Authorize]`，因此默认不增加认证层，也不新增端点、不重签远端 URL。
  - 可选跟随远端 3xx：HEAD（失败再 Range GET 0-1）解析最终地址，3 秒超时、5 分钟缓存、2 分钟失败冷却，失败回退原始 URL。
  - 新增库路径前缀白名单与「Location 专用」URL 重写，解决 `alist:5244` 等仅服务端可达的地址。
  - 新增 `RequireRange` 选项：远端不声明 `Accept-Ranges: bytes` 时回退服务端中转。
- 新增配置项：`EnableStrmDirectRedirect`、`StrmDirectRedirectClientBlacklist`、`StrmDirectRedirectFollow302`、`StrmDirectRedirectTimeoutSeconds`、`StrmDirectRedirectLibraryPrefixes`、`StrmDirectRedirectUrlRewrites`、`StrmDirectRedirectIncludeAudio`、`StrmDirectRedirectIncludeManifest`、`StrmDirectRedirectRequireRange`。
- 新增 `StrmDirectRedirectTests`，并为 `RemoteSizeHttpTests` 增加最终地址解析、逐跳 SSRF、重定向上限、Range 回退与缓存用例。

### 注意

- `.strm` 内容必须保持远端原始 URL，不能写成 Jellyfin 的跳转地址；过滤器会拒绝指向本服务 `/FastStrm` 的地址，避免服务端自循环中转。
- 远端签名若绑定服务器 IP 或 UA，客户端直连仍可能失败；`Follow302` 只解析跳转，不重签。
- Jellyfin 12.x 的 `/Videos|Audio/{id}/stream` 本身没有 `[Authorize]`，302 继承同样的可达性；不要把长期有效或可重放的远端签名当作访问控制。
- 远端不支持 Range 时拖动进度会失败，可开启 `RequireRange` 自动回退。
- 默认黑名单包含 `Jellyfin Web`；Web 端标准 DirectPlay 本来就使用 `MediaSourceInfo.Path`，其兜底路径继续留在服务端。

---

## [3.8.0] - 2026-12-13

### 新增

- Live TV 直连播放：对 `LiveTvChannel` 的媒体源清掉 `RequiresOpening` / `RequiresClosing` / `RequiresLooping` / `OpenToken` 并置 `SupportsDirectPlay = true`，`PlaybackInfo` 不再开流、不再合成转码地址，客户端直接拉取 tuner 里的上游 `http(s)` 地址。
  - 挂在已有的 `IMediaSourceManager.GetPlaybackMediaSources` 装饰点上，不引入 IL 补丁，也不新增端点或中间件。
  - 默认关闭；关闭时 Live TV 取源与原版逐字段一致。
  - 新增 `EnableLiveTvDirectPlay`、`LiveTvDirectPlayClientBlacklist`、`LiveTvDirectPlayIncludeManifest`、`LiveTvDirectPlayWebCompat` 四项配置。
- 客户端黑名单按 `X-Emby-Client` 子串匹配（大小写不敏感，逗号/分号/换行分隔），用于排除不支持直连的播放器。
- 浏览器兼容分支：`Jellyfin Web` 走独立处理（`IsRemote = false` + `Container = "hls"`），在 Jellyfin 的 `StreamBuilder` 里会命中 manifest 容器从而拒绝直放，浏览器继续使用服务端 HLS 链路，不会拿到放不了的地址。

### 变更

- `.m3u8` / `.m3u` / `.mpd` 频道默认不直连，需显式打开 `LiveTvDirectPlayIncludeManifest`；容器已是 `hls`/`applehttp`/`dash` 的源一律跳过（内核强制不直放）。

### 注意

- 直连后服务端不再 `OpenLiveStream`：`TunerCount` 并发上限、活动流计数与带宽统计都不再覆盖这些客户端，tuner 配置的 UA/Referer 也不会透传。
- 非 Live TV 且非 `.strm` 的条目仍是 100% 透传，`.strm` 秒开逻辑未改动。

### 验证

- `dotnet build` 通过（0 警告 0 错误）；新增 `LiveTvDirectPlayTests` 覆盖字段改写、manifest 门控、容器拦截、loopback/非 http 拒绝、黑名单匹配与 web 分支。

---

## [3.7.3] - 2026-12-03

### 新增

- 配置页新增三项节奏控制：单文件探测间隔（`ProbeIntervalMs`）、批次冷却数量（`ProbeBatchSize`）、批次冷却时长（`ProbeBatchPauseSeconds`），用于给批量探测与入库自动探测降速，避免 115 等网盘按频率风控。
- 三项默认均为 0（不限制），旧配置缺字段自动取 0，升级后行为不变。

### 优化

- 起跑改为「预约时刻」调度：间隔只约束起跑时刻，不占用并发名额，`探测并发数` 仍然生效。
- 冷却只作用于批量探测与入库自动探测；起播后补探测与起播大小兜底不参与节流，起播延迟不受影响。
- 批次计数在每次启动探测时重置，上一批次的冷却不会拖住新任务。

### 修复

- `/FastStrm/Probe/Status` 改为在同一把锁内读取状态，进度不再出现 Processed 大于 Total 的瞬时值。响应字段名保持不变。
- 插件启动时输出一行 `MediaSourceInterceptor initialized wrapping <类型>`，可确认装饰器包装到的是真实实现。

---

## [3.7.2] - 2026-11-24

### 优化

- 起播不再等待远端大小查询，未命中时只下发已知大小，由后台补齐。

---

## [3.7.1] - 2026-11-22

### 修复

- 远端大小解析失败后进入 5 分钟冷却，死链与慢站不再让每次起播都重付一次取源超时。
- 播放策略按「条目 + 用户」记忆，多用户同时播放同一条目不再互相覆盖策略。
- 后台落库失败时回滚内存中的远端大小，当前进程内仍会重新尝试写入。

### 优化

- 远端大小查询改为与 inner 取源并行发起，起播延迟由「两者相加」变为「取较大者」。
- 播放路径使用独立并发闸门，全库扫描期间起播的大小查询不再排队等名额。

---

## [3.7.0] - 2026-11-21

### 新增

- 配置页新增「清除所有流信息」按钮（`POST /FastStrm/StreamInfo/Clear`，管理员权限）：清空全部 `.strm` 的流信息、时长与已补全大小，恢复为未探测状态并清空内存大小缓存；执行前警告确认，后台运行、可随时停止。

### 安全

- `AllowPrivateNetworkTargets` 默认改为 `false`，局域网媒体服务器需在配置页显式开启，已有显式配置不受影响。
- 重定向改为手动逐跳校验，堵住走代理时「公网地址 → 302 → 内网地址」的穿透。
- 目标解析失败改为 fail-closed，多 A 记录中任一非法即整体拒绝。
- 补上 `198.18.0.0/15`、`192.0.0.0/24` 两个保留网段。
- 大小查询失败的管理员 Warning 只输出失败分类，逐跳细节降到 Debug。
- 大小缓存改以去 query 的 URL 为 key，签名凭证不再长期驻留内存。

### 修复

- 取源时直接读 `.strm` 当前内容改写媒体源地址，不再依赖可能过期的 `ShortcutPath`，带签名直链首次播放即可播。
- 容器名按 URL 实际扩展名改写为 `mkv` / `mp4` / `ts` / `iso` 等，不再下发客户端不认识的 `strm`。
- `.strm` 集合缓存随条目增删失效，`_strmItems` 与时间戳合并为同一个不可变快照。
- 服务器忽略 `Range` 返回 200 时额外排除 `text/*` 与 `application/json`，避免把错误页字节数当成视频大小。
- 取源前按需解析一次远端大小（2 秒上限、缓存 6 小时），失败保留源自身原值，不再下发 `null` 让第三方播放器放弃直连。
- 兜底路径不再被 `IsAlreadyResolved` 短路，`.strm` 文本长度残留时首次播放也能下发真实大小。
- `RemoteSizeService` 释放自建的 `HttpClient`；`MediaSourceInterceptor` 恢复可空引用检查；播放进度日志改为描述实际行为。

### 优化

- 列表页按 `(path, 长度, 写入时间)` 缓存 `.strm` 解析结果 5 秒，稳态零系统调用。
- 起播不再同步写库，单次取源的文件系统调用从 3 次降到最多 1 次。
- `/FastStrm/Summary` 始终返回现有快照并在后台刷新，插件启动时预热一次。
- 探测并发直接采用配置值；`ConcurrencyGate` 改为等待队列 + 单次唤醒，消除惊群与自旋。
- 大小缓存溢出改为按最旧时间淘汰一批，不再整表清空。
- 取源详细日志从 Information 降到 Debug。

### 变更

- 新增 `RemoteSizeService.EnsureRemoteSizeAsync`，把取源大小兜底与 `ApplySizeToSources` 的展示填充分开。
- 日志统一为单句：`RemoteSizeService`、`MediaSourceInterceptor`、`PlaybackStateInterceptor`、`ProbeService` 中多分句提示改为一句话。
- `ReadRemoteUrl` 与 `StrmItem.TryReadRemoteUrl` 两份重复的首行解析合并为一处。
- Release 工作流把 `workflow_dispatch` 输入通过环境变量传入脚本，不再拼进 shell。

---

## [3.6.8] - 2026-11-21

### 修复

- 首次播放不再把 `.strm` 文本长度（约 256 字节）当成媒体大小下发：大小不可信时下发 `null`，已补全或缓存过的真实大小照常下发。

### 变更

- `ApplyCachedSizeToSources` 更名为 `ApplySizeToSources`，除应用缓存值外还会剔除不可信的 `.strm` 文件长度，静态源与取源两条路径同时生效。
- `.iso` 的 `.strm` 不再参与 ffprobe（入库、起播、手动增量/全量与官方探测全部跳过），只补远端大小，起播提示降为 Info。

---

## [3.6.7] - 2026-11-14

### 新增

- 播放取源诊断日志：每次 `PlaybackInfo` 输出一行 Info，包含该条目的第几次取源、距上次毫秒数、命中分支（`ready` / `skip-probe` / `instant-no-probe` / `official-probe`）、`allowMediaProbe`、`RunTimeTicks`、`Size`、`.strm` 文件字节数、返回的源/流数量与本次耗时，用于判断一次起播究竟触发了几次取源、每次差在哪里。仅 `.strm` 条目输出，非 `.strm` 仍完全透传且不产生日志。

### 变更

- 代码瘦身（纯内部重构，功能与行为不变）：C# 源码 6573 → 4830 行；插件本体 5122 → 3507 行（-31.5%）。
- 新增 `Common/StrmItem.cs`，统一「是否 .strm」「是否已有流信息」判定，替换 4 个文件里各自重复的私有实现。
- 新增 `Common/MarkerSet.cs`，统一「有界去重标记集」，替换播放策略解析与两个拦截器中各写一遍的「字典 + 计数器 + 满即清空」样板。
- `ConcurrencyGate.AcquireAsync` 返回可 `using` 的 `Lease`，调用点不再手写名额获取与释放。
- `LogSafe.Sanitize` 收敛控制字符中和与长度截断，原先在日志、URL、策略三处各写一份。
- 播放策略派生改用 `with` 表达式；`Snapshot`、`SummarySnapshot`、`CachedSize` 改为 record。
- 删除全部源码注释（含配置页 HTML/JS 与 CSS 注释），配置页脚本 840 → 786 行。

---

## [3.6.6] - 2026-11-13

### 修复

- 配置 `HTTP_PROXY` / `HTTPS_PROXY` 时内网地址校验失效：建连回调只看到代理地址，改为请求前解析目标再判定。
- `StreamTargetPolicy` 未识别 6to4 / NAT64 中内嵌的 IPv4 地址，NAT64 网络下 `64:ff9b::a00:5` 即 `10.0.0.5`。
- 后台探测任务收尾时按 key 删除登记项，可能误删同条目新调度的任务与取消源，改为按值移除。
- 并发上限门在配置变更时替换信号量，新旧实例同时放行，改为单计数器 + 释放广播。
- `HEAD` / `Range` 响应只按长度判定，HTML 错误页会被写成媒体大小，改为按 `Content-Type` 拒绝。
- 服务装饰包装的是第一个注册而非最后注册，与 DI 的解析规则不一致。

### 变更

- 汇总接口不再在请求线程上扫描全库：过期返回旧值 + 后台单飞刷新；`.strm` 列表缓存 5 分钟，探测开始时强制重扫。
- 入库自动探测不再在库扫描线程上读 `.strm` 文件长度，移入后台任务判定。
- 远端大小请求的并发跟随「探测并发数」（2–8）。
- 播放热路径上的 `ConcurrentDictionary.Count` 改为计数器维护；策略指纹重算间隔 1 秒改为 5 秒。

---

## [3.6.5] - 2026-11-13

### 变更

- 「加速成功」日志精简为只输出一句 `FastSTRM: 加速成功`，不再附带片名、取源耗时等附加信息；同一条目 5 秒内仍只记一次。

---

## [3.6.4] - 2026-11-13

### 变更

- 有流且远端大小已补全的 `.strm` 被拦截并直接起播时，输出一行 Info 级日志「加速成功」，带取源耗时；同一条目 5 秒内只记一次，避免一次起播刷出多条。

---

## [3.6.3] - 2026-11-13

### 变更

- 有流且远端大小已补全的 `.strm` 走独立的零探测快速路径：拦截后直接以 `allowMediaProbe = false` 取源、直连播放，不解析播放策略、不判定补探测条件，起播链路上不会发生 ffprobe，也不会对流地址多发一次请求。
- 补充分流判定的回归测试：有流且有大小、有流缺大小、无流、大小仍是 `.strm` 文本长度、短片已写对大小。
---

## [3.6.2] - 2026-11-11

### 修复

- 补全远端大小只由四个场景触发：入库自动探测、起播后补探测、手动增量探测、手动全量探测；官方探测、不探测、取源与详情页都不再补全。
- 修复部分 CDN（如光雅直链）拿不到文件总长、条目永远补不上大小的问题。
- 修复「已有流信息但缺大小」的条目在起播后补探测中被整体跳过的问题。
- 「缺少文件大小」不再把 4 KiB–1 MiB 的短片、音乐视频算作缺失。
- 写库失败时回滚内存值，避免显示已补全却不再重试。
- 补全失败改为输出可见的 Warning，便于区分「没触发」与「拿不到长度」。
- 补全失败的 Warning 直接给出源站应答了什么（状态码、超时、异常）以及请求是否走代理，无需开 Debug 排查。

### 优化

- 触发判定收敛到一处，新增探测场景不会误触发。
- 启动日志打印插件版本、dll 构建时间与探测请求的传输方式。
- 补充触发矩阵、播放策略与 CDN 兼容性的回归测试。

---

## [3.6.1] - 2026-11-10

### 变更

- 移除配置页「补全远端文件大小」开关，该功能固定启用。
- 配置页只保留请求超时与内网地址选项，并去掉全部说明文字。
- 浏览详情页不再触发远端大小补全，只读进程内缓存。

### 移除

- `/FastStrm/Summary` 不再返回 `EnableRemoteSize` 字段。

---

## [3.6.0] - 2026-11-10

### 变更

- 远端大小补全并入入库自动探测、后台补探测、增量探测与全量探测，探测结束即写入。
- 移除「仅补全文件大小」模式，再传 `mode=SizeOnly` 会被拒绝（400）。
- 增量探测补齐「已有流信息但缺大小」的条目，只发头部请求，不重跑 ffprobe。
- 入库自动探测同样覆盖这类条目，不再因「已有流信息」整条跳过。

### 修复

- 这类条目此前在「官方探测 / 不补探测」下永远不会补全，控制台计数无法清零。

---

## [3.5.3] - 2026-11-09

### 变更

- 「官方探测」与「不补探测」策略下不再补全远端大小，起播与详情页都不请求流地址。
- 补全只在「跳过探测 · 后台补探测」与手动批量探测下运行，配置页说明同步标明范围。

---

## [3.5.2] - 2026-11-09

### 安全

- 补全远端大小时校验目标地址，链路本地、组播与保留网段一律拒绝，防止 `.strm` 把请求引向内网探测端点。
- 域名解析结果与重定向目标同在校验范围内，可阻断域名重绑定。
- 重定向跳数由 5 次降为 3 次。
- 新增开关，可将内网访问收紧为仅公网。

### 修复

- 全量探测重新解析远端大小，不再复用旧缓存。
- 补全下限降至 4 KB，短片与音乐视频不再永远补不上大小。
- 单次请求超时不再中断整个流程，每个请求独立计时。
- 修复补全结果与数据库记录长期不一致的问题。
- 服务关闭瞬间到达的入库事件不再抛出异常。

### 优化

- 配置未变化时跳过播放策略的重复解析。

### 测试

- 补充地址分级校验与远端大小请求链路的单元测试。

---

## [3.5.1] - 2026-11-09

### 优化

- 全量探测保持完全刷新语义，重新解析并覆盖已有大小。
- 增量探测、入库自动探测、起播补探测与详情页对已有可信大小的条目直接跳过。
- 「仅补全文件大小」只处理仍缺失的条目。
- `.strm` 文件被替换后，条目自动重新进入补全。

---

## [3.5.0] - 2026-11-09

### 新增

- 补全远端文件真实大小：读取 `.strm` 内的流地址取长度并写回，媒体信息页显示真实大小。
- 新增「补全远端文件大小」开关与「大小请求超时」设置。
- 新增「仅补全文件大小」模式，不走 ffprobe，可批量补缺大小的条目。
- 概览统计新增「缺少文件大小」指标。

### 优化

- 各类探测结束后自动补写远端大小，无需单独跑一轮任务。
- 详情页与起播优先用缓存替换大小，未命中在后台补一次，不增加起播等待。
- 已有可信大小不被覆盖，同一地址共用一次请求，失败后 10 分钟内不重复。

---

## [3.4.2] - 2026-11-06

### 新增

- 配置页支持多语言，跟随 Jellyfin 界面语言切换简体中文、繁体中文与英文。

### 修复

- 修复配置页下拉框与输入框内文字被垂直裁切的问题。

### 文档

- README 拆分为英文与中文两版，可互相跳转。

---

## [3.4.1] - 2026-11-04

### 修复

- 播放停止后的进度上报只保存进度，不再调度新的补探测（此前用户级关闭、全局开启时仍会发起）。

---

## [3.4.0] - 2026-11-04

### 新增

- 新增按用户播放策略，可覆盖全局策略并单独设置补探测延迟。
- 支持查询全局策略、每个用户的生效策略及其来源，并列出已删除用户的遗留配置。

### 优化

- 统一全局默认策略，新安装、旧配置缺字段、配置不可用三种情况结果一致。
- 策略按配置内容缓存，与播放无关的变更不会触发重建。
- 用户配置非法时回退全局策略并只记一条警告，不影响播放。

---

## [3.3.3] - 2026-11-04

### 新增

- 新增探测并发数设置，批量探测按设定并发并行处理。
- 库概览默认缓存 30 秒，支持强制刷新。

### 优化

- 启动探测不再锁住全库扫描，停止探测不再被阻塞。
- 日志中的条目名称统一过滤控制字符并截断，避免异常文件名伪造日志行。
- 进度日志按时间节流，缓存清理限制频率。

### 修复

- 启动探测传入非法模式返回明确的参数错误，不再静默退化为全库探测。
- 修复探测取消源残留与重复入库事件堆积。
- 配置页请求补齐异常处理，探测结束后强制刷新计数。

---

## [3.3.2] - 2026-11-02

### 修复

- 播放标记缓存改为有上限，不再长期增长。
- 批量探测停止过程中不能重复启动，关闭时等待任务结束。
- 入库自动探测不再重复触发，且可被取消。
- 多会话停止不再误取消补探测，共享实例不再被误释放。
- 配置页离开后不再重新拉起轮询。

---

## [3.3.1] - 2026-11-02

### 新增

- 控制台菜单新增 FastSTRM 设置入口。

### 文档

- README 顶部展示 FastSTRM 横幅。

---

## [3.3.0] - 2026-11-02

### 新增

- 未探测的 `.strm` 起播后可选择不补探测或后台补探测。
- 后台补探测延迟可配置，默认 5 秒。
- 新增「播放停止后取消补探测」开关。
- 概览统计新增后台补探测相关字段。

### 优化

- 关闭后台补探测时保留播放位置，不再补全时长。

### 变更

- 未探测文件默认不再后台补探测，需要时长与轨道信息请在配置页开启。

---

## [3.2.3] - 2026-11-01

### 修复

- 后台探测以时长是否写入判定成败，失败不再误报完成。
- 起播后补探测失败按 10 秒、30 秒递增重试，最多 3 次。
- 批量预探测运行时不再叠加单集重试。

---

## [3.2.2] - 2026-11-01

### 优化

- 精简控制台「未探测文件也跳过探测」的说明文字。

---

## [3.2.1] - 2026-11-01

### 修复

- 修复未探测的 `.strm` 播放进度丢失、退出时被误标为已观看的问题。
- 起播后在后台补充时长与流信息，探测期间进度照常保存。

---

## [3.2.0] - 2026-10-31

### 升级

- 适配 Jellyfin 12 与 .NET 10，插件需用 .NET 10 构建。
- 本版本起需要 Jellyfin 12.0 及以上，10.11 请继续使用 3.1.0。
- 播放拦截、预探测、控制台面板与接口逻辑均未改动。

---

## [3.1.0] - 2026-10-31

### 新增

- 未探测的 `.strm` 播放时同样跳过远程探测，消除首次播放等待。
- 新增开关，可回退到官方媒体探测作为兼容兜底。

### 变更

- 旧配置按「跳过探测」处理，无需手动修改。

---

## [3.0.0] - 2026-08-27

### 重构

- 播放拦截改为在依赖注入容器中包装媒体源管理器，替换旧的请求过滤方案。

### 变更

- 非 `.strm` 文件完全透传。
- 已有流信息的 `.strm` 跳过探测。
- 缺少流信息的 `.strm` 放行官方探测并写回结果。

### 新增

- 后台预探测服务：增量、全量与入库自动探测，可中途取消。
- 控制台管理面板：媒体统计、任务启停、实时进度、自动探测开关。
- 管理接口：概览统计、启动探测、停止探测、查询进度，均需管理员权限。
- 新增插件清单文件，支持发布到自定义插件源。

---

## [2.0.0] - 2026-08-20

### 变更

- 尝试在播放请求阶段拦截并修改媒体源信息。
- 完善直链流媒体播放探测超时的处理。
- 重构部分服务注册逻辑。

---

## [1.0.0] - 2026-08-10

### 新增

- 初始版本，提供基础的播放探测拦截原型，缓解 Web 端起播等待。
