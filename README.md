<p align="center">
  <img src="images/faststrm-banner.png" alt="FastSTRM" width="520">
</p>

<h1 align="center">jellyfin-plugin-faststrm</h1>

<p align="center">让 Jellyfin 的 <code>.strm</code> 媒体跳过远程 <code>ffprobe</code>，点击即播。</p>

<p align="center">
  <a href="https://github.com/zian-yan/jellyfin-plugin-faststrm/releases"><img src="https://img.shields.io/badge/Release-v3.9.1-blue" alt="Release"></a>
  <img src="https://img.shields.io/badge/Jellyfin-12.0%2B-purple" alt="Jellyfin 12.0+">
  <img src="https://img.shields.io/badge/.NET-10.0-blueviolet" alt=".NET 10.0">
  <a href="https://github.com/zian-yan/jellyfin-plugin-faststrm/releases"><img src="https://img.shields.io/github/downloads/zian-yan/jellyfin-plugin-faststrm/total?label=Downloads&color=success" alt="Downloads"></a>
</p>


---

## 功能特性

- **`.strm` 秒开**：取源跳过远程 `ffprobe`，有无流信息均可立即起播；其他格式透传。
- **后台探测**：全库增量/全量预探测、入库自动探测与起播后补探测，可配置并发、间隔和批次冷却。
- **按用户播放策略**：按用户覆盖探测策略与补探测延迟。
- **远端大小补全**：补全 `.strm` 媒体真实大小并展示。
- **HTTP 蓝光 ISO 探测**：以 Range 读取 UDF/BDMV 主播放列表和样本，写入媒体流、时长、大小与章节。
- **STRM 302 直连**：客户端直接跳转远端，支持地址重写、客户端黑名单与代理兜底。
- **Live TV 直连**：客户端直接拉取直播源，不经 Jellyfin 中转。
- **客户端限制**：同一标签页内分别配置字幕限制与域名访问限制。字幕限制让指定客户端看不到字幕轨道并停止服务端抽取；域名访问限制在请求同时命中受限域名与受限客户端时直接返回 403。
- **片头片尾分段**：按媒体库从 TheIntroDB / TheOtherDB 写入片头、回顾、预告、广告与片尾，并支持按库清除。
- **片头/片尾卡片**：Web 影片/单集详情页显示本插件写入的分段起止时间。
- **外部播放器按钮**：Web 详情页提供 PotPlayer、VLC、MPV 等启动入口。
- **配置页工具**：库概览、增量/全量探测与清除流信息。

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

