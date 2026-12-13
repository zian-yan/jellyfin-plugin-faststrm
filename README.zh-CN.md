<p align="center">
  <img src="images/faststrm-banner.png" alt="FastSTRM" width="520">
</p>

<h1 align="center">jellyfin-plugin-faststrm</h1>

<p align="center">让 Jellyfin 的 <code>.strm</code> 媒体跳过远程 <code>ffprobe</code>，点击即播。</p>

<p align="center">
  <a href="https://github.com/zian-yan/jellyfin-plugin-faststrm/releases"><img src="https://img.shields.io/badge/Release-v3.9.0-blue" alt="Release"></a>
  <img src="https://img.shields.io/badge/Jellyfin-12.0%2B-purple" alt="Jellyfin 12.0+">
  <img src="https://img.shields.io/badge/.NET-10.0-blueviolet" alt=".NET 10.0">
  <a href="https://github.com/zian-yan/jellyfin-plugin-faststrm/releases"><img src="https://img.shields.io/github/downloads/zian-yan/jellyfin-plugin-faststrm/total?label=Downloads&color=success" alt="Downloads"></a>
</p>

<p align="center">
  <b>简体中文</b> · <a href="README.md">English</a>
</p>

---

## 安装

**方式一：添加插件仓库（推荐，可自动更新）**

1. 打开 **控制台 → 插件 → 仓库**，点右上角的 `+` 新增。
2. 名称填 `FastSTRM`，URL 填下面这一行（订阅的是仓库根目录的 `manifest.json`，始终指向最新版本）：

    ```
    https://raw.githubusercontent.com/zian-yan/jellyfin-plugin-faststrm/main/manifest.json
    ```

3. 保存后进入 **插件 → 所有**，找到 **FastSTRM** 并安装。
4. 之后每次发版，**插件** 页都会出现待更新提示，点更新即可，不需要手动替换 DLL。

**方式二：下载 Release**

