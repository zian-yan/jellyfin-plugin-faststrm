export default function (view) {
    'use strict';

    var pluginId = 'a1b2c3d4-5678-9abc-def0-123456789abc';

    var STRINGS = {
        'summary.total': {
            zh: '.strm 媒体数量',
            zhHant: '.strm 媒體數量',
            en: '.strm items'
        },
        'summary.probed': {
            zh: '已有流信息',
            zhHant: '已有流資訊',
            en: 'With stream info'
        },
        'summary.unprobed': {
            zh: '缺少流信息',
            zhHant: '缺少流資訊',
            en: 'Missing stream info'
        },
        'summary.sizeMissing': {
            zh: '缺少文件大小',
            zhHant: '缺少檔案大小',
            en: 'Missing file size'
        },
        'probe.mode.incremental': {
            zh: '增量探测',
            zhHant: '增量探測',
            en: 'Incremental'
        },
        'probe.mode.full': {
            zh: '全量探测',
            zhHant: '全量探測',
            en: 'Full'
        },
        'probe.start': {
            zh: '启动预探测',
            zhHant: '啟動預探測',
            en: 'Start pre-probe'
        },
        'probe.stop': {
            zh: '停止',
            zhHant: '停止',
            en: 'Stop'
        },
        'probe.clear': {
            zh: '清除所有流信息',
            zhHant: '清除所有流資訊',
            en: 'Clear all stream info'
        },
        'clear.title': {
            zh: '清除所有流信息',
            zhHant: '清除所有流資訊',
            en: 'Clear all stream info'
        },
        'clear.warning': {
            zh: '将清空全部 .strm 条目的流信息（时长、音轨、视频轨、分辨率）以及已补全的文件大小，全部恢复到未探测状态。播放与续播不受影响，但时长和轨道信息需要重新探测才能恢复。此操作不可撤销，确定继续吗？',
            zhHant: '將清空全部 .strm 項目的流資訊（時長、音軌、視訊軌、解析度）以及已補齊的檔案大小，全部恢復到未探測狀態。播放與續播不受影響，但時長和軌道資訊需要重新探測才能恢復。此操作不可復原，確定繼續嗎？',
            en: 'This clears the stream info (duration, audio/video tracks, resolution) and the resolved file size of every .strm item, returning them all to the unprobed state. Playback and resume keep working, but duration and track details only come back after a new probe. This cannot be undone. Continue?'
        },
        'clear.failed': {
            zh: '无法启动清除：可能已有探测或清除任务在运行，请稍后再试。',
            zhHant: '無法啟動清除：可能已有探測或清除任務在執行，請稍後再試。',
            en: 'Unable to start the cleanup: another probe or cleanup task is running. Try again later.'
        },
        'clear.done': {
            zh: '已清除全部 .strm 的流信息与文件大小。',
            zhHant: '已清除全部 .strm 的流資訊與檔案大小。',
            en: 'Cleared the stream info and file size of every .strm item.'
        },
        'clear.starting': {
            zh: '正在清除，请稍候…',
            zhHant: '正在清除，請稍候…',
            en: 'Clearing, please wait…'
        },
        'status.state.Clearing': {
            zh: '清除中',
            zhHant: '清除中',
            en: 'Clearing'
        },
        'probe.currentItemLabel': {
            zh: '正在探测: ',
            zhHant: '正在探測: ',
            en: 'Probing: '
        },
        'status.prefix': {
            zh: '执行状态: ',
            zhHant: '執行狀態: ',
            en: 'Status: '
        },
        'status.state.Idle': {
            zh: '空闲',
            zhHant: '閒置',
            en: 'Idle'
        },
        'status.state.Running': {
            zh: '运行中',
            zhHant: '執行中',
            en: 'Running'
        },
        'status.state.Stopping': {
            zh: '停止中',
            zhHant: '停止中',
            en: 'Stopping'
        },
        'config.concurrency': {
            zh: '探测并发数',
            zhHant: '探測併發數',
            en: 'Probe concurrency'
        },
        'config.autoProbe': {
            zh: 'Strm入库自动探测',
            zhHant: 'Strm 入庫自動探測',
            en: 'Auto-probe STRM items on import'
        },
        'config.remoteSize': {
            zh: '补全远端文件大小',
            zhHant: '補齊遠端檔案大小',
            en: 'Fill in the remote file size'
        },
        'config.remoteSizeAlwaysOn': {
            zh: '（始终启用）',
            zhHant: '（始終啟用）',
            en: '(always on)'
        },
        'config.remoteSizeTimeout': {
            zh: '大小请求超时（秒）',
            zhHant: '大小請求逾時（秒）',
            en: 'Size request timeout (seconds)'
        },
        'config.probeInterval': {
            zh: '单文件探测间隔（毫秒）',
            zhHant: '單檔探測間隔（毫秒）',
            en: 'Delay between probes (ms)'
        },
        'config.probeBatchSize': {
            zh: '批次冷却数量（个）',
            zhHant: '批次冷卻數量（個）',
            en: 'Probes per batch'
        },
        'config.probeBatchPause': {
            zh: '批次冷却时长（秒）',
            zhHant: '批次冷卻時長（秒）',
            en: 'Batch cooldown (seconds)'
        },
        'config.probePacingHint': {
            zh: '0 表示不限制。易触发限流的网盘建议把间隔设为 1000~3000 毫秒，并按批次冷却。',
            zhHant: '0 表示不限制。易觸發限流的網盤建議把間隔設為 1000~3000 毫秒，並依批次冷卻。',
            en: '0 disables the limit. For rate-limited cloud drives, use 1000-3000 ms and add a batch cooldown.'
        },
        'config.allowPrivateNetworkTargets': {
            zh: '允许请求内网地址',
            zhHant: '允許請求內網位址',
            en: 'Allow requests to private network addresses'
        },
        'config.skipUnprobed': {
            zh: '未探测的 STRM 文件也跳过探测',
            zhHant: '未探測的 STRM 檔案也跳過探測',
            en: 'Also skip probing for unprobed STRM files'
        },
        'config.afterStartMode': {
            zh: '起播后策略',
            zhHant: '起播後策略',
            en: 'After start'
        },
        'config.afterStart.none': {
            zh: '不补探测（默认）',
            zhHant: '不補探測（預設）',
            en: 'No re-probe (default)'
        },
        'config.afterStart.background': {
            zh: '后台补探测',
            zhHant: '背景補探測',
            en: 'Re-probe in background'
        },
        'config.backgroundDelay': {
            zh: '补探测延迟（秒）',
            zhHant: '補探測延遲（秒）',
            en: 'Re-probe delay (seconds)'
        },
        'config.cancelOnStop': {
            zh: '播放停止后取消补探测',
            zhHant: '播放停止後取消補探測',
            en: 'Cancel re-probe when playback stops'
        },
        'liveTv.title': {
            zh: 'Live TV 直连',
            zhHant: 'Live TV 直連',
            en: 'Live TV direct play'
        },
        'liveTv.hint': {
            zh: '让第三方客户端直接拉取直播源，不经过 Jellyfin 中转。默认关闭，只影响 Live TV 频道。',
            zhHant: '讓第三方用戶端直接拉取直播源，不經過 Jellyfin 中轉。預設關閉，只影響 Live TV 頻道。',
            en: 'Let clients fetch the live source directly instead of relaying it through Jellyfin. Off by default; Live TV channels only.'
        },
        'liveTv.enable': {
            zh: '启用 Live TV 直连播放',
            zhHant: '啟用 Live TV 直連播放',
            en: 'Enable Live TV direct play'
        },
        'liveTv.blacklist': {
            zh: '客户端黑名单',
            zhHant: '用戶端黑名單',
            en: 'Client blacklist'
        },
        'liveTv.blacklistHint': {
            zh: '按 X-Emby-Client 做子串匹配（大小写不敏感），多个用逗号或分号分隔。留空表示所有客户端都直连。',
            zhHant: '依 X-Emby-Client 做子字串比對（大小寫不敏感），多個以逗號或分號分隔。留空表示所有用戶端都直連。',
            en: 'Substring match against X-Emby-Client (case-insensitive); separate entries with commas or semicolons. Empty means every client.'
        },
        'liveTv.manifest': {
            zh: 'HLS/DASH 频道（.m3u8/.mpd）也直连',
            zhHant: 'HLS/DASH 頻道（.m3u8/.mpd）也直連',
            en: 'Also direct play HLS/DASH channels (.m3u8/.mpd)'
        },
        'liveTv.webCompat': {
            zh: '浏览器客户端保持服务端转码链路',
            zhHant: '瀏覽器用戶端保持伺服器轉碼鏈路',
            en: 'Keep browser clients on the server-side transcode path'
        },
        'liveTv.riskHint': {
            zh: '直连后服务端不再开流：TunerCount 并发计数、活动流与带宽统计都不再覆盖这些客户端；tuner 配置的 UA/Referer 也不会透传，校验这些请求头的源会返回 403。',
            zhHant: '直連後伺服器不再開流：TunerCount 併發計數、活動流與頻寬統計都不再涵蓋這些用戶端；tuner 設定的 UA/Referer 也不會轉送，會校驗這些標頭的源將回應 403。',
            en: 'With direct play the server no longer opens the stream: TunerCount limits, active-stream and bandwidth stats stop covering these clients, and the tuner UA/Referer headers are not forwarded, so upstreams that validate them return 403.'
        },
        'strm302.title': {
            zh: 'STRM 302 直连',
            zhHant: 'STRM 302 直連',
            en: 'STRM 302 direct play'
        },
        'strm302.hint': {
            zh: '对可直放的 .strm 条目，把客户端的静态取流请求 302 到远端地址，媒体流量不再经过 Jellyfin。默认关闭。',
            zhHant: '對可直放的 .strm 條目，把用戶端的靜態取流請求 302 到遠端位址，媒體流量不再經過 Jellyfin。預設關閉。',
            en: 'Answer static .strm stream requests with a 302 to the remote URL so media bytes no longer pass through Jellyfin. Off by default.'
        },
        'strm302.enable': {
            zh: '启用 STRM 302 直连',
            zhHant: '啟用 STRM 302 直連',
            en: 'Enable STRM 302 direct play'
        },
        'strm302.blacklist': {
            zh: '客户端黑名单',
            zhHant: '用戶端黑名單',
            en: 'Client blacklist'
        },
        'strm302.blacklistHint': {
            zh: '按 X-Emby-Client 做子串匹配（大小写不敏感），多个用逗号或分号分隔。默认 Jellyfin Web 继续走服务端链路。',
            zhHant: '依 X-Emby-Client 做子字串比對（大小寫不敏感），多個以逗號或分號分隔。預設 Jellyfin Web 繼續走伺服器鏈路。',
            en: 'Substring match against X-Emby-Client (case-insensitive); separate entries with commas or semicolons. Jellyfin Web stays on the server path by default.'
        },
        'strm302.follow': {
            zh: '跟随远端 302 解析最终地址',
            zhHant: '跟隨遠端 302 解析最終位址',
            en: 'Follow remote 302 to the final URL'
        },
        'strm302.timeout': {
            zh: '解析超时（秒）',
            zhHant: '解析逾時（秒）',
            en: 'Resolve timeout (seconds)'
        },
        'strm302.prefixes': {
            zh: '生效的 .strm 库路径前缀',
            zhHant: '生效的 .strm 庫路徑前綴',
            en: 'Library path prefixes for .strm items'
        },
        'strm302.prefixesHint': {
            zh: '每行一个本地路径前缀，如 /media/cloud。留空表示所有 .strm 库。',
            zhHant: '每行一個本地位址前綴，如 /media/cloud。留空表示所有 .strm 庫。',
            en: 'One local path prefix per line, e.g. /media/cloud. Empty means every .strm library.'
        },
        'strm302.rewrites': {
            zh: '客户端地址重写',
            zhHant: '用戶端位址重寫',
            en: 'Client URL rewrites'
        },
        'strm302.rewritesHint': {
            zh: '每行一条「原前缀 => 新前缀」，例如 http://alist:5244 => https://alist.example.com。只改 302 的 Location，不改服务端探测地址。',
            zhHant: '每行一條「原前綴 => 新前綴」，例如 http://alist:5244 => https://alist.example.com。只改 302 的 Location，不改伺服器探測位址。',
            en: 'One "from => to" rule per line, e.g. http://alist:5244 => https://alist.example.com. Only the 302 Location is rewritten; the server probe URL stays unchanged.'
        },
        'strm302.audio': {
            zh: '音乐 .strm 也直连',
            zhHant: '音樂 .strm 也直連',
            en: 'Also redirect audio .strm streams'
        },
        'strm302.manifest': {
            zh: 'HLS 清单（.m3u8/.mpd）也直连',
            zhHant: 'HLS 清單（.m3u8/.mpd）也直連',
            en: 'Also redirect HLS manifests (.m3u8/.mpd)'
        },
        'strm302.requireRange': {
            zh: '远端必须支持 Range 才直连',
            zhHant: '遠端必須支援 Range 才直連',
            en: 'Only redirect when the remote supports Range'
        },
        'strm302.publishResolvedUrl': {
            zh: '把解析后的直链写进播放信息',
            zhHant: '把解析後的直連位址寫進播放資訊',
            en: 'Publish the resolved direct URL in PlaybackInfo'
        },
        'strm302.publishResolvedUrlHint': {
            zh: '直接播放型客户端（Infuse、SenPlayer、VidHub 等）读的是 PlaybackInfo 里的 Path，不会请求 /Videos/{id}/stream，302 对它们无效。开启后 Path 会写成解析到的最终地址，少一跳；解析失败或超时一律退回 .strm 里的原始地址。内网源需同时开启「允许请求内网地址」。',
            zhHant: '直接播放型用戶端（Infuse、SenPlayer、VidHub 等）讀的是 PlaybackInfo 裡的 Path，不會請求 /Videos/{id}/stream，302 對它們無效。開啟後 Path 會寫成解析到的最終位址，少一跳；解析失敗或逾時一律退回 .strm 裡的原始位址。內網來源需同時開啟「允許請求內網位址」。',
            en: 'Direct-play clients (Infuse, SenPlayer, VidHub, ...) read Path from PlaybackInfo and never call /Videos/{id}/stream, so the 302 never reaches them. When enabled, Path becomes the resolved final address (one hop fewer); failures and timeouts always fall back to the raw .strm URL. LAN sources also need "Allow requests to private network addresses".'
        },
        'strm302.proxy': {
            zh: '代理取流（诊断模式，所有字节经过服务器）',
            zhHant: '代理取流（診斷模式，所有位元組經過伺服器）',
            en: 'Proxy the stream (diagnostic mode, all bytes through the server)'
        },
        'strm302.proxyHint': {
            zh: '开启后不再返回 302：PlaybackInfo 的 Path 会指回本服务器的 /Videos/{id}/stream（带 faststrm_proxy=1 标记），插件的过滤器把请求（含 Range）转发给远端并把响应原样回传，同时逐条记录 method / Range / If-Range / StartTimeTicks / 状态码 / 长度 / 耗时。标记保证请求绝不回落到原生取流（避免自环），代理不了时直接 502。媒体字节会走服务器带宽，诊断完请关掉。',
            zhHant: '開啟後不再回 302：PlaybackInfo 的 Path 會指回本伺服器的 /Videos/{id}/stream（帶 faststrm_proxy=1 標記），插件的過濾器把請求（含 Range）轉發給遠端並把回應原樣回傳，同時逐條記錄 method / Range / If-Range / StartTimeTicks / 狀態碼 / 長度 / 耗時。標記保證請求絕不回落到原生取流（避免自環），代理不了時直接 502。媒體位元組會走伺服器頻寬，診斷完請關掉。',
            en: 'When enabled the plugin stops returning 302: PlaybackInfo Path points back at this server (/Videos/{id}/stream with a faststrm_proxy=1 marker), the filter forwards the request (including Range) upstream and mirrors the response, logging method / Range / If-Range / StartTimeTicks / status / length / elapsed for every request. The marker guarantees the request never falls back to the native path (no loop); unproxyable requests answer 502 instead. Media bytes go through the server, so turn it off when done.'
        },
        'strm302.requireStatic': {
            zh: '只处理 static=true 的取流请求（旧行为）',
            zhHant: '只處理 static=true 的取流請求（舊行為）',
            en: 'Only redirect static=true stream requests (legacy behaviour)'
        },
        'strm302.requireStaticHint': {
            zh: '默认关闭：和 MediaWarp 一样，只要是对 .strm 条目的取流请求（/stream、/stream.xxx、/original、HEAD）就直接 302，不看 static 参数。开启后回到旧行为，只处理 static=true，其余请求交给 Jellyfin 服务端中转（会让服务端去远端拉数据，第三方客户端容易长时间加载）。',
            zhHant: '預設關閉：和 MediaWarp 一樣，只要是對 .strm 項目的取流請求（/stream、/stream.xxx、/original、HEAD）就直接 302，不看 static 參數。開啟後回到舊行為，只處理 static=true，其餘請求交給 Jellyfin 伺服器轉發（會讓伺服器去遠端拉資料，第三方用戶端容易長時間載入）。',
            en: 'Off by default: like MediaWarp, every media-stream request for a .strm item (/stream, /stream.xxx, /original, HEAD) is redirected without looking at static. Enabling it restores the old behaviour — only static=true is redirected and everything else falls back to Jellyfin\u2019s server-side relay, which pulls the remote file and makes third-party clients load for a long time.'
        },
        'strm302.riskHint': {
            zh: '只在 static=true 的请求上生效；转码、内嵌字幕抽取、黑名单客户端与解析失败都会回退服务端。Jellyfin 12.x 的取流端点本身没有 [Authorize]，302 继承同样的可达性，请勿把远端签名当作访问控制。内网源需同时开启「允许请求内网地址」才能跟随 302/校验 Range。',
            zhHant: '只在 static=true 的請求上生效；轉碼、內嵌字幕擷取、黑名單用戶端與解析失敗都會回退伺服器。Jellyfin 12.x 的取流端點本身沒有 [Authorize]，302 繼承同樣的可達性，請勿把遠端簽名當作存取控制。內網源需同時開啟「允許請求內網位址」才能跟隨 302/校驗 Range。',
            en: 'Only static=true requests are redirected; transcoding, embedded-subtitle extraction, blacklisted clients and failed resolution fall back to the server. Jellyfin 12.x stream endpoints have no [Authorize]; the 302 inherits the same reachability, so do not treat remote signatures as access control. LAN sources also need "Allow requests to private network addresses" for follow-302 or Range verification.'
        },
        'subtitleBlock.title': {
            zh: '客户端字幕限制',
            zhHant: '用戶端字幕限制',
            en: 'Per-client subtitle limit'
        },
        'subtitleBlock.blacklist': {
            zh: '禁止获取字幕的客户端',
            zhHant: '禁止取得字幕的用戶端',
            en: 'Clients that must not receive subtitles'
        },
        'subtitleBlock.hint': {
            zh: '按 X-Emby-Client / User-Agent 子串匹配，逗号、分号或换行分隔。命中的客户端在 PlaybackInfo 里看不到任何字幕轨道，字幕接口也直接返回 403，服务端不会再为它用 ffmpeg 去远端抽字幕（对 .strm 来说等于把整个文件拉一遍）。留空 = 不限制。代价是这些客户端会完全没有字幕。',
            zhHant: '按 X-Emby-Client / User-Agent 子字串比對，逗號、分號或換行分隔。命中的用戶端在 PlaybackInfo 裡看不到任何字幕軌，字幕介面也直接回 403，伺服器不會再為它用 ffmpeg 去遠端抽字幕（對 .strm 來說等於把整個檔案拉一遍）。留空 = 不限制。代價是這些用戶端會完全沒有字幕。',
            en: 'Substring match against X-Emby-Client / User-Agent, comma/semicolon/newline separated. Matching clients see no subtitle streams in PlaybackInfo and get 403 from the subtitle endpoints, so the server never runs ffmpeg against the remote URL for them (for .strm that means pulling the whole file). Empty = no limit. The trade-off is that those clients get no subtitles at all.'
        },
        'userPolicy.title': {
            zh: '按用户播放策略',
            zhHant: '依使用者播放策略',
            en: 'Per-user playback policy'
        },
        'userPolicy.empty': {
            zh: '暂无用户级配置，所有用户继承全局策略。',
            zhHant: '尚無使用者層級設定，所有使用者皆沿用全域策略。',
            en: 'No per-user settings yet. All users inherit the global policy.'
        },
        'userPolicy.user': {
            zh: '用户',
            zhHant: '使用者',
            en: 'User'
        },
        'userPolicy.mode': {
            zh: '播放策略',
            zhHant: '播放策略',
            en: 'Playback policy'
        },
        'userPolicy.add': {
            zh: '添加',
            zhHant: '新增',
            en: 'Add'
        },
        'userPolicy.deletedUser': {
            zh: '已删除的用户 ({0})',
            zhHant: '已刪除的使用者 ({0})',
            en: 'Deleted user ({0})'
        },
        'userPolicy.summary': {
            zh: '已配置 {0} 个用户，{1} 个用户继承全局',
            zhHant: '已設定 {0} 位使用者，{1} 位沿用全域',
            en: '{0} configured, {1} inheriting the global policy'
        },
        'userPolicy.inheritGlobal': {
            zh: '继承全局 ({0}s)',
            zhHant: '沿用全域 ({0}s)',
            en: 'Inherit global ({0}s)'
        },
        'userPolicy.remove': {
            zh: '移除',
            zhHant: '移除',
            en: 'Remove'
        },
        'userPolicy.allConfigured': {
            zh: '所有用户均已配置',
            zhHant: '所有使用者皆已設定',
            en: 'All users are already configured'
        },
        'userPolicy.noUsers': {
            zh: '无可用用户',
            zhHant: '無可用使用者',
            en: 'No users available'
        },
        'userPolicy.usersLoadFailed': {
            zh: '无法读取用户列表，现有用户策略保持不变',
            zhHant: '無法讀取使用者清單，現有使用者策略維持不變',
            en: 'Unable to load the user list. Existing per-user policies are unchanged.'
        },
        'policyMode.Inherit': {
            zh: '继承全局',
            zhHant: '沿用全域',
            en: 'Inherit global'
        },
        'policyMode.InstantNoProbe': {
            zh: '跳过探测 · 不补探测',
            zhHant: '跳過探測 · 不補探測',
            en: 'Skip probe · no re-probe'
        },
        'policyMode.InstantBackgroundProbe': {
            zh: '跳过探测 · 后台补探测',
            zhHant: '跳過探測 · 背景補探測',
            en: 'Skip probe · re-probe in background'
        },
        'policyMode.OfficialProbe': {
            zh: '不跳过探测（官方 ffprobe）',
            zhHant: '不跳過探測（官方 ffprobe）',
            en: 'Do not skip probe (official ffprobe)'
        },
        'common.save': {
            zh: '保存',
            zhHant: '儲存',
            en: 'Save'
        }
    };

    var LANG_HANS = 'zh';
    var LANG_HANT = 'zhHant';
    var LANG_EN = 'en';

    function detectLanguage() {
        var signals = [];

        var docLang = document.documentElement.getAttribute('lang');
        if (docLang) {
            signals.push(docLang);
        }

        try {
            if (window.Globalize && window.Globalize.culture) {
                var cultureName = window.Globalize.culture().name;
                if (cultureName) {
                    signals.push(cultureName);
                }
            }
        } catch (e) {
        }

        if (!signals.length) {
            try {
                if (navigator.language) {
                    signals.push(navigator.language);
                }
            } catch (e2) {
            }
        }

        var matched = null;
        for (var i = 0; i < signals.length; i++) {
            var code = String(signals[i]).toLowerCase().replace(/_/g, '-');
            if (code.indexOf('zh') !== 0 && code.indexOf('chinese') === -1) {
                continue;
            }

            var isHant = code.indexOf('hant') !== -1
                || code.indexOf('-tw') !== -1
                || code.indexOf('-hk') !== -1
                || code.indexOf('-mo') !== -1;
            if (isHant) {
                return LANG_HANT;
            }
            matched = LANG_HANS;
        }

        return matched || LANG_EN;
    }

    var currentLanguage = detectLanguage();

    function t(key) {
        var entry = STRINGS[key];
        var text = entry ? (entry[currentLanguage] || entry.zh) : null;
        if (text === null || text === undefined) {
            text = key;
        }

        for (var i = 1; i < arguments.length; i++) {
            text = text.replace('{' + (i - 1) + '}', arguments[i]);
        }
        return text;
    }

    function applyTranslations() {
        var nodes = view.querySelectorAll('[data-i18n]');
        for (var i = 0; i < nodes.length; i++) {
            var node = nodes[i];
            var entry = STRINGS[node.getAttribute('data-i18n')];
            if (!entry) {
                continue;
            }
            node.textContent = entry[currentLanguage] || entry.zh;
        }
    }

    applyTranslations();

    var lblTotal = view.querySelector('#lblSummaryTotal');
    var lblProbed = view.querySelector('#lblSummaryProbed');
    var lblUnprobed = view.querySelector('#lblSummaryUnprobed');
    var lblSizeMissing = view.querySelector('#lblSummarySizeMissing');
    var selectMode = view.querySelector('#selectProbeMode');
    var btnStart = view.querySelector('#btnStartProbe');
    var btnStop = view.querySelector('#btnStopProbe');
    var btnClearStreamInfo = view.querySelector('#btnClearStreamInfo');
    var lblTaskState = view.querySelector('#lblTaskState');
    var progressBar = view.querySelector('#probeProgressBar');
    var lblCurrentItem = view.querySelector('#lblCurrentItem');
    var chkAutoProbe = view.querySelector('#chkEnableAutoProbe');
    var chkEnableIsoProbe = view.querySelector('#chkEnableIsoProbe');
    var txtIsoProbeTimeout = view.querySelector('#txtIsoProbeTimeout');
    var txtIsoProbeMaxDownload = view.querySelector('#txtIsoProbeMaxDownload');
    var txtProbeConcurrency = view.querySelector('#txtProbeConcurrency');
    var txtRemoteSizeTimeout = view.querySelector('#txtRemoteSizeTimeout');
    var txtProbeIntervalMs = view.querySelector('#txtProbeIntervalMs');
    var txtProbeBatchSize = view.querySelector('#txtProbeBatchSize');
    var txtProbeBatchPauseSeconds = view.querySelector('#txtProbeBatchPauseSeconds');
    var chkAllowPrivateNetworkTargets = view.querySelector('#chkAllowPrivateNetworkTargets');
    var chkSkipProbeForUnprobed = view.querySelector('#chkSkipProbeForUnprobedStrm');
    var selectUnprobedPlaybackMode = view.querySelector('#selectUnprobedPlaybackMode');
    var txtBackgroundProbeDelay = view.querySelector('#txtBackgroundProbeDelay');
    var backgroundProbeDelayContainer = view.querySelector('#backgroundProbeDelayContainer');
    var chkCancelProbeOnPlaybackStop = view.querySelector('#chkCancelProbeOnPlaybackStop');
    var cancelProbeOnStopContainer = view.querySelector('#cancelProbeOnStopContainer');
    var chkEnableLiveTvDirectPlay = view.querySelector('#chkEnableLiveTvDirectPlay');
    var liveTvDirectPlayOptions = view.querySelector('#liveTvDirectPlayOptions');
    var txtLiveTvDirectPlayClientBlacklist = view.querySelector('#txtLiveTvDirectPlayClientBlacklist');
    var chkLiveTvDirectPlayIncludeManifest = view.querySelector('#chkLiveTvDirectPlayIncludeManifest');
    var chkLiveTvDirectPlayWebCompat = view.querySelector('#chkLiveTvDirectPlayWebCompat');
    var chkEnableStrmDirectRedirect = view.querySelector('#chkEnableStrmDirectRedirect');
    var strmDirectRedirectOptions = view.querySelector('#strmDirectRedirectOptions');
    var txtStrmDirectRedirectClientBlacklist = view.querySelector('#txtStrmDirectRedirectClientBlacklist');
    var chkStrmDirectRedirectFollow302 = view.querySelector('#chkStrmDirectRedirectFollow302');
    var txtStrmDirectRedirectTimeout = view.querySelector('#txtStrmDirectRedirectTimeout');
    var txtStrmDirectRedirectLibraryPrefixes = view.querySelector('#txtStrmDirectRedirectLibraryPrefixes');
    var txtStrmDirectRedirectUrlRewrites = view.querySelector('#txtStrmDirectRedirectUrlRewrites');
    var chkStrmDirectRedirectIncludeAudio = view.querySelector('#chkStrmDirectRedirectIncludeAudio');
    var chkStrmDirectRedirectIncludeManifest = view.querySelector('#chkStrmDirectRedirectIncludeManifest');
    var chkStrmDirectRedirectRequireRange = view.querySelector('#chkStrmDirectRedirectRequireRange');
    var chkStrmDirectRedirectPublishResolvedUrl = view.querySelector('#chkStrmDirectRedirectPublishResolvedUrl');
    var chkStrmDirectRedirectProxy = view.querySelector('#chkStrmDirectRedirectProxy');
    var chkStrmDirectRedirectRequireStatic = view.querySelector('#chkStrmDirectRedirectRequireStatic');
    var txtSubtitleStreamClientBlacklist = view.querySelector('#txtSubtitleStreamClientBlacklist');
    var form = view.querySelector('.fastStrmConfigurationForm');

    var userPolicyRows = view.querySelector('#userPolicyRows');
    var userPolicyEmpty = view.querySelector('#userPolicyEmpty');
    var lblUserPolicySummary = view.querySelector('#lblUserPolicySummary');
    var selectAddUser = view.querySelector('#selectAddUserPolicyUser');
    var selectAddMode = view.querySelector('#selectAddUserPolicyMode');
    var txtAddDelay = view.querySelector('#txtAddUserPolicyDelay');
    var btnAddUserPolicy = view.querySelector('#btnAddUserPolicy');

    var pollTimer = null;
    var summaryRetryTimer = null;
    var visible = false;
    var clearRequested = false;

    var userPolicies = [];
    var users = [];
    var globalDelaySeconds = 5;

    var policyModeOrder = ['Inherit', 'InstantNoProbe', 'InstantBackgroundProbe', 'OfficialProbe'];

    var policyModeLabels = {};
    policyModeOrder.forEach(function (mode) {
        policyModeLabels[mode] = t('policyMode.' + mode);
    });

    function apiGet(path) {
        return ApiClient.ajax({ url: ApiClient.getUrl(path), type: 'GET', dataType: 'json' });
    }

    function apiPost(path) {
        return ApiClient.ajax({ url: ApiClient.getUrl(path), type: 'POST' });
    }

    function confirmDanger(message, title) {
        if (window.Dashboard && typeof window.Dashboard.confirm === 'function') {
            return window.Dashboard.confirm(message, title);
        }
        return Promise.resolve(window.confirm(title + '\n\n' + message));
    }

    function alertDialog(message, title) {
        if (window.Dashboard && typeof window.Dashboard.alert === 'function') {
            window.Dashboard.alert(message, title);
            return;
        }
        window.alert(message);
    }

    function clampDelaySeconds(value) {
        var seconds = parseInt(value, 10);
        if (isNaN(seconds)) {
            return 5;
        }
        return Math.min(3600, Math.max(0, seconds));
    }

    function clampConcurrency(value) {
        var limit = parseInt(value, 10);
        if (isNaN(limit)) {
            return 1;
        }
        return Math.min(16, Math.max(1, limit));
    }

    function clampRemoteSizeTimeout(value) {
        var seconds = parseInt(value, 10);
        if (isNaN(seconds)) {
            return 10;
        }
        return Math.min(60, Math.max(1, seconds));
    }

    function clampIsoProbeTimeout(value) {
        var seconds = parseInt(value, 10);
        if (isNaN(seconds)) {
            return 120;
        }
        return Math.min(600, Math.max(15, seconds));
    }

    function clampIsoProbeMaxDownload(value) {
        var megabytes = parseInt(value, 10);
        if (isNaN(megabytes)) {
            return 16;
        }
        return Math.min(256, Math.max(4, megabytes));
    }

    function clampStrmRedirectTimeout(value) {
        var seconds = parseInt(value, 10);
        if (isNaN(seconds)) {
            return 3;
        }
        return Math.min(10, Math.max(1, seconds));
    }

    function parseNonNegativeInt(value, max) {
        var parsed = parseInt(value, 10);
        if (isNaN(parsed) || parsed < 0) {
            return 0;
        }
        return Math.min(max, parsed);
    }

    function clampProbeIntervalMs(value) {
        return parseNonNegativeInt(value, 60000);
    }

    function clampProbeBatchSize(value) {
        return parseNonNegativeInt(value, 2000);
    }

    function clampProbeBatchPauseSeconds(value) {
        return parseNonNegativeInt(value, 3600);
    }

    function policyKey(userId) {
        return String(userId).toLowerCase();
    }

    function updateUnprobedPlaybackState() {
        var instantPlayback = chkSkipProbeForUnprobed.checked;
        var backgroundProbe = instantPlayback && selectUnprobedPlaybackMode.value === 'Background';

        selectUnprobedPlaybackMode.disabled = !instantPlayback;
        txtBackgroundProbeDelay.disabled = !backgroundProbe;
        chkCancelProbeOnPlaybackStop.disabled = !backgroundProbe;
        backgroundProbeDelayContainer.style.opacity = backgroundProbe ? '1' : '0.5';
        cancelProbeOnStopContainer.style.opacity = backgroundProbe ? '1' : '0.5';
    }

    function updateLiveTvDirectPlayState() {
        var enabled = chkEnableLiveTvDirectPlay.checked;

        txtLiveTvDirectPlayClientBlacklist.disabled = !enabled;
        chkLiveTvDirectPlayIncludeManifest.disabled = !enabled;
        chkLiveTvDirectPlayWebCompat.disabled = !enabled;
        liveTvDirectPlayOptions.style.opacity = enabled ? '1' : '0.5';
    }

    function updateStrmDirectRedirectState() {
        var enabled = chkEnableStrmDirectRedirect.checked;
        var follow = enabled && chkStrmDirectRedirectFollow302.checked;

        txtStrmDirectRedirectClientBlacklist.disabled = !enabled;
        chkStrmDirectRedirectFollow302.disabled = !enabled;
        txtStrmDirectRedirectTimeout.disabled = !follow;
        txtStrmDirectRedirectLibraryPrefixes.disabled = !enabled;
        txtStrmDirectRedirectUrlRewrites.disabled = !enabled;
        chkStrmDirectRedirectIncludeAudio.disabled = !enabled;
        chkStrmDirectRedirectIncludeManifest.disabled = !enabled;
        chkStrmDirectRedirectRequireRange.disabled = !follow;
        chkStrmDirectRedirectPublishResolvedUrl.disabled = !enabled;
        chkStrmDirectRedirectProxy.disabled = !enabled;
        chkStrmDirectRedirectRequireStatic.disabled = !enabled;
        strmDirectRedirectOptions.style.opacity = enabled ? '1' : '0.5';
    }

    function findUserName(userId) {
        var key = policyKey(userId);
        for (var i = 0; i < users.length; i++) {
            if (policyKey(users[i].Id) === key) {
                return users[i].Name;
            }
        }

        return users.length
            ? t('userPolicy.deletedUser', String(userId).substring(0, 8))
            : String(userId).substring(0, 8);
    }

    function updatePolicySummary() {
        var configured = 0;
        for (var i = 0; i < userPolicies.length; i++) {
            if (userPolicies[i].Mode !== 'Inherit') {
                configured++;
            }
        }

        var inherited = Math.max(0, users.length - configured);
        lblUserPolicySummary.textContent = t('userPolicy.summary', configured, inherited);
    }

    function syncRowState(policy, modeSelect, delayInput) {
        var background = policy.Mode === 'InstantBackgroundProbe';
        delayInput.disabled = !background;
        delayInput.style.opacity = background ? '1' : '0.45';
        modeSelect.title = policyModeLabels[policy.Mode] || '';

        if (!background) {
            delayInput.value = '';
        }
    }

    function createPolicyRow(policy) {
        var row = document.createElement('div');
        row.style.cssText = 'display: grid; grid-template-columns: minmax(0, 1.1fr) minmax(0, 1.6fr) minmax(0, 0.9fr) auto;'
            + ' gap: 0.6em; align-items: center;';

        var nameCell = document.createElement('div');
        nameCell.textContent = findUserName(policy.UserId);
        nameCell.title = String(policy.UserId);
        nameCell.style.cssText = 'font-size: 0.9em; white-space: nowrap; overflow: hidden; text-overflow: ellipsis;';

        var modeSelect = document.createElement('select');
        modeSelect.className = 'emby-select fsrm-control fsrm-control-sm';
        modeSelect.style.cssText = 'margin: 0;';
        policyModeOrder.forEach(function (mode) {
            var option = document.createElement('option');
            option.value = mode;
            option.textContent = policyModeLabels[mode];
            modeSelect.appendChild(option);
        });
        modeSelect.value = policyModeLabels[policy.Mode] ? policy.Mode : 'Inherit';

        var delayInput = document.createElement('input');
        delayInput.type = 'number';
        delayInput.min = '0';
        delayInput.max = '3600';
        delayInput.step = '1';
        delayInput.className = 'emby-input fsrm-control fsrm-control-sm';
        delayInput.style.cssText = 'margin: 0;';
        delayInput.placeholder = t('userPolicy.inheritGlobal', globalDelaySeconds);
        delayInput.value = policy.BackgroundProbeDelaySeconds === null
            || policy.BackgroundProbeDelaySeconds === undefined
            ? ''
            : String(policy.BackgroundProbeDelaySeconds);

        var removeBtn = document.createElement('button');
        removeBtn.type = 'button';
        removeBtn.className = 'raised';
        removeBtn.style.cssText = 'margin: 0; min-height: 36px; min-width: 72px;';
        removeBtn.textContent = t('userPolicy.remove');

        modeSelect.addEventListener('change', function () {
            policy.Mode = modeSelect.value;
            if (policy.Mode !== 'InstantBackgroundProbe') {
                policy.BackgroundProbeDelaySeconds = null;
            }
            syncRowState(policy, modeSelect, delayInput);
            updatePolicySummary();
        });

        delayInput.addEventListener('change', function () {
            if (delayInput.value === '') {
                policy.BackgroundProbeDelaySeconds = null;
                return;
            }

            policy.BackgroundProbeDelaySeconds = clampDelaySeconds(delayInput.value);
            delayInput.value = String(policy.BackgroundProbeDelaySeconds);
        });

        removeBtn.addEventListener('click', function () {
            userPolicies = userPolicies.filter(function (item) {
                return policyKey(item.UserId) !== policyKey(policy.UserId);
            });
            renderUserPolicies();
        });

        syncRowState(policy, modeSelect, delayInput);

        row.appendChild(nameCell);
        row.appendChild(modeSelect);
        row.appendChild(delayInput);
        row.appendChild(removeBtn);
        return row;
    }

    function renderAddUserOptions() {
        var configured = {};
        userPolicies.forEach(function (policy) {
            configured[policyKey(policy.UserId)] = true;
        });

        var available = users.filter(function (user) {
            return !configured[policyKey(user.Id)];
        });

        selectAddUser.innerHTML = '';
        if (!available.length) {
            var placeholder = document.createElement('option');
            placeholder.value = '';
            placeholder.textContent = users.length ? t('userPolicy.allConfigured') : t('userPolicy.noUsers');
            selectAddUser.appendChild(placeholder);
            selectAddUser.disabled = true;
            btnAddUserPolicy.disabled = true;
            return;
        }

        available.forEach(function (user) {
            var option = document.createElement('option');
            option.value = user.Id;
            option.textContent = user.Name;
            selectAddUser.appendChild(option);
        });

        selectAddUser.disabled = false;
        btnAddUserPolicy.disabled = false;
    }

    function renderUserPolicies() {
        userPolicyRows.innerHTML = '';
        userPolicyEmpty.style.display = userPolicies.length ? 'none' : 'block';

        userPolicies.forEach(function (policy) {
            userPolicyRows.appendChild(createPolicyRow(policy));
        });

        renderAddUserOptions();
        updatePolicySummary();
    }

    function collectUserPolicies() {
        var result = [];
        userPolicies.forEach(function (policy) {
            if (!policy.Mode || policy.Mode === 'Inherit') {
                return;
            }

            result.push({
                UserId: policy.UserId,
                Mode: policy.Mode,
                BackgroundProbeDelaySeconds: policy.Mode === 'InstantBackgroundProbe'
                    && policy.BackgroundProbeDelaySeconds !== null
                    && policy.BackgroundProbeDelaySeconds !== undefined
                    ? clampDelaySeconds(policy.BackgroundProbeDelaySeconds)
                    : null
            });
        });
        return result;
    }

    function normalizePolicies(raw) {
        if (!raw || !raw.length) {
            return [];
        }

        var seen = {};
        var result = [];
        for (var i = 0; i < raw.length; i++) {
            var item = raw[i];
            if (!item || !item.UserId) {
                continue;
            }

            var key = policyKey(item.UserId);
            if (seen[key]) {
                continue;
            }
            seen[key] = true;

            result.push({
                UserId: item.UserId,
                Mode: policyModeLabels[item.Mode] ? item.Mode : 'Inherit',
                BackgroundProbeDelaySeconds: item.BackgroundProbeDelaySeconds === null
                    || item.BackgroundProbeDelaySeconds === undefined
                    ? null
                    : item.BackgroundProbeDelaySeconds
            });
        }
        return result;
    }

    function loadUsers() {
        return ApiClient.getUsers().then(function (list) {
            users = (list || []).map(function (user) {
                return { Id: user.Id, Name: user.Name || String(user.Id) };
            });
            renderUserPolicies();
        }).catch(function () {
            lblUserPolicySummary.textContent = t('userPolicy.usersLoadFailed');
            btnAddUserPolicy.disabled = true;
            selectAddUser.disabled = true;
        });
    }

    function loadSummary(forceRefresh) {
        return apiGet('FastStrm/Summary' + (forceRefresh ? '?refresh=true' : '')).then(function (data) {
            lblTotal.textContent = data.Total;
            lblProbed.textContent = data.Probed;
            lblUnprobed.textContent = data.Unprobed;
            lblSizeMissing.textContent = data.SizeMissing === undefined || data.SizeMissing === null
                ? '-'
                : data.SizeMissing;

            if (!forceRefresh && data.Total === 0 && !summaryRetryTimer) {
                summaryRetryTimer = setTimeout(function () {
                    summaryRetryTimer = null;
                    loadSummary();
                }, 1500);
            }
        }).catch(function () {
        });
    }

    function loadStatus() {
        return apiGet('FastStrm/Probe/Status').then(function (data) {
            var stateText = STRINGS['status.state.' + data.State] ? t('status.state.' + data.State) : data.State;
            lblTaskState.textContent = stateText;
            lblCurrentItem.textContent = data.CurrentItem || '-';

            var pct = data.Total > 0 ? Math.round((data.Processed / data.Total) * 100) : 0;
            progressBar.style.width = pct + '%';

            if (data.State === 'Running' || data.State === 'Stopping' || data.State === 'Clearing') {
                btnStart.style.display = 'none';
                btnStop.style.display = 'inline-flex';
                btnClearStreamInfo.disabled = true;
                scheduleNextPoll();
            } else {
                btnStart.style.display = 'inline-flex';
                btnStop.style.display = 'none';
                btnClearStreamInfo.disabled = false;
                stopPolling();

                loadSummary(true);
                if (!summaryRetryTimer) {
                    summaryRetryTimer = setTimeout(function () {
                        summaryRetryTimer = null;
                        loadSummary();
                    }, 1200);
                }

                if (clearRequested) {
                    clearRequested = false;
                    alertDialog(t('clear.done'), t('clear.title'));
                }
            }
        });
    }

    function loadConfig() {
        return ApiClient.getPluginConfiguration(pluginId).then(function (config) {
            chkAutoProbe.checked = config.EnableAutoProbe;
            chkEnableIsoProbe.checked = config.EnableIsoProbe === true;
            txtIsoProbeTimeout.value = clampIsoProbeTimeout(config.IsoProbeTimeoutSeconds);
            txtIsoProbeMaxDownload.value = clampIsoProbeMaxDownload(config.IsoProbeMaxDownloadMegabytes);
            txtProbeConcurrency.value = clampConcurrency(config.MaxConcurrentProbes);
            txtRemoteSizeTimeout.value = clampRemoteSizeTimeout(config.RemoteSizeTimeoutSeconds);
            txtProbeIntervalMs.value = clampProbeIntervalMs(config.ProbeIntervalMs);
            txtProbeBatchSize.value = clampProbeBatchSize(config.ProbeBatchSize);
            txtProbeBatchPauseSeconds.value = clampProbeBatchPauseSeconds(config.ProbeBatchPauseSeconds);
            if (chkAllowPrivateNetworkTargets) {
                chkAllowPrivateNetworkTargets.checked = config.AllowPrivateNetworkTargets === true;
            }
            chkSkipProbeForUnprobed.checked = config.SkipProbeForUnprobedStrm !== false;
            selectUnprobedPlaybackMode.value = config.EnableBackgroundProbeForUnprobedStrm === true
                ? 'Background'
                : 'None';
            txtBackgroundProbeDelay.value = clampDelaySeconds(config.BackgroundProbeDelaySeconds);
            chkCancelProbeOnPlaybackStop.checked = config.CancelBackgroundProbeOnPlaybackStop !== false;
            updateUnprobedPlaybackState();

            chkEnableLiveTvDirectPlay.checked = config.EnableLiveTvDirectPlay === true;
            txtLiveTvDirectPlayClientBlacklist.value = config.LiveTvDirectPlayClientBlacklist || '';
            chkLiveTvDirectPlayIncludeManifest.checked = config.LiveTvDirectPlayIncludeManifest === true;
            chkLiveTvDirectPlayWebCompat.checked = config.LiveTvDirectPlayWebCompat !== false;
            updateLiveTvDirectPlayState();

            chkEnableStrmDirectRedirect.checked = config.EnableStrmDirectRedirect === true;
            txtStrmDirectRedirectClientBlacklist.value = config.StrmDirectRedirectClientBlacklist || '';
            chkStrmDirectRedirectFollow302.checked = config.StrmDirectRedirectFollow302 !== false;
            txtStrmDirectRedirectTimeout.value = clampStrmRedirectTimeout(config.StrmDirectRedirectTimeoutSeconds);
            txtStrmDirectRedirectLibraryPrefixes.value = config.StrmDirectRedirectLibraryPrefixes || '';
            txtStrmDirectRedirectUrlRewrites.value = config.StrmDirectRedirectUrlRewrites || '';
            chkStrmDirectRedirectIncludeAudio.checked = config.StrmDirectRedirectIncludeAudio !== false;
            chkStrmDirectRedirectIncludeManifest.checked = config.StrmDirectRedirectIncludeManifest === true;
            chkStrmDirectRedirectRequireRange.checked = config.StrmDirectRedirectRequireRange === true;
            chkStrmDirectRedirectPublishResolvedUrl.checked = config.StrmDirectRedirectPublishResolvedUrl === true;
            chkStrmDirectRedirectProxy.checked = config.StrmDirectRedirectProxy === true;
            chkStrmDirectRedirectRequireStatic.checked = config.StrmDirectRedirectRequireStatic === true;
            txtSubtitleStreamClientBlacklist.value = config.SubtitleStreamClientBlacklist || '';
            updateStrmDirectRedirectState();

            globalDelaySeconds = clampDelaySeconds(config.BackgroundProbeDelaySeconds);
            userPolicies = normalizePolicies(config.UserPolicies);
            renderUserPolicies();
        });
    }

    function scheduleNextPoll() {
        if (!visible || pollTimer) {
            return;
        }
        pollTimer = setTimeout(pollStatus, 1500);
    }

    function pollStatus() {
        pollTimer = null;
        if (!visible) {
            return;
        }

        loadStatus().catch(function () {
            scheduleNextPoll();
        });
    }

    function stopPolling() {
        if (pollTimer) {
            clearTimeout(pollTimer);
            pollTimer = null;
        }
    }

    btnStart.addEventListener('click', function () {
        apiPost('FastStrm/Probe/Start?mode=' + encodeURIComponent(selectMode.value)).then(function () {
            loadStatus();
        }).catch(function () {
        });
    });

    btnStop.addEventListener('click', function () {
        apiPost('FastStrm/Probe/Stop').then(function () {
            loadStatus();
        }).catch(function () {
        });
    });

    btnClearStreamInfo.addEventListener('click', function () {
        confirmDanger(t('clear.warning'), t('clear.title')).then(function (confirmed) {
            if (!confirmed) {
                return;
            }

            clearRequested = true;
            btnClearStreamInfo.disabled = true;

            apiPost('FastStrm/StreamInfo/Clear').then(function () {
                loadStatus();
            }).catch(function () {
                clearRequested = false;
                btnClearStreamInfo.disabled = false;
                alertDialog(t('clear.failed'), t('clear.title'));
            });
        });
    });

    btnAddUserPolicy.addEventListener('click', function () {
        var userId = selectAddUser.value;
        if (!userId) {
            return;
        }

        var mode = selectAddMode.value;
        var delay = txtAddDelay.value === '' ? null : clampDelaySeconds(txtAddDelay.value);

        userPolicies = userPolicies.filter(function (policy) {
            return policyKey(policy.UserId) !== policyKey(userId);
        });
        userPolicies.push({
            UserId: userId,
            Mode: mode,
            BackgroundProbeDelaySeconds: mode === 'InstantBackgroundProbe' ? delay : null
        });

        txtAddDelay.value = '';
        renderUserPolicies();
    });

    function updateAddRowState() {
        var background = selectAddMode.value === 'InstantBackgroundProbe';
        txtAddDelay.disabled = !background;
        txtAddDelay.style.opacity = background ? '1' : '0.45';
        txtAddDelay.placeholder = t('userPolicy.inheritGlobal', globalDelaySeconds);
        if (!background) {
            txtAddDelay.value = '';
        }
    }

    selectAddMode.addEventListener('change', updateAddRowState);

    form.addEventListener('submit', function (e) {
        e.preventDefault();
        ApiClient.getPluginConfiguration(pluginId).then(function (config) {
            config.EnableAutoProbe = chkAutoProbe.checked;
            config.EnableIsoProbe = chkEnableIsoProbe.checked;
            config.IsoProbeTimeoutSeconds = clampIsoProbeTimeout(txtIsoProbeTimeout.value);
            config.IsoProbeMaxDownloadMegabytes = clampIsoProbeMaxDownload(txtIsoProbeMaxDownload.value);
            config.SkipProbeForUnprobedStrm = chkSkipProbeForUnprobed.checked;
            config.EnableBackgroundProbeForUnprobedStrm = selectUnprobedPlaybackMode.value === 'Background';
            config.BackgroundProbeDelaySeconds = clampDelaySeconds(txtBackgroundProbeDelay.value);
            config.CancelBackgroundProbeOnPlaybackStop = chkCancelProbeOnPlaybackStop.checked;
            config.MaxConcurrentProbes = clampConcurrency(txtProbeConcurrency.value);
            config.RemoteSizeTimeoutSeconds = clampRemoteSizeTimeout(txtRemoteSizeTimeout.value);
            config.ProbeIntervalMs = clampProbeIntervalMs(txtProbeIntervalMs.value);
            config.ProbeBatchSize = clampProbeBatchSize(txtProbeBatchSize.value);
            config.ProbeBatchPauseSeconds = clampProbeBatchPauseSeconds(txtProbeBatchPauseSeconds.value);
            if (chkAllowPrivateNetworkTargets) {
                config.AllowPrivateNetworkTargets = chkAllowPrivateNetworkTargets.checked;
            }
            config.EnableLiveTvDirectPlay = chkEnableLiveTvDirectPlay.checked;
            config.LiveTvDirectPlayClientBlacklist = txtLiveTvDirectPlayClientBlacklist.value.trim();
            config.LiveTvDirectPlayIncludeManifest = chkLiveTvDirectPlayIncludeManifest.checked;
            config.LiveTvDirectPlayWebCompat = chkLiveTvDirectPlayWebCompat.checked;
            config.EnableStrmDirectRedirect = chkEnableStrmDirectRedirect.checked;
            config.StrmDirectRedirectClientBlacklist = txtStrmDirectRedirectClientBlacklist.value.trim();
            config.StrmDirectRedirectFollow302 = chkStrmDirectRedirectFollow302.checked;
            config.StrmDirectRedirectTimeoutSeconds = clampStrmRedirectTimeout(txtStrmDirectRedirectTimeout.value);
            config.StrmDirectRedirectLibraryPrefixes = txtStrmDirectRedirectLibraryPrefixes.value;
            config.StrmDirectRedirectUrlRewrites = txtStrmDirectRedirectUrlRewrites.value;
            config.StrmDirectRedirectIncludeAudio = chkStrmDirectRedirectIncludeAudio.checked;
            config.StrmDirectRedirectIncludeManifest = chkStrmDirectRedirectIncludeManifest.checked;
            config.StrmDirectRedirectRequireRange = chkStrmDirectRedirectRequireRange.checked;
            config.StrmDirectRedirectPublishResolvedUrl = chkStrmDirectRedirectPublishResolvedUrl.checked;
            config.StrmDirectRedirectProxy = chkStrmDirectRedirectProxy.checked;
            config.StrmDirectRedirectRequireStatic = chkStrmDirectRedirectRequireStatic.checked;
            config.SubtitleStreamClientBlacklist = txtSubtitleStreamClientBlacklist.value;
            config.UserPolicies = collectUserPolicies();
            txtBackgroundProbeDelay.value = config.BackgroundProbeDelaySeconds;
            txtProbeConcurrency.value = config.MaxConcurrentProbes;
            txtRemoteSizeTimeout.value = config.RemoteSizeTimeoutSeconds;
            txtIsoProbeTimeout.value = config.IsoProbeTimeoutSeconds;
            txtIsoProbeMaxDownload.value = config.IsoProbeMaxDownloadMegabytes;
            txtProbeIntervalMs.value = config.ProbeIntervalMs;
            txtProbeBatchSize.value = config.ProbeBatchSize;
            txtProbeBatchPauseSeconds.value = config.ProbeBatchPauseSeconds;
            txtStrmDirectRedirectTimeout.value = config.StrmDirectRedirectTimeoutSeconds;
            ApiClient.updatePluginConfiguration(pluginId, config).then(function () {
                Dashboard.processPluginConfigurationUpdateResult();

                globalDelaySeconds = config.BackgroundProbeDelaySeconds;
                userPolicies = normalizePolicies(config.UserPolicies);
                renderUserPolicies();
                updateAddRowState();
            });
        });
    });

    chkSkipProbeForUnprobed.addEventListener('change', updateUnprobedPlaybackState);
    selectUnprobedPlaybackMode.addEventListener('change', updateUnprobedPlaybackState);
    chkEnableLiveTvDirectPlay.addEventListener('change', updateLiveTvDirectPlayState);
    chkEnableStrmDirectRedirect.addEventListener('change', updateStrmDirectRedirectState);
    chkStrmDirectRedirectFollow302.addEventListener('change', updateStrmDirectRedirectState);

    view.addEventListener('viewshow', function () {
        visible = true;
        applyTranslations();
        loadSummary();
        loadStatus().catch(function () {
        });
        loadConfig().then(loadUsers).catch(function () {
        });
        updateUnprobedPlaybackState();
        updateAddRowState();
        updateStrmDirectRedirectState();
    });

    view.addEventListener('viewhide', function () {
        visible = false;
        stopPolling();

        if (summaryRetryTimer) {
            clearTimeout(summaryRetryTimer);
            summaryRetryTimer = null;
        }
    });
}
