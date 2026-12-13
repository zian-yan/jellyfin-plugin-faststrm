<p align="center">
  <img src="images/faststrm-banner.png" alt="FastSTRM" width="520">
</p>

<h1 align="center">jellyfin-plugin-faststrm</h1>

<p align="center">Skip remote <code>ffprobe</code> for Jellyfin <code>.strm</code> media — click and play.</p>

<p align="center">
  <a href="https://github.com/zian-yan/jellyfin-plugin-faststrm/releases"><img src="https://img.shields.io/badge/Release-v3.9.0-blue" alt="Release"></a>
  <img src="https://img.shields.io/badge/Jellyfin-12.0%2B-purple" alt="Jellyfin 12.0+">
  <img src="https://img.shields.io/badge/.NET-10.0-blueviolet" alt=".NET 10.0">
  <a href="https://github.com/zian-yan/jellyfin-plugin-faststrm/releases"><img src="https://img.shields.io/github/downloads/zian-yan/jellyfin-plugin-faststrm/total?label=Downloads&color=success" alt="Downloads"></a>
</p>

<p align="center">
  <b>English</b> · <a href="README.zh-CN.md">简体中文</a>
</p>

---

## Installation

**Option 1: add the plugin repository (recommended, auto-updates)**

1. Open **Dashboard → Plugins → Repositories** and click `+`.
2. Name it `FastSTRM` and use this URL (the repository-root `manifest.json`, which always points at the latest release):

    ```
    https://raw.githubusercontent.com/zian-yan/jellyfin-plugin-faststrm/main/manifest.json
    ```

3. Save, then open **Plugins → Catalog** and install **FastSTRM**.
4. From then on, every release shows up under **Plugins** as a pending update — click update instead of replacing the DLL by hand.

**Option 2: download a release**