1. 下载 [最新版本](https://github.com/zian-yan/jellyfin-plugin-faststrm/releases) 的 `FastSTRM.dll`。
2. 放入 Jellyfin 插件目录下的 `FastSTRM` 文件夹：

| 运行环境 | 插件路径 |
| :--- | :--- |
| Docker / NAS | `/config/plugins/FastSTRM/FastSTRM.dll` |
| Linux | `/var/lib/jellyfin/plugins/FastSTRM/FastSTRM.dll` |
| Windows 服务版 | `C:\ProgramData\Jellyfin\Server\plugins\FastSTRM\FastSTRM.dll` |
| Windows 便携版 | `%LOCALAPPDATA%\jellyfin\plugins\FastSTRM\FastSTRM.dll` |

3. 重启 Jellyfin，在 **控制台 → 插件** 中确认 FastSTRM 已启用。

**方式三：源码编译**（需 [.NET 10.0 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)）

```bash
git clone https://github.com/zian-yan/jellyfin-plugin-faststrm.git
cd jellyfin-plugin-faststrm
dotnet build Jellyfin.Plugin.FastSTRM/Jellyfin.Plugin.FastSTRM.csproj -c Release
```

将 `Jellyfin.Plugin.FastSTRM/bin/Release/net10.0/FastSTRM.dll` 复制到上述插件目录。

---

## 简介

FastSTRM 以装饰器方式包裹 Jellyfin 的 `IMediaSourceManager` 与 `IUserDataManager`，在**播放取源**这一步决定是否发起远程 `ffprobe`：

- **有流 `.strm`**：直接使用库中已有的流信息，永不探测，立即起播。
- **无流 `.strm`**：默认也不探测，立即起播；是否在起播后补探测由管理员决定。
- **非 `.strm`、非 Live TV**：100% 透传原生管线，零副作用。
- **Live TV（可选）**：保留频道原有的上游地址、去掉「由服务端开流」的约定，支持直连的客户端会直接拉取源站。见 [Live TV 直连播放](#live-tv-直连播放)。

插件同时提供后台 `ProbeService`，通过**全库预探测**、**入库自动探测**、**起播后补探测**把「无流」转成「有流」，在秒开与完整媒体信息之间取得平衡。

---

## 播放决策流程

```
PlaybackInfo 请求
    │
    ├── 非 .strm ─────────────────────────────────▶ 原生透传
    │
    └── .strm
         ├── 有流（RunTimeTicks > 0）
         │     ├── 且远端大小已补全 ──▶ allowMediaProbe = false，零探测零请求 ──▶ 秒开
         │     └── 但大小仍是 .strm 文本长度 ──▶ 秒开 + 按策略补一次大小（不跑 ffprobe）
         │
         └── 无流
              ├── 跳过探测 = 开（默认）
              │     ├── 起播后策略 = 不补探测（默认）──▶ 秒开，不再请求流地址
              │     └── 起播后策略 = 后台补探测 ──────▶ 秒开 + N 秒后补探测
              └── 跳过探测 = 关 ────────────────────▶ 官方 ffprobe（首次等待，成功后转为有流）
```

分流发生在 `MediaSourceInterceptor.GetPlaybackMediaSources`；`allowMediaProbe = false` 即阻止 Jellyfin 对远程地址发起探测，客户端拿到媒体源后直接直连播放。

「就绪」= `RunTimeTicks > 0` **且** 远端大小已补全。这类条目在拦截器里走单独的快速路径：不解析播放策略、不判定补探测条件、不校验大小，只做一次取源调用就返回，因此这条路径上不可能发生 ffprobe，也不可能对流地址多发一次请求。

---

## Live TV 直连播放

默认关闭。开启后，`LiveTvChannel` 的媒体源会被改写成「客户端自己连 tuner 的上游地址」：

```csharp
source.RequiresOpening   = false;
source.RequiresClosing   = false;
source.RequiresLooping   = false;
source.OpenToken         = null;
source.SupportsDirectPlay = true;
```

`Path`、`Protocol`、`IsRemote`、`IsInfiniteStream`、`Container`、`RequiredHttpHeaders` 一律不动。这就是 [MediaInfoKeeper](https://github.com/honue/MediaInfoKeeper) 对 Emby `SetDeviceSpecificData` 后置补丁的 Jellyfin 等价物——区别在于 Jellyfin 不需要 IL 补丁：所有条目（含 Live TV）都通过 `IMediaSourceManager.GetPlaybackMediaSources` 取源，而本插件已经装饰了这个接口。

`RequiresOpening` 清零后，`PlaybackInfo` 不会再调用 `OpenLiveStream`，因此不会产生 `LiveStreamId`，也不会写 `TranscodingUrl`，服务端不再搬运任何字节。

| 设置项 | 说明 | 默认 |
| :--- | :--- | :--- |
| 启用 Live TV 直连播放 | 总开关 | 关闭 |
| 客户端黑名单 | 对 `X-Emby-Client` 做子串匹配，逗号/分号/换行分隔 | 空 |
| HLS/DASH 频道也直连 | 允许 `.m3u8` / `.m3u` / `.mpd` 源 | 关闭 |
| 浏览器客户端保持服务端转码链路 | 单独处理 `Jellyfin Web` | 开启 |

为什么需要浏览器分支：MediaInfoKeeper 对 Emby Web 设的是 `IsRemote = false` + `Container = "hls"`。这两个字段在 Jellyfin 里语义不同——`Container = "hls"` 会命中 `StreamBuilder` 的 `ManifestContainers`，反而**禁止** DirectPlay。而这正是浏览器需要的（跨域、混合内容、`<video>` 放不了裸 MPEG-TS），所以该分支让 Web 端继续走服务端 HLS，而不是下发一个放不了的地址。容器本身已是 `hls`/`applehttp`/`dash` 的源一律跳过：内核对所有客户端都拒绝对 manifest 直放。

已知限制：

- **Tuner 记账失效。** 不再 `OpenLiveStream`，意味着 `TunerCount` 并发上限、`GetLiveStreams`、活动流计数与带宽统计都不再覆盖这些客户端。一个直连客户端 + 同一频道的录制会占用两路上游连接。
- **tuner 请求头不透传。** M3U tuner 总会带上 User-Agent（管理员还可能配了 Referer），直连的客户端两者都不发；校验这些头的源会返回 403。可用黑名单或总开关回退。
- **`ForceRemoteSourceTranscoding` 优先。** 该用户权限一旦开启，Jellyfin 会强制远程源转码，直连直接失效。
- **URL 暴露。** 上游地址（可能含账号 token）会出现在 `PlaybackInfo` 响应里，与 MediaInfoKeeper 的既有取舍相同。
- **manifest 频道属于尽力而为。** `.m3u8`/`.mpd` 能否直放取决于 tuner 给出的容器值，依赖前请先用真实客户端验证。

---

## STRM 302 直连

默认关闭。开启后，对满足条件的 `.strm` 条目，插件会拦截客户端的静态取流请求 `/Videos|Audio/{itemId}/stream[.{container}]?static=true`，返回 `302`，`Location` 指向 `.strm` 内的远端 URL；客户端随后直接向 Alist/OpenList/115/CDN 发起 Range 请求，媒体字节不再经过 Jellyfin。

```text
客户端 ── PlaybackInfo ──▶ Jellyfin（Path = 远端 URL）
客户端 ── /Videos/{id}/stream?static=true ──▶ Jellyfin
客户端 ◀── 302 Location: https://remote/... ── Jellyfin
客户端 ── GET https://remote/... (Range) ──▶ 远端存储
```

为什么不用 Emby 的 `DirectStreamUrl`：Jellyfin 的 `MediaSourceInfo` 没有该字段，且 `static=true` 的远程源会走服务端的 `GetStaticRemoteStreamResult` 下载转发。因此本插件用 MVC 全局 ActionFilter 在 action 执行前返回 302；不需要新增端点。但要注意 Jellyfin 12.x 的 `/Videos/{id}/stream` 本身没有 `[Authorize]`（官方 issue 已确认），所以本功能继承同样的可达性：拿到条目 ID 的请求都可能被 302 到远端 URL。

`Jellyfin Web` 的标准 DirectPlay 本来就使用 `MediaSourceInfo.Path` 直连，所以默认在客户端黑名单里；它的兜底路径继续走服务端，避免浏览器遇到跨域、混合内容或不支持的容器。

| 设置项 | 说明 | 默认 |
| :--- | :--- | :--- |
| 启用 STRM 302 直连 | 总开关 | 关闭 |
| 客户端黑名单 | 按 `X-Emby-Client` 子串匹配，逗号/分号/换行分隔 | `Jellyfin Web` |
| 跟随远端 302 解析最终地址 | HEAD（失败再 Range GET 0-1）解析最终地址，3 秒超时 | 开启 |
| 解析超时（秒） | 只影响最终地址解析 | 3 |
| 生效的 .strm 库路径前缀 | 每行一个本地路径前缀，留空 = 所有库 | 空 |
| 客户端地址重写 | 每行 `原前缀 => 新前缀`，只改 Location | 空 |
| 音乐 .strm 也直连 | 对 `/Audio/{id}/stream` 生效 | 开启 |
| HLS 清单也直连 | `.m3u8`/`.m3u`/`.mpd` 默认跳过 | 关闭 |
| 远端必须支持 Range 才直连 | 不声明 `Accept-Ranges: bytes` 时回退服务端 | 关闭 |

已知限制：

- **只处理 `static=true`。** 转码、remux、HLS 转码与内嵌字幕抽取仍由服务端读取远端；本功能不改变这些链路。
- **签名可能绑定 IP/UA。** `.strm` 里的 115/CDN 签名若绑定服务器 IP 或 UA，客户端直连会失败；`Follow302` 不重签。
- **Range 依赖远端。** 远端不支持 Range 时拖动会失败；开启「必须支持 Range」可自动回退。
- **内网源需要放行。** `.strm` 指向内网 Alist（如 `192.168.x.x`）时，若要跟随 302 或校验 Range，需要同时开启「允许请求内网地址」；否则仍会 302 到原地址，但跳过最终地址解析。
- **URL 暴露。** `PlaybackInfo` 的 `Path` 与 302 的 `Location` 都会暴露远端地址（可能含签名），这是客户端直连的固有取舍。
- **取流端点本身是匿名的。** Jellyfin 12.x 的 `/Videos|Audio/{id}/stream` 没有 `[Authorize]`；本功能继承这一行为，不会增加认证层。拿到条目 ID 的请求可能被 302 到远端 URL，因此不要把长期有效或可重放的签名链接当作访问控制手段。
- **不要写自跳转 STRM。** `.strm` 内容必须是远端原始 URL；写成 Jellyfin 的 `/FastStrm` 地址会被拒绝，否则服务端会自己跟随 302，反而变成中转。

---

## 探测节奏（限流）

批量探测与入库自动探测会连续向源站发请求。115 等按频率风控的网盘上，只限制并发数不够，还需要控制**单位时间内的请求节奏**：

| 设置项 | 说明 | 默认 |
| :--- | :--- | :--- |
| 单文件探测间隔（毫秒） | 相邻两次探测的最小起跑间隔，0 = 不限制 | 0 |
| 批次冷却数量（个） | 连续探测满 N 个条目后进入冷却，0 = 关闭 | 0 |
| 批次冷却时长（秒） | 冷却期间暂停的秒数，0 = 关闭 | 0 |

建议：易触发限流的网盘把间隔设为 `1000 ~ 3000` 毫秒，并配合「批次冷却 50 个 / 30 秒」。三项都在 **控制台 → 插件 → FastSTRM** 中配置，默认全部关闭，升级后行为与旧版一致。

节奏以**条目**为单位，不会拆到单次 HTTP 请求；间隔只约束起跑时刻，`探测并发数` 仍然生效。起播路径（起播后补探测、起播大小兜底）不参与节流，因此开启后起播依旧秒开。

开启节流后入库自动探测的排队会变长，批量导入剧集时建议同步降低入库速率。

---

## 已知取舍

- **没有时长的 `.strm` 不会自动标记「已观看」。** Jellyfin 把「没有时长」当成「已看完」：直接置 `Played = true` 并把播放位置清零。所以在时长未知期间，插件改为保存上报的播放位置、跳过完成态更新，续播也就不会在每次进度上报时被清掉。
  播放与续播不受影响；一旦补探测拿到时长，Jellyfin 原生的完成判定就自动接管。对于始终没有时长、又没有开启后台补探测的条目，`已观看 / 播放次数 / 最近播放时间` 会保持不动，直到跑一次预探测——依赖这几个字段的话，请跑一次增量探测或打开后台补探测。

---

## 致谢

Live TV 直连播放移植自 [honue/MediaInfoKeeper](https://github.com/honue/MediaInfoKeeper) 的思路。

---

本项目分叉自 [mmyysnd/Jellyfin-FastSTRM](https://github.com/mmyysnd/Jellyfin-FastSTRM)，两个项目均以 MIT 协议开源。

<p align="center">
  <b>简体中文</b> · <a href="README.md">English</a>
</p>
