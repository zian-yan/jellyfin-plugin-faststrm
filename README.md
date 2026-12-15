<p align="center">
  <img src="images/faststrm-banner.png" alt="FastSTRM" width="520">
</p>

<h1 align="center">jellyfin-plugin-faststrm</h1>

<p align="center">让 Jellyfin 的 <code>.strm</code> 媒体跳过远程 <code>ffprobe</code>，点击即播。</p>

<p align="center">
  <a href="https://github.com/zian-yan/jellyfin-plugin-faststrm/releases"><img src="https://img.shields.io/badge/Release-v3.8.4-blue" alt="Release"></a>
  <img src="https://img.shields.io/badge/Jellyfin-12.0%2B-purple" alt="Jellyfin 12.0+">
  <img src="https://img.shields.io/badge/.NET-10.0-blueviolet" alt=".NET 10.0">
  <a href="https://github.com/zian-yan/jellyfin-plugin-faststrm/releases"><img src="https://img.shields.io/github/downloads/zian-yan/jellyfin-plugin-faststrm/total?label=Downloads&color=success" alt="Downloads"></a>
</p>


---

## 功能特性

- **`.strm` 秒开**：播放取源阶段跳过远程 `ffprobe`，有流/无流条目都能立即起播，非 `.strm` 流量完全透传。
- **后台探测**：支持全库预探测（增量/全量）、入库自动探测、起播后补探测，可配置并发数、探测间隔与批次冷却。
- **按用户播放策略**：可针对单个用户覆盖全局探测策略与补探测延迟。
- **远端文件大小补全**：补齐 `.strm` 媒体真实大小，并在媒体信息页展示。
- **HTTP 蓝光 ISO 探测（可选）**：通过 Range 读取 UDF/BDMV 主播放列表与样本，写入媒体流、时长、真实大小与章节。
- **STRM 302 直连（可选）**：客户端取流直接 302 到远端地址，支持地址重写、客户端黑名单与代理兜底。
- **Live TV 直连（可选）**：第三方客户端直接拉取直播源，不经 Jellyfin 中转。
- **客户端字幕限制（可选）**：指定客户端隐藏字幕轨道，服务端也不再为其抽取字幕。
- **片头片尾分段（可选）**：按媒体库从 TheIntroDB / TheOtherDB 获取片头、回顾、预告、广告与片尾，写入 Jellyfin 媒体分段，并可在配置页按库清除本插件写入的分段。
- **配置页工具**：库概览统计、增量/全量探测、清除所有流信息。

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

---

## 片头片尾分段

配置页新增 **片头片尾** 标签，可启用抓取并填写 TheIntroDB、TheOtherDB 的可选 API 密钥。每个电影、剧集或混合媒体库可分别选择：

- 只用 TheIntroDB：获取 `intro`、`recap`、`credits`、`preview`，不支持广告。
- 只用 TheOtherDB：获取 `intro`、`recap`、`credits`、`preview`、`advertisement`。
- 两者同时使用：每种分段优先采用 TheIntroDB 的区间，TheIntroDB 没有该类型时由 TheOtherDB 补齐；广告目前只能来自 TheOtherDB。同一类型不会拼接两个来源。

保存配置不会立即抓取。请在 **控制台 → 计划任务** 中运行 **FastSTRM** 分类下的“获取片头、回顾、预告、广告与片尾分段”任务，或为它添加触发器；该任务默认没有自动触发器。Jellyfin 自带的媒体分段扫描也会在库启用本提供者时调用同一逻辑。播放时不查询外部服务。抓取只替换 FastSTRM 自己写入的分段，其他提供者或用户创建的分段不会被删除；任一必要数据源查询失败或结果不确定时会保留旧分段。

查询只使用外部 ID，不按标题搜索。TheIntroDB 默认优先使用 TMDB ID，缺失时回退 TVDB、IMDb，并传递季集号和时长；但剧集采用非默认排序时，只有 TVDB 请求能携带排序信息，因此仍使用 TVDB，缺少 TVDB 时不查询。TheOtherDB 使用 TMDB ID，只支持默认/播出顺序。剧集缺少必要元数据、时长未知或无法可靠匹配版本时不会写入。TheOtherDB 的多个版本按运行时长度匹配；同等接近且标记不同的版本会被丢弃。

配置页每个媒体库右侧的 **清除 FastSTRM 分段** 会异步删除该库当前条目中由本插件写入的五种分段，不修改配置，也不删除其他提供者的数据。它即使在抓取关闭或该库未选择数据源时也可用；分段属于条目本身，同一条目被多个媒体库共享时会一并清除。清理期间不要同时运行 Jellyfin 的媒体分段扫描，否则扫描可能重新写入分段。关闭抓取、取消数据源或取消选择媒体库不会自动删除已有分段。

API 密钥保存在 Jellyfin 插件配置中，并在配置页以密码框显示；日志不会记录密钥。TheIntroDB 的读取接口无需密钥；TheOtherDB 按当前公开接口说明可匿名调用，填写密钥可使用对应账户的权限。若服务端返回 401/403，请检查密钥是否必需、有效。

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

## 已知取舍

- **没有时长的 `.strm` 不会自动标记「已观看」。** Jellyfin 把「没有时长」当成「已看完」：直接置 `Played = true` 并把播放位置清零。所以在时长未知期间，插件改为保存上报的播放位置、跳过完成态更新，续播也就不会在每次进度上报时被清掉。
  播放与续播不受影响；一旦补探测拿到时长，Jellyfin 原生的完成判定就自动接管。对于始终没有时长、又没有开启后台补探测的条目，`已观看 / 播放次数 / 最近播放时间` 会保持不动，直到跑一次预探测——依赖这几个字段的话，请跑一次增量探测或打开后台补探测。

---

## 致谢

Strm302 和 Live TV 直连播放移植自 [honue/MediaInfoKeeper](https://github.com/honue/MediaInfoKeeper) 的思路。

---

本项目分叉自 [mmyysnd/Jellyfin-FastSTRM](https://github.com/mmyysnd/Jellyfin-FastSTRM)，两个项目均以 MIT 协议开源。
