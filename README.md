<p align="center">
  <img src="images/faststrm-banner.png" alt="FastSTRM" width="520">
</p>

<h1 align="center">jellyfin-plugin-faststrm</h1>

<p align="center">让 Jellyfin 的 <code>.strm</code> 媒体跳过远程 <code>ffprobe</code>，点击即播。</p>

<p align="center">
  <a href="https://github.com/zian-yan/jellyfin-plugin-faststrm/releases"><img src="https://img.shields.io/badge/Release-v3.11.2-blue" alt="Release"></a>
  <img src="https://img.shields.io/badge/Jellyfin-12.0%2B-purple" alt="Jellyfin 12.0+">
  <img src="https://img.shields.io/badge/.NET-10.0-blueviolet" alt=".NET 10.0">
  <a href="https://github.com/zian-yan/jellyfin-plugin-faststrm/releases"><img src="https://img.shields.io/github/downloads/zian-yan/jellyfin-plugin-faststrm/total?label=Downloads&color=success" alt="Downloads"></a>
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
- **客户端字幕限制（可选）**：指定客户端看不到字幕轨道，服务端也不再为它抽字幕。见 [客户端字幕限制](#客户端字幕限制)。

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

## 取流模式

`.strm` 的取流有三种模式，都在 **控制台 → 插件 → FastSTRM → STRM 302 直连** 里：

| 模式 | 客户端看到什么 | 字节路径 | 适用 |
| :--- | :--- | :--- | :--- |
| 302 直连（默认） | 被 302 到远端地址 | 客户端 ↔ 远端 | 省带宽；对 `/stream`、`/stream.{容器}`、`/original`、`HEAD` 都生效 |
| 发布解析后的直链 | `PlaybackInfo` 的 `Path` 就是最终地址 | 客户端 ↔ 远端 | 直接播放型客户端（Infuse、SenPlayer、Polaris 等）少一跳 302 |
| 代理取流（诊断） | `PlaybackInfo` 的 `Path` 指回 Jellyfin 的 `/Videos/{id}/stream?static=true&faststrm_proxy=1` | 客户端 ↔ Jellyfin ↔ 远端 | 能看见客户端的每个请求；占服务器带宽 |

匹配范围和 MediaWarp 一致：**不再要求 `static=true`**，只要是对 `.strm` 条目的取流请求就 302，`HEAD` 也一样（否则客户端的头部探测会落到服务端去远端拉数据）。想回到旧行为（只处理 `static=true`，其余交给 Jellyfin 服务端中转）可以打开「只处理 static=true 的取流请求」。

代理模式会把 `Path` 指回服务器本身（带 `faststrm_proxy=1` 标记），这样直接播放型客户端也会经过代理；这个标记同时保证该请求**绝不回落到 Jellyfin 原生取流**（否则服务端会去拉自己的地址形成环），代理不了时直接返回 **502** 并在日志写明原因。

代理**透传客户端自己的 `User-Agent`/`Referer`** 并自己跟随 302：部分网盘 CDN 会按 UA 过滤，用插件固定 UA 只会拿到一个几十字节的占位 JSON（表现为播放器永远转圈）。上游返回非媒体内容时同样返回 502，并把响应体前缀写进日志。

代理模式会为每个请求打一行：

```
FastSTRM proxy: GET <名称> client=... range=bytes=3465000000- ifRange=(none) start=(none) -> 206 length=5465624915 ttfb=243ms in 210ms
FastSTRM proxy: GET <名称> done in 12450ms (client=..., range=bytes=3465000000-, it=274374656B, ttfb=243ms)
```

`ttfb` 是"上游返回响应体第一个字节"的耗时。上游只给响应头、迟迟不给正文时会打 `upstream sent headers but no data ... retrying`，重试一次仍无数据就返回 502 —— 不会再让播放器干等 20 多秒。

「客户端一直加载但服务端日志什么都没有」时先开它：`range` 是客户端真实要的区间，`start` 是它带的 `StartTimeTicks`，`-> 206/200` 是远端真实返回，`it=` 是最后真正传回去的字节数。

---

## 客户端字幕限制

默认不限制。Jellyfin 的内嵌字幕是**服务端抽**的：用 ffmpeg 打开媒体地址，把字幕轨复制成文本再发给客户端。对 `.strm` 来说这个地址是远端 URL，ffmpeg 必须一路解复用到最后一条字幕包——等于为了几 KB 文本，把整个文件从网盘拉一遍。

配置「禁止获取字幕的客户端」后，命中的客户端：

- `PlaybackInfo` 里**没有字幕轨道**（`MediaStreams` 过滤、`DefaultSubtitleStreamIndex` 置空），不会去请求；
- 即使它记住了旧的字幕地址，`/Videos/{id}/{mediaSourceId}/Subtitles/...` 也返回 **403**，服务端不会再跑那次 ffmpeg。

| 设置项 | 说明 | 默认 |
| :--- | :--- | :--- |
| 禁止获取字幕的客户端 | 按 `X-Emby-Client` / `User-Agent` 子串匹配，逗号/分号/换行分隔 | 空 |

已知限制：

- **这些客户端会完全没有字幕**：内嵌和外挂字幕都会被清掉。
- 上传、删除、搜索字幕不受影响，只拦真正取字幕字节的接口。
- 想对所有客户端关闭内嵌字幕，用 Jellyfin 自带的媒体库选项更省事，但那是对全体生效。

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

Strm302 和 Live TV 直连播放移植自 [honue/MediaInfoKeeper](https://github.com/honue/MediaInfoKeeper) 的思路。

---

本项目分叉自 [mmyysnd/Jellyfin-FastSTRM](https://github.com/mmyysnd/Jellyfin-FastSTRM)，两个项目均以 MIT 协议开源。