1. 下载 [最新版本](https://github.com/zian-yan/jellyfin-plugin-faststrm/releases) 的 `FastSTRM.zip`。
2. 将压缩包内的全部文件解压到 Jellyfin 插件目录下的 `FastSTRM` 文件夹。ISO 探测所需的 DiscUtils 程序集已经内嵌在 `FastSTRM.dll` 中，不需要额外复制其他 DLL：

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

只需将 `Jellyfin.Plugin.FastSTRM/bin/Release/net10.0` 下的 `FastSTRM.dll` 复制到上述插件目录。

---

## 简介

FastSTRM 以装饰器方式包裹 Jellyfin 的 `IMediaSourceManager` 与 `IUserDataManager`，在**播放取源**这一步决定是否发起远程 `ffprobe`：

- **有流 `.strm`**：直接使用库中已有的流信息，永不探测，立即起播。
- **无流 `.strm`**：默认也不探测，立即起播；是否在起播后补探测由管理员决定。
- **非 `.strm`、非 Live TV**：100% 透传原生管线，零副作用。
- **Live TV（可选）**：保留频道原有的上游地址、去掉「由服务端开流」的约定，支持直连的客户端会直接拉取源站。
- **客户端字幕限制（可选）**：指定客户端看不到字幕轨道，服务端也不再为它抽字幕。

插件同时提供后台 `ProbeService`，通过**全库预探测**、**入库自动探测**、**起播后补探测**把「无流」转成「有流」，在秒开与完整媒体信息之间取得平衡。

## 播放决策流程

```
PlaybackInfo 请求
    │
    ├── 非 .strm ─────────────────────────────────▶ 原生透传
    │
    └── .strm
         ├── 有流（RunTimeTicks > 0）
         │     ├── 且远端大小已补全 ──▶ allowMediaProbe = false，零探测零请求 ──▶ 秒开（开启「把解析后的直链写进播放信息」时，地址按 60 秒缓存解析）
         │     └── 但大小仍是 .strm 文本长度 ──▶ 秒开 + 按策略补一次大小（不跑 ffprobe）
         │
         └── 无流
              ├── 跳过探测 = 开（默认）
              │     ├── 起播后策略 = 不补探测（默认）──▶ 秒开，不再请求流地址
              │     └── 起播后策略 = 后台补探测 ──────▶ 秒开 + N 秒后补探测
              └── 跳过探测 = 关 ────────────────────▶ 官方 ffprobe（首次等待，成功后转为有流）
```

分流发生在 `MediaSourceInterceptor.GetPlaybackMediaSources`；`allowMediaProbe = false` 即阻止 Jellyfin 对远程地址发起探测，客户端拿到媒体源后直接直连播放。

「就绪」= `RunTimeTicks > 0` **且** 远端大小已补全。这类条目在拦截器里走单独的快速路径：不解析播放策略、不判定补探测条件、不校验大小，只做一次取源调用就返回，因此这条路径上不可能发生 ffprobe，也不可能对流地址多发一次请求。唯一例外是开启「把解析后的直链写进播放信息」：会多一次地址解析（60 秒缓存、2 秒超时、失败即回退原始地址），用于把最终直链写进 `PlaybackInfo`。

---

## 域名访问限制

配置页的 **客户端限制 → 域名访问限制** 可按“域名 + 客户端”拒绝进入 Jellyfin 的请求。它与同页的字幕限制互相独立：

- 每条规则填写若干域名和若干客户端：请求 Host 等于任一域名，且客户端标识包含任一填写值，才命中。域名完整匹配，不带端口、协议、路径、通配符或子域名；客户端为忽略大小写的包含匹配。
- 客户端标识取自 `X-Emby-Client`、Jellyfin 授权头中的 `Client` 字段和 `User-Agent`。没有这些标识的请求不会命中。
- 命中后直接返回 `403` 和 `faststrm.access_denied` JSON 提示，不进入登录、播放或媒体接口；未命中、关闭规则或关闭总开关时保持原行为。
- 规则立即生效，无需重启。管理员没有豁免：如果当前域名和客户端也被命中，将无法再打开配置页。

这是按请求生效的访问策略，不是安全边界。Host 和客户端标识都由请求方提供，可以伪造或省略；网页壳等不带客户端标识的请求也不会命中。反向代理必须把公开域名保留在 Host 中（例如 nginx 的 `proxy_set_header Host $host`）；这一层在 Jellyfin 处理转发头之前读取 Host，不会自行采用 `X-Forwarded-Host`。

被规则锁定后，可换用未命中的域名或客户端；也可以在服务器上编辑 Jellyfin 配置目录的插件配置（通常为 `plugins/FastSTRM.xml`），将 `EnableAccessControl` 改为 `false` 或删除规则，然后重启 Jellyfin。

---

## 已知取舍

- **没有时长的 `.strm` 不会自动标记「已观看」。** Jellyfin 把「没有时长」当成「已看完」：直接置 `Played = true` 并把播放位置清零。所以在时长未知期间，插件改为保存上报的播放位置、跳过完成态更新，续播也就不会在每次进度上报时被清掉。
  播放与续播不受影响；一旦补探测拿到时长，Jellyfin 原生的完成判定就自动接管。对于始终没有时长、又没有开启后台补探测的条目，`已观看 / 播放次数 / 最近播放时间` 会保持不动，直到跑一次预探测——依赖这几个字段的话，请跑一次增量探测或打开后台补探测。

---

## 致谢

Strm302 和 Live TV 直连播放移植自 [honue/MediaInfoKeeper](https://github.com/honue/MediaInfoKeeper) 的思路。

---

本项目分叉自 [mmyysnd/Jellyfin-FastSTRM](https://github.com/mmyysnd/Jellyfin-FastSTRM)，两个项目均以 MIT 协议开源。