1. Download `FastSTRM.dll` from the [latest release](https://github.com/zian-yan/jellyfin-plugin-faststrm/releases).
2. Place it in a `FastSTRM` folder inside the Jellyfin plugin directory:

| Environment | Plugin path |
| :--- | :--- |
| Docker / NAS | `/config/plugins/FastSTRM/FastSTRM.dll` |
| Linux | `/var/lib/jellyfin/plugins/FastSTRM/FastSTRM.dll` |
| Windows (service) | `C:\ProgramData\Jellyfin\Server\plugins\FastSTRM\FastSTRM.dll` |
| Windows (portable) | `%LOCALAPPDATA%\jellyfin\plugins\FastSTRM\FastSTRM.dll` |

3. Restart Jellyfin and confirm FastSTRM is enabled under **Dashboard → Plugins**.

**Option 3: build from source** (requires the [.NET 10.0 SDK](https://dotnet.microsoft.com/download/dotnet/10.0))

```bash
git clone https://github.com/zian-yan/jellyfin-plugin-faststrm.git
cd jellyfin-plugin-faststrm
dotnet build Jellyfin.Plugin.FastSTRM/Jellyfin.Plugin.FastSTRM.csproj -c Release
```

Copy `Jellyfin.Plugin.FastSTRM/bin/Release/net10.0/FastSTRM.dll` into the plugin directory above.

---

## Overview

FastSTRM decorates Jellyfin's `IMediaSourceManager` and `IUserDataManager` to decide, at the **playback source resolution** step, whether a remote `ffprobe` request should be made at all:

- **`.strm` with stream info**: uses the stream metadata already in the library, never probes, starts instantly.
- **`.strm` without stream info**: no probe by default either — playback starts instantly; the administrator decides whether to probe in the background afterwards.
- **Non-`.strm`, non-Live TV**: 100% pass-through to the native pipeline, zero side effects.
- **Live TV (opt-in)**: leaves the channel's upstream URL in place and removes the "open a server-side stream" contract, so capable clients fetch the source directly. See [Live TV direct play](#live-tv-direct-play).

The plugin also ships a background `ProbeService` that turns "without stream info" into "with stream info" through **library-wide pre-probing**, **auto-probe on item added**, and **post-start background probing** — balancing instant start against complete media metadata.

---

## Playback decision flow

```
PlaybackInfo request
    │
    ├── non-.strm ─────────────────────────────────▶ native pass-through
    │
    └── .strm
         ├── with stream info (RunTimeTicks > 0)
         │     ├── and a resolved remote size ──▶ allowMediaProbe = false, zero requests ──▶ instant start
         │     └── but the size is still the .strm text length ──▶ instant start + one size fill after start (no ffprobe)
         │
         └── without stream info
              ├── skip probe = on (default)
              │     ├── post-start policy = no probe (default) ──▶ instant start, stream URL never requested again
              │     └── post-start policy = background probe ────▶ instant start + probe N seconds later
              └── skip probe = off ─────────────────────────────▶ official ffprobe (wait the first time, converts to "with stream info" afterwards)
```

Routing happens in `MediaSourceInterceptor.GetPlaybackMediaSources`; `allowMediaProbe = false` stops Jellyfin from probing the remote URL, so the client receives the media source and connects directly.

"Ready" means `RunTimeTicks > 0` **and** a resolved remote size. Those items take a dedicated fast path in the interceptor: no playback-policy resolution, no background-probe check, one inner call and return — so this path can neither run ffprobe nor hit the stream URL a second time.

## Live TV direct play

Off by default. When enabled, a `LiveTvChannel`'s media source is rewritten so the client connects to the tuner's upstream URL instead of a server-side stream:

```csharp
source.RequiresOpening   = false;
source.RequiresClosing   = false;
source.RequiresLooping   = false;
source.OpenToken         = null;
source.SupportsDirectPlay = true;
```

`Path`, `Protocol`, `IsRemote`, `IsInfiniteStream`, `Container` and `RequiredHttpHeaders` are left alone. This is the Jellyfin equivalent of [MediaInfoKeeper](https://github.com/honue/MediaInfoKeeper)'s Emby `SetDeviceSpecificData` postfix — except Jellyfin needs no IL patching, because every item (Live TV included) resolves through `IMediaSourceManager.GetPlaybackMediaSources`, which this plugin already decorates.

With `RequiresOpening` cleared, `PlaybackInfo` never calls `OpenLiveStream`, so no `LiveStreamId` and no `TranscodingUrl` are produced, and the server moves no bytes.

| Setting | Meaning | Default |
| :--- | :--- | :--- |
| Enable Live TV direct play | Master switch | off |
| Client blacklist | Substring match against `X-Emby-Client`, comma/semicolon/newline separated | empty |
| Also direct play HLS/DASH channels | Allow `.m3u8` / `.m3u` / `.mpd` sources | off |
| Keep browser clients on the server-side transcode path | Special-cases `Jellyfin Web` | on |

Why the browser branch exists: MediaInfoKeeper sets `IsRemote = false` + `Container = "hls"` for Emby Web. In Jellyfin those fields mean something different — `Container = "hls"` matches `StreamBuilder`'s `ManifestContainers` and therefore *blocks* DirectPlay. That is what a browser needs (CORS, mixed content and raw MPEG-TS all prevent direct play in a `<video>` tag), so the branch keeps the web client on the server-side HLS path instead of handing it an unplayable URL. Sources whose container is already `hls`/`applehttp`/`dash` are always skipped, because the core refuses DirectPlay for manifests for every client.

Known limitations:

- **Tuner accounting stops.** No `OpenLiveStream` means `TunerCount` limits, `GetLiveStreams`, active-stream counts and bandwidth stats no longer cover these clients. A direct-playing client plus a recording of the same channel will use two upstream connections.
- **Tuner request headers are not forwarded.** The M3U tuner always attaches a User-Agent (and an admin may configure Referer); a client fetching the URL directly sends neither. Upstreams that validate them return 403. Use the blacklist or the master switch to fall back.
- **`ForceRemoteSourceTranscoding` wins.** If the user permission is enabled, Jellyfin forces remote sources to transcode and direct play is defeated.
- **URL exposure.** The upstream URL (possibly containing account tokens) appears in the `PlaybackInfo` response, exactly as with MediaInfoKeeper.
- **Manifest channels are best-effort.** `.m3u8`/`.mpd` direct play depends on the container value the tuner produced, so verify it with a real client before relying on it.

---

## STRM 302 direct play

Off by default. When enabled, static stream requests for eligible `.strm` items — `/Videos|Audio/{itemId}/stream[.{container}]?static=true` — are answered with a `302` whose `Location` is the remote URL from the `.strm` file. The client then sends its Range request straight to Alist/OpenList/115/CDN, so media bytes no longer pass through Jellyfin.

```text
client ── PlaybackInfo ──▶ Jellyfin (Path = remote URL)
client ── /Videos/{id}/stream?static=true ──▶ Jellyfin
client ◀── 302 Location: https://remote/... ── Jellyfin
client ── GET https://remote/... (Range) ──▶ remote storage
```

Why not Emby's `DirectStreamUrl`: Jellyfin's `MediaSourceInfo` has no such field, and a `static=true` HTTP source is served by `GetStaticRemoteStreamResult`, which downloads and relays it server-side. This plugin therefore uses a global MVC action filter that returns the 302 before the action runs. No extra endpoint is added. Note that Jellyfin 12.x's `/Videos/{id}/stream` carries no `[Authorize]` attribute (confirmed by upstream issues), so this feature inherits the same reachability: a request with a valid item ID may receive a 302 to the remote URL.

`Jellyfin Web` standard DirectPlay already uses `MediaSourceInfo.Path` directly, so it is blacklisted by default; its fallback path stays on the server to avoid CORS, mixed-content and container issues in a browser.

| Setting | Meaning | Default |
| :--- | :--- | :--- |
| Enable STRM 302 direct play | Master switch | off |
| Client blacklist | Substring match against `X-Emby-Client`, comma/semicolon/newline separated | `Jellyfin Web` |
| Follow remote 302 to the final URL | HEAD (then a 0-1 Range GET on failure), 3 s timeout | on |
| Resolve timeout (seconds) | Final-URL probe only | 3 |
| Library path prefixes | One local `.strm` path prefix per line; empty = all libraries | empty |
| Client URL rewrites | One `from => to` rule per line; only the Location is rewritten | empty |
| Also redirect audio `.strm` | Applies to `/Audio/{id}/stream` | on |
| Also redirect HLS manifests | `.m3u8`/`.m3u`/`.mpd` are skipped by default | off |
| Require remote Range support | Fall back to the server when `Accept-Ranges: bytes` is absent | off |

Known limitations:

- **`static=true` only.** Transcoding, remuxing, HLS transcoding and embedded-subtitle extraction still read the remote through the server.
- **Signatures may be bound to IP/UA.** A 115/CDN signature tied to the server IP or UA rejects direct client access; `Follow302` resolves redirects but never re-signs.
- **Range depends on the remote.** Seeking fails when the remote does not support Range; enable "Require remote Range support" to fall back automatically.
- **Private-network sources need an allow-list.** When the `.strm` points at a LAN Alist (e.g. `192.168.x.x`), enable "Allow requests to private network addresses" if you want the follow-302 probe or Range verification; otherwise the plugin still redirects to the original URL but skips final-URL resolution.
- **URL exposure.** Both `PlaybackInfo.Path` and the 302 `Location` reveal the remote URL (possibly with a signature); this is inherent to client-side direct play.
- **Stream endpoints are anonymous in Jellyfin.** `/Videos|Audio/{id}/stream` has no `[Authorize]` in Jellyfin 12.x; this feature inherits that behavior and adds no authentication layer. A request with a valid item ID may receive a 302 to the remote URL, so do not treat a long-lived or replayable signature as access control.
- **Never write self-referential STRM.** The `.strm` content must be the original remote URL. A Jellyfin `/FastStrm` URL is rejected, otherwise the server would follow its own 302 and relay the media.

---

## Probe pacing (rate limiting)

Batch probing and on-import auto-probing fire back-to-back requests. On rate-limited cloud drives (115, Quark and friends) a concurrency cap alone is not enough — the request **rate** has to be paced too:

| Setting | Meaning | Default |
| :--- | :--- | :--- |
| Delay between probes (ms) | Minimum gap between two probe start times, 0 = unlimited | 0 |
| Probes per batch | Enter a cooldown after N consecutive probes, 0 = off | 0 |
| Batch cooldown (seconds) | How long a cooldown lasts, 0 = off | 0 |

Recommended for drives that trip rate limits: `1000 ~ 3000` ms plus a "50 probes / 30 s" cooldown. All three live in **Dashboard → Plugins → FastSTRM** and default to off, so upgrading changes nothing.

Pacing counts **items**, not individual HTTP requests, and only constrains start times — the probe concurrency setting still applies. The playback path (post-start probing and the start-up size lookup) is never paced, so playback stays instant.

With pacing on, the on-import queue drains more slowly; lower the import rate when adding whole seasons at once.

---

## Known trade-off

- **A `.strm` item with no runtime is not marked as watched.** Jellyfin treats "no runtime" as "finished": it sets `Played = true` and resets the position. While the duration is unknown, the plugin therefore stores the reported position and skips the completion update, so resume keeps working instead of being wiped on every progress report.
  Progress and resume are unaffected. Once a probe has stored the runtime, Jellyfin's normal completion tracking takes over again. For an item that never gets a runtime and has background probing disabled, `Played` / play count / last-played stay unchanged until a probe runs — run an incremental probe or enable background probing if you rely on those fields.

---

## Acknowledgements

Live TV direct play is a port of the idea implemented by [honue/MediaInfoKeeper](https://github.com/honue/MediaInfoKeeper).

---

Forked from [mmyysnd/Jellyfin-FastSTRM](https://github.com/mmyysnd/Jellyfin-FastSTRM); both projects are MIT licensed.

<p align="center">
  <b>English</b> · <a href="README.zh-CN.md">简体中文</a>
</p>
