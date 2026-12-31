export default function (view) {
    'use strict';

    function applyAbyssTheme() {
        try {
            var page = document.getElementById('FastStrmConfigurationPage');
            if (!page) {
                return;
            }

            var computed = window.getComputedStyle(document.documentElement);
            var isAbyss = !!(computed.getPropertyValue('--abyss-accent').trim()
                || computed.getPropertyValue('--abyss-glass-tint').trim());
            page.classList.toggle('is-abyss', isAbyss);
        } catch (e) {
        }
    }

    applyAbyssTheme();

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
            zh: '代理取流',
            zhHant: '代理取流',
            en: 'Proxy the stream'
        },
        'strm302.proxyHint': {
            zh: '开启后不再返回 302：PlaybackInfo 的 Path 会指回本服务器的 /Videos/{id}/stream（带 faststrm_proxy=1 标记），插件的过滤器把请求（含 Range）转发给远端并把响应原样回传，同时逐条记录 method / Range / If-Range / StartTimeTicks / 状态码 / 长度 / 耗时。标记保证请求绝不回落到原生取流（避免自环），代理不了时直接 502。媒体字节会走服务器带宽，诊断完请关掉。',
            zhHant: '開啟後不再回 302：PlaybackInfo 的 Path 會指回本伺服器的 /Videos/{id}/stream（帶 faststrm_proxy=1 標記），插件的過濾器把請求（含 Range）轉發給遠端並把回應原樣回傳，同時逐條記錄 method / Range / If-Range / StartTimeTicks / 狀態碼 / 長度 / 耗時。標記保證請求絕不回落到原生取流（避免自環），代理不了時直接 502。媒體位元組會走伺服器頻寬，診斷完請關掉。',
            en: 'When enabled the plugin stops returning 302: PlaybackInfo Path points back at this server (/Videos/{id}/stream with a faststrm_proxy=1 marker), the filter forwards the request (including Range) upstream and mirrors the response, logging method / Range / If-Range / StartTimeTicks / status / length / elapsed for every request. The marker guarantees the request never falls back to the native path (no loop); unproxyable requests answer 502 instead. Media bytes go through the server, so turn it off when done.'
        },
        'strm302.requireStatic': {
            zh: '只处理 static=true 的取流请求',
            zhHant: '只處理 static=true 的取流請求',
            en: 'Only redirect static=true stream requests'
        },
        'strm302.requireStaticHint': {
            zh: '默认关闭：和 MediaWarp 一样，只要是对 .strm 条目的取流请求（/stream、/stream.xxx、/original、HEAD）就直接 302，不看 static 参数。开启后回到旧行为，只处理 static=true，其余请求交给 Jellyfin 服务端中转（会让服务端去远端拉数据，第三方客户端容易长时间加载）。',
            zhHant: '預設關閉：和 MediaWarp 一樣，只要是對 .strm 項目的取流請求（/stream、/stream.xxx、/original、HEAD）就直接 302，不看 static 參數。開啟後回到舊行為，只處理 static=true，其餘請求交給 Jellyfin 伺服器轉發（會讓伺服器去遠端拉資料，第三方用戶端容易長時間載入）。',
            en: 'Off by default: like MediaWarp, every media-stream request for a .strm item (/stream, /stream.xxx, /original, HEAD) is redirected without looking at static. Enabling it restores the old behaviour — only static=true is redirected and everything else falls back to Jellyfin\u2019s server-side relay, which pulls the remote file and makes third-party clients load for a long time.'
        },
        'strm302.riskHint': {
            zh: '转码、内嵌字幕抽取、黑名单客户端与解析失败都会回退服务端。Jellyfin 12.x 的取流端点本身没有 [Authorize]，302 继承同样的可达性，请勿把远端签名当作访问控制。内网源需同时开启「允许请求内网地址」才能跟随 302/校验 Range。',
            zhHant: '轉碼、內嵌字幕擷取、黑名單用戶端與解析失敗都會回退伺服器。Jellyfin 12.x 的取流端點本身沒有 [Authorize]，302 繼承同樣的可達性，請勿把遠端簽名當作存取控制。內網來源需同時開啟「允許請求內網位址」才能跟隨 302/校驗 Range。',
            en: 'Transcoding, embedded-subtitle extraction, blacklisted clients and failed resolution fall back to the server. Jellyfin 12.x stream endpoints have no [Authorize]; the 302 inherits the same reachability, so do not treat remote signatures as access control. LAN sources also need "Allow requests to private network addresses" for follow-302 or Range verification.'
        },
        'strmPathPrivacy.title': {
            zh: 'STRM 路径可见性',
            zhHant: 'STRM 路徑可見性',
            en: 'STRM path visibility'
        },
        'strmPathPrivacy.enable': {
            zh: '仅允许指定用户查看完整 STRM 路径',
            zhHant: '僅允許指定使用者查看完整 STRM 路徑',
            en: 'Only allow selected users to see full STRM paths'
        },
        'strmPathPrivacy.empty': {
            zh: '没有可选的普通用户（管理员始终可见完整路径）。',
            zhHant: '沒有可選的一般使用者（管理員始終可見完整路徑）。',
            en: 'No regular users to select (administrators always see full paths).'
        },
        'clientLimits.title': {
            zh: '客户端限制',
            zhHant: '用戶端限制',
            en: 'Client limits'
        },
        'subtitleBlock.title': {
            zh: '字幕限制',
            zhHant: '字幕限制',
            en: 'Subtitle limit'
        },
        'subtitleBlock.blacklist': {
            zh: '禁止获取字幕的客户端',
            zhHant: '禁止取得字幕的用戶端',
            en: 'Clients that must not receive subtitles'
        },
        'accessControl.title': {
            zh: '域名访问限制',
            zhHant: '網域存取限制',
            en: 'Domain access limit'
        },
        'accessControl.enable': {
            zh: '启用域名访问限制',
            zhHant: '啟用網域存取限制',
            en: 'Enable domain access restrictions'
        },
        'accessControl.empty': {
            zh: '尚未配置访问规则。',
            zhHant: '尚未設定存取規則。',
            en: 'No access rules configured.'
        },
        'accessControl.add': {
            zh: '添加规则',
            zhHant: '新增規則',
            en: 'Add rule'
        },
        'accessControl.edit': {
            zh: '编辑',
            zhHant: '編輯',
            en: 'Edit'
        },
        'accessControl.delete': {
            zh: '删除',
            zhHant: '刪除',
            en: 'Delete'
        },
        'accessControl.editorAdd': {
            zh: '新增规则',
            zhHant: '新增規則',
            en: 'Add rule'
        },
        'accessControl.editorEdit': {
            zh: '编辑规则',
            zhHant: '編輯規則',
            en: 'Edit rule'
        },
        'accessControl.name': {
            zh: '规则名称（可选）',
            zhHant: '規則名稱（選填）',
            en: 'Rule name (optional)'
        },
        'accessControl.enabled': {
            zh: '启用这条规则',
            zhHant: '啟用這條規則',
            en: 'Enable this rule'
        },
        'accessControl.domains': {
            zh: '受限域名（一行一个）',
            zhHant: '受限網域（一行一個）',
            en: 'Restricted domains (one per line)'
        },
        'accessControl.domainsHint': {
            zh: '只填主机名，不带协议、端口、路径或通配符。按完整域名匹配，不包含子域名。',
            zhHant: '只填主機名稱，不帶協定、連接埠、路徑或萬用字元。按完整網域比對，不包含子網域。',
            en: 'Enter hostnames only: no scheme, port, path or wildcard. Matching is exact and does not include subdomains.'
        },
        'accessControl.clients': {
            zh: '受限客户端（一行一个）',
            zhHant: '受限用戶端（一行一個）',
            en: 'Restricted clients (one per line)'
        },
        'accessControl.clientsHint': {
            zh: '与 X-Emby-Client、授权头中的 Client 或 User-Agent 做忽略大小写的包含匹配，至少 2 个字符。片段越短越容易误伤。',
            zhHant: '與 X-Emby-Client、授權標頭中的 Client 或 User-Agent 做忽略大小寫的包含比對，至少 2 個字元。片段越短越容易誤傷。',
            en: 'Case-insensitive substring match against X-Emby-Client, the Client field of Jellyfin authorization headers, or User-Agent. At least 2 characters; shorter fragments are more likely to overmatch.'
        },
        'accessControl.saveRule': {
            zh: '保存规则',
            zhHant: '儲存規則',
            en: 'Save rule'
        },
        'accessControl.cancel': {
            zh: '取消',
            zhHant: '取消',
            en: 'Cancel'
        },
        'accessControl.statusEnabled': {
            zh: '已启用',
            zhHant: '已啟用',
            en: 'Enabled'
        },
        'accessControl.statusDisabled': {
            zh: '已停用',
            zhHant: '已停用',
            en: 'Disabled'
        },
        'accessControl.domainsSummary': {
            zh: '域名：',
            zhHant: '網域：',
            en: 'Domains: '
        },
        'accessControl.clientsSummary': {
            zh: '客户端：',
            zhHant: '用戶端：',
            en: 'Clients: '
        },
        'accessControl.nameFallback': {
            zh: '未命名规则',
            zhHant: '未命名規則',
            en: 'Unnamed rule'
        },
        'accessControl.invalidEmpty': {
            zh: '至少填写一个域名和一个客户端。',
            zhHant: '至少填寫一個網域和一個用戶端。',
            en: 'Enter at least one domain and one client.'
        },
        'accessControl.invalidDomain': {
            zh: '域名格式无效：{0}（只填主机名，不带协议、端口、路径或通配符）',
            zhHant: '網域格式無效：{0}（只填主機名稱，不帶協定、連接埠、路徑或萬用字元）',
            en: 'Invalid domain: {0} (hostname only; no scheme, port, path or wildcard)'
        },
        'accessControl.invalidClient': {
            zh: '客户端片段无效：{0}（至少 2 个字符，不能含换行或控制字符）',
            zhHant: '用戶端片段無效：{0}（至少 2 個字元，不能含換行或控制字元）',
            en: 'Invalid client fragment: {0} (at least 2 characters; no newlines or control characters)'
        },
        'accessControl.tooManyRules': {
            zh: '最多只能配置 100 条规则。',
            zhHant: '最多只能設定 100 條規則。',
            en: 'At most 100 rules can be configured.'
        },
        'accessControl.tooManyDomains': {
            zh: '每条规则最多 50 个域名。',
            zhHant: '每條規則最多 50 個網域。',
            en: 'Each rule can contain at most 50 domains.'
        },
        'accessControl.tooManyClients': {
            zh: '每条规则最多 50 个客户端。',
            zhHant: '每條規則最多 50 個用戶端。',
            en: 'Each rule can contain at most 50 clients.'
        },
        'accessControl.nameTooLong': {
            zh: '规则名称不能超过 64 个字符。',
            zhHant: '規則名稱不能超過 64 個字元。',
            en: 'Rule names cannot exceed 64 characters.'
        },
        'accessControl.enableNeedsRule': {
            zh: '启用访问限制前至少需要一条有效规则。',
            zhHant: '啟用存取限制前至少需要一條有效規則。',
            en: 'Add at least one valid rule before enabling access restrictions.'
        },
        'accessControl.confirmTitle': {
            zh: '保存访问限制',
            zhHant: '儲存存取限制',
            en: 'Save access restrictions'
        },
        'accessControl.confirmSave': {
            zh: '保存后，命中规则的请求会立即被拒绝，且管理员没有豁免。若当前域名和客户端被命中，将无法再打开本页面。仍要保存吗？',
            zhHant: '儲存後，命中規則的請求會立即被拒絕，且管理員沒有豁免。若目前網域和用戶端被命中，將無法再開啟本頁面。仍要儲存嗎？',
            en: 'After saving, matching requests are denied immediately and administrators are not exempt. If your current domain and client match, you will no longer be able to open this page. Save anyway?'
        },
        'accessControl.confirmSelfHost': {
            zh: '当前域名 {0} 出现在规则中，保存后可能立即无法访问本页面。仍要保存吗？',
            zhHant: '目前網域 {0} 出現在規則中，儲存後可能立即無法存取本頁面。仍要儲存嗎？',
            en: 'The current domain {0} appears in a rule, so this page may become inaccessible immediately after saving. Save anyway?'
        },
        'tabs.introOutro': {
            zh: '片头片尾',
            zhHant: '片頭片尾',
            en: 'Intro & Outro'
        },
        'tabs.ratings': {
            zh: '外部评分',
            zhHant: '外部評分',
            en: 'Ratings'
        },
        'tabs.web': {
            zh: 'Web 注入',
            zhHant: 'Web 注入',
            en: 'Web injection'
        },
        'web.title': {
            zh: 'Web 详情页',
            zhHant: 'Web 詳情頁',
            en: 'Web details'
        },
        'web.card': {
            zh: '在 Web 详情页显示片头/片尾卡片',
            zhHant: '在 Web 詳情頁顯示片頭/片尾卡片',
            en: 'Show intro/outro card on Web item details'
        },
        'web.externalPlayers': {
            zh: '在 Web 详情页显示外部播放器按钮',
            zhHant: '在 Web 詳情頁顯示外部播放器按鈕',
            en: 'Show external player buttons on Web item details'
        },
        'web.seriesProbe': {
            zh: '在 Web 详情页显示单剧/电影探测按钮（仅管理员）',
            zhHant: '在 Web 詳情頁顯示單劇/電影探測按鈕（僅管理員）',
            en: 'Show the series/movie probe button on Web item details (administrators only)'
        },
        'web.ratings': {
            zh: '在 Web 详情页注入外部评分（Ratings）',
            zhHant: '在 Web 詳情頁注入外部評分（Ratings）',
            en: 'Inject external ratings on Web item details (Ratings)'
        },
        'web.stylesTitle': {
            zh: 'Web 样式',
            zhHant: 'Web 樣式',
            en: 'Web styles'
        },
        'web.iconMetadataCss': {
            zh: '注入图标元数据样式（public-icon.css）',
            zhHant: '注入圖示中繼資料樣式（public-icon.css）',
            en: 'Inject icon metadata stylesheet (public-icon.css)'
        },
        'web.abyssThemeCss': {
            zh: '注入 Abyss 主题样式（abyss.css）',
            zhHant: '注入 Abyss 主題樣式（abyss.css）',
            en: 'Inject Abyss theme stylesheet (abyss.css)'
        },
        'ratings.credentialsTitle': {
            zh: '数据源凭据',
            zhHant: '資料來源憑證',
            en: 'Source credentials'
        },
        'ratings.mdbListKey': {
            zh: 'MDBList API Key',
            zhHant: 'MDBList API Key',
            en: 'MDBList API Key'
        },
        'ratings.mdbListKeyHint': {
            zh: '在多来源评分中占绝大部分权重，未填写时仅能拿到分集/分季页面的 TMDb 评分（可在 mdblist.com/preferences 申请）。',
            zhHant: '在多來源評分中占絕大部分權重，未填寫時僅能取得分集/分季頁面的 TMDb 評分（可在 mdblist.com/preferences 申請）。',
            en: 'Provides most multi-source ratings; without it, only episode/season TMDb ratings are available (apply at mdblist.com/preferences).'
        },
        'ratings.tmdbKey': {
            zh: 'TMDb API Key',
            zhHant: 'TMDb API Key',
            en: 'TMDb API Key'
        },
        'ratings.tmdbKeyHint': {
            zh: '用于分集/分季评分，以及将 TMDb ID 反查为 IMDb ID。',
            zhHant: '用於分集/分季評分，以及將 TMDb ID 反查為 IMDb ID。',
            en: 'Used for episode/season ratings and resolving TMDb IDs to IMDb IDs.'
        },
        'ratings.kinopoiskKey': {
            zh: 'Kinopoisk API Key（可选）',
            zhHant: 'Kinopoisk API Key（選填）',
            en: 'Kinopoisk API Key (optional)'
        },
        'ratings.sourcesTitle': {
            zh: '启用的数据源',
            zhHant: '啟用的資料來源',
            en: 'Enabled sources'
        },
        'ratings.enableMdbList': {
            zh: 'MDBList（IMDb / TMDb / 烂番茄 / Metacritic / Trakt / Letterboxd / MAL）',
            zhHant: 'MDBList（IMDb / TMDb / 爛番茄 / Metacritic / Trakt / Letterboxd / MAL）',
            en: 'MDBList (IMDb / TMDb / Rotten Tomatoes / Metacritic / Trakt / Letterboxd / MAL)'
        },
        'ratings.enableTmdb': {
            zh: 'TMDb（分集、分季评分与 IMDb ID 反查）',
            zhHant: 'TMDb（分集、分季評分與 IMDb ID 反查）',
            en: 'TMDb (episode/season ratings and IMDb ID lookup)'
        },
        'ratings.enableAniList': {
            zh: 'AniList（番剧评分）',
            zhHant: 'AniList（番劇評分）',
            en: 'AniList (anime ratings)'
        },
        'ratings.enableKinopoisk': {
            zh: 'Kinopoisk',
            zhHant: 'Kinopoisk',
            en: 'Kinopoisk'
        },
        'ratings.enableDouban': {
            zh: '豆瓣（需服务器能访问 movie.douban.com）',
            zhHant: '豆瓣（需伺服器可存取 movie.douban.com）',
            en: 'Douban (requires server access to movie.douban.com)'
        },
        'ratings.enableAllocine': {
            zh: 'AlloCiné（法国）',
            zhHant: 'AlloCiné（法國）',
            en: 'AlloCiné (France)'
        },
        'ratings.enableCertifications': {
            zh: '认证角标（烂番茄新鲜认证 / 观众认证 / Metacritic 必看）',
            zhHant: '認證角標（爛番茄新鮮認證 / 觀眾認證 / Metacritic 必看）',
            en: 'Certification badges (Certified Fresh / Verified Hot / Metacritic Must-See)'
        },
        'ratings.enableEpisodeRatings': {
            zh: '分集/分季页面只显示对应层级 TMDb 评分',
            zhHant: '分集/分季頁面只顯示對應層級 TMDb 評分',
            en: 'Show only matching TMDb rating on episode/season pages'
        },
        'ratings.displayTitle': {
            zh: '展示设置',
            zhHant: '顯示設定',
            en: 'Display'
        },
        'ratings.enableWebInjection': {
            zh: '自动向 Web 详情页注入外部评分脚本',
            zhHant: '自動向 Web 詳情頁注入外部評分腳本',
            en: 'Automatically inject external ratings script into Web details'
        },
        'ratings.hideBuiltIn': {
            zh: '用外部评分替换 Jellyfin 内置星级',
            zhHant: '以外部評分取代 Jellyfin 內建星級',
            en: 'Replace Jellyfin built-in ratings with external ratings'
        },
        'ratings.showTooltip': {
            zh: '悬停显示「来源: 分数」提示',
            zhHant: '懸停顯示「來源: 分數」提示',
            en: 'Show "Source: Score" tooltip on hover'
        },
        'ratings.maxPerItem': {
            zh: '最多显示来源数',
            zhHant: '最多顯示來源數',
            en: 'Max ratings per item'
        },
        'ratings.runtimeTitle': {
            zh: '缓存与运行参数',
            zhHant: '快取與執行參數',
            en: 'Cache and runtime'
        },
        'ratings.cacheMinutes': {
            zh: '缓存时长（分钟，0 表示不缓存）',
            zhHant: '快取時長（分鐘，0 表示不快取）',
            en: 'Cache duration (minutes, 0 to disable)'
        },
        'ratings.cacheRetentionDays': {
            zh: '持久化缓存保留天数（1-365）',
            zhHant: '持久化快取保留天數（1-365）',
            en: 'Persistent cache retention (days, 1-365)'
        },
        'ratings.cacheRetentionDaysHint': {
            zh: '新鲜期过后仍在保留天数内的评分会先秒开渲染，再后台异步刷新。',
            zhHant: '新鮮期過後仍在保留天數內的評分會先秒開渲染，再背景非同步重新整理。',
            en: 'Expired entries within retention still render immediately while refreshing in the background.'
        },
        'ratings.maxCacheEntries': {
            zh: '缓存最大条目数（500-100000）',
            zhHant: '快取最大項目數（500-100000）',
            en: 'Max cache entries (500-100000)'
        },
        'ratings.prewarmMaxItems': {
            zh: '预热任务单次上限（10-5000）',
            zhHant: '預熱任務單次上限（10-5000）',
            en: 'Prewarm task max items per run (10-5000)'
        },
        'ratings.prewarmMaxItemsHint': {
            zh: '在「控制台 → 计划任务 → 评分缓存预热」手动运行时生效，默认不自动触发。',
            zhHant: '在「主控台 → 排程任務 → 評分快取預熱」手動執行時生效，預設不自動觸發。',
            en: 'Applies when running Scheduled Tasks -> Ratings cache prewarm manually.'
        },
        'ratings.prewarmConcurrency': {
            zh: '预热任务并发数（1-5）',
            zhHant: '預熱任務並發數（1-5）',
            en: 'Prewarm task concurrency (1-5)'
        },
        'ratings.timeoutSeconds': {
            zh: '单次外部请求超时（秒）',
            zhHant: '單次外部請求逾時（秒）',
            en: 'Upstream request timeout (seconds)'
        },
        'ratings.enrichmentGraceMs': {
            zh: '增强源等待宽限（毫秒，0 表示一直等）',
            zhHant: '增強來源等待寬限（毫秒，0 表示一直等）',
            en: 'Enrichment grace period (ms, 0 to wait for all)'
        },
        'ratings.enrichmentGraceMsHint': {
            zh: '主数据返回后最多再等待此时长获取豆瓣/AlloCiné 等附加源；超时源转入后台回填缓存。',
            zhHant: '主資料回傳後最多再等待此時長取得豆瓣/AlloCiné 等附加來源；逾時來源轉入背景回填快取。',
            en: 'Extra wait time for secondary sources after primary data returns; slower sources backfill cache in the background.'
        },
        'ratings.httpProxy': {
            zh: 'HTTP 代理（可选）',
            zhHant: 'HTTP 代理（選填）',
            en: 'HTTP proxy (optional)'
        },
        'ratings.httpProxyHint': {
            zh: '留空表示直连，例如 http://127.0.0.1:7890。',
            zhHant: '留空表示直連，例如 http://127.0.0.1:7890。',
            en: 'Leave blank for direct connection, e.g. http://127.0.0.1:7890.'
        },
        'ratings.failureThreshold': {
            zh: '连续失败阈值（次）',
            zhHant: '連續失敗閾值（次）',
            en: 'Consecutive failure threshold'
        },
        'ratings.cooldownMinutes': {
            zh: '失败冷却时长（分钟）',
            zhHant: '失敗冷卻時長（分鐘）',
            en: 'Failure cooldown (minutes)'
        },
        'ratings.rateLimit': {
            zh: '单客户端查询上限（次/分钟，0 表示不限）',
            zhHant: '單用戶端查詢上限（次/分鐘，0 表示不限）',
            en: 'Per-client rate limit (requests/min, 0 for unlimited)'
        },
        'ratings.requireAuth': {
            zh: 'API 需要登录态（未登录请求返回 401）',
            zhHant: 'API 需要登入態（未登入請求回傳 401）',
            en: 'Require authentication for ratings API'
        },
        'ratings.exposeErrors': {
            zh: '接口响应中返回错误摘要（排障用）',
            zhHant: '介面回應中回傳錯誤摘要（排錯用）',
            en: 'Include upstream error summaries in responses (debug)'
        },
        'ratings.maintenanceTitle': {
            zh: '缓存与诊断',
            zhHant: '快取與診斷',
            en: 'Cache and diagnostics'
        },
        'ratings.clearCache': {
            zh: '清空评分缓存',
            zhHant: '清空評分快取',
            en: 'Clear ratings cache'
        },
        'ratings.clearingCache': {
            zh: '正在清空评分缓存...',
            zhHant: '正在清空評分快取...',
            en: 'Clearing ratings cache...'
        },
        'ratings.clearedCache': {
            zh: '已清空服务端评分缓存 {0} 条（及当前浏览器缓存）。',
            zhHant: '已清空伺服器端評分快取 {0} 筆（及目前瀏覽器快取）。',
            en: 'Cleared {0} server cache entries (and local browser cache).'
        },
        'ratings.clearCacheFailed': {
            zh: '清空评分缓存失败，请确认当前账号为管理员。',
            zhHant: '清空評分快取失敗，請確認目前帳號為管理員。',
            en: 'Failed to clear ratings cache. Confirm you are signed in as an administrator.'
        },
        'ratings.healthLabel': {
            zh: '诊断接口：',
            zhHant: '診斷介面：',
            en: 'Health endpoint: '
        },
        'introOutro.title': {
            zh: '片头片尾数据',
            zhHant: '片頭片尾資料',
            en: 'Intro and outro data'
        },
        'introOutro.enable': {
            zh: '启用片头片尾数据获取',
            zhHant: '啟用片頭片尾資料取得',
            en: 'Enable intro/outro fetching'
        },
        'introOutro.skipExisting': {
            zh: '存在片头或片尾时跳过查询',
            zhHant: '存在片頭或片尾時跳過查詢',
            en: 'Skip lookup when intro or outro exists'
        },
        'introOutro.allowMissingRuntime': {
            zh: '无时长降级模式',
            zhHant: '無時長降級模式',
            en: 'Partial mode for items without runtime'
        },
        'introOutro.theIntroDbKey': {
            zh: 'TheIntroDB API 密钥（可选）',
            zhHant: 'TheIntroDB API 金鑰（選填）',
            en: 'TheIntroDB API key (optional)'
        },
        'introOutro.theOtherDbKey': {
            zh: 'TheOtherDB API 密钥（可选）',
            zhHant: 'TheOtherDB API 金鑰（選填）',
            en: 'TheOtherDB API key (optional)'
        },
        'introOutro.libraryTitle': {
            zh: '按媒体库配置',
            zhHant: '依媒體庫設定',
            en: 'Per-library settings'
        },
        'introOutro.noLibraries': {
            zh: '没有可配置的媒体库。',
            zhHant: '沒有可設定的媒體庫。',
            en: 'No eligible media libraries.'
        },
        'introOutro.loadFailed': {
            zh: '加载媒体库失败，请刷新页面后重试。保存时不会改动已有媒体库配置。',
            zhHant: '載入媒體庫失敗，請重新整理頁面再試。儲存時不會變更既有媒體庫設定。',
            en: 'Unable to load media libraries. Refresh the page and try again. Saving will leave the existing library settings unchanged.'
        },
        'introOutro.clear': {
            zh: '清除 FastSTRM 分段',
            zhHant: '清除 FastSTRM 分段',
            en: 'Clear FastSTRM segments'
        },
        'introOutro.clearTitle': {
            zh: '清除片头片尾分段',
            zhHant: '清除片頭片尾分段',
            en: 'Clear intro/outro segments'
        },
        'introOutro.clearConfirm': {
            zh: '将清除“{0}”中由 FastSTRM 写入的片头、回顾、预告、广告和片尾分段。不会删除其他提供者或用户创建的分段，也不会修改当前配置。分段属于条目本身，同一条目被多个媒体库共享时会一并清除。继续抓取时可能重新写入这些分段。确定继续吗？',
            zhHant: '將清除「{0}」中由 FastSTRM 寫入的片頭、回顧、預告、廣告和片尾分段。不會刪除其他提供者或使用者建立的分段，也不會修改目前設定。分段屬於項目本身，同一項目被多個媒體庫共用時會一併清除。繼續抓取時可能重新寫入這些分段。確定繼續嗎？',
            en: 'This removes the intro, recap, preview, commercial and outro segments that FastSTRM wrote for "{0}". Segments from other providers and user-created segments are not removed, and settings are not changed. Segments belong to the item itself, so a shared item is cleared everywhere it appears. Fetching can add them again later. Continue?'
        },
        'introOutro.clearStarting': {
            zh: '正在启动清理…',
            zhHant: '正在啟動清理…',
            en: 'Starting cleanup…'
        },
        'introOutro.clearStartFailed': {
            zh: '无法启动清理：可能正在抓取、已有清理任务在运行，或媒体库已不存在。',
            zhHant: '無法啟動清理：可能正在取得資料、已有清理工作在執行，或媒體庫已不存在。',
            en: 'Unable to start cleanup: a fetch or another cleanup may be running, or the library no longer exists.'
        },
        'introOutro.statusRunning': {
            zh: '正在清理“{0}”：已处理 {1}/{2} 个条目…',
            zhHant: '正在清理「{0}」：已處理 {1}/{2} 個項目…',
            en: 'Clearing "{0}": {1} of {2} items processed…'
        },
        'introOutro.statusCompleted': {
            zh: '已处理 {0}/{1} 个条目，清除 {2} 个条目中的 {3} 个分段，失败 {4} 个。',
            zhHant: '已處理 {0}/{1} 個項目，清除 {2} 個項目中的 {3} 個分段，失敗 {4} 個。',
            en: '{0} of {1} items processed; cleared {3} segments from {2} items; {4} failed.'
        },
        'introOutro.statusCancelled': {
            zh: '清理已取消：已处理 {0}/{1} 个条目，清除 {2} 个条目中的 {3} 个分段。',
            zhHant: '清理已取消：已處理 {0}/{1} 個項目，清除 {2} 個項目中的 {3} 個分段。',
            en: 'Cleanup cancelled after {0} of {1} items; cleared {3} segments from {2} items.'
        },
        'introOutro.statusFailed': {
            zh: '清理失败，请查看服务端日志。',
            zhHant: '清理失敗，請查看伺服器記錄。',
            en: 'Cleanup failed. Check the server log.'
        },
        'introOutro.statusLoadFailed': {
            zh: '无法读取清理状态，请刷新页面后重试。',
            zhHant: '無法讀取清理狀態，請重新整理頁面再試。',
            en: 'Unable to read cleanup status. Refresh the page and try again.'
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
        'page.subtitle': {
            zh: '插件配置',
            zhHant: '外掛程式設定',
            en: 'Plugin settings'
        },
        'tabs.general': {
            zh: '基础设置',
            zhHant: '基礎設定',
            en: 'General'
        },
        'tabs.playback': {
            zh: '播放策略',
            zhHant: '播放策略',
            en: 'Playback'
        },
        'tabs.direct': {
            zh: '直连播放',
            zhHant: '直連播放',
            en: 'Direct play'
        },
        'tabs.clients': {
            zh: '客户端限制',
            zhHant: '用戶端限制',
            en: 'Client limits'
        },
        'summary.title': {
            zh: '媒体库概览',
            zhHant: '媒體庫概覽',
            en: 'Library overview'
        },
        'summary.toolbarHint': {
            zh: '探测进度与结果会实时刷新',
            zhHant: '探測進度與結果會即時重新整理',
            en: 'Probe progress and results refresh automatically'
        },
        'config.sectionProbe': {
            zh: '探测与限流',
            zhHant: '探測與限流',
            en: 'Probing and rate limits'
        },
        'config.concurrencyHint': {
            zh: '同时探测的文件数，范围 1–16，默认 1。',
            zhHant: '同時探測的檔案數，範圍 1–16，預設 1。',
            en: 'Number of files probed at once, 1-16, default 1.'
        },
        'config.probeIntervalHint': {
            zh: '范围 0–60000 毫秒，默认 0（不限制）。',
            zhHant: '範圍 0–60000 毫秒，預設 0（不限制）。',
            en: 'Range 0-60000 ms, default 0 (unlimited).'
        },
        'config.probeBatchSizeHint': {
            zh: '每探测多少个文件后暂停冷却，范围 0–2000，默认 0（不限制）。',
            zhHant: '每探測多少個檔案後暫停冷卻，範圍 0–2000，預設 0（不限制）。',
            en: 'Pause for cooldown after this many files, 0-2000, default 0 (unlimited).'
        },
        'config.probeBatchPauseHint': {
            zh: '每批探测完成后的暂停时长，范围 0–3600 秒，默认 0（不限制）。',
            zhHant: '每批探測完成後的暫停時長，範圍 0–3600 秒，預設 0（不限制）。',
            en: 'Cooldown pause after each batch, 0-3600 s, default 0 (unlimited).'
        },
        'config.allowPrivateNetworkTargetsHint': {
            zh: '默认关闭。开启后探测与直连可访问局域网或回环地址，请确认来源可信。',
            zhHant: '預設關閉。開啟後探測與直連可存取區域網路或回環位址，請確認來源可信。',
            en: 'Off by default. When enabled, probes and direct play may reach LAN or loopback addresses; only use trusted sources.'
        },
        'config.sectionRemoteSize': {
            zh: '远端文件大小',
            zhHant: '遠端檔案大小',
            en: 'Remote file size'
        },
        'config.remoteSizeTimeoutHint': {
            zh: '补全远端文件大小始终启用，仅请求响应头获取真实大小，不运行 ffprobe。范围 1–60 秒，默认 10 秒。',
            zhHant: '補齊遠端檔案大小始終啟用，僅請求回應標頭取得真實大小，不執行 ffprobe。範圍 1–60 秒，預設 10 秒。',
            en: 'Remote file size completion is always on and only reads response headers, without running ffprobe. Range 1-60 s, default 10 s.'
        },
        'iso.title': {
            zh: 'HTTP 蓝光 ISO 探测',
            zhHant: 'HTTP 藍光 ISO 探測',
            en: 'HTTP Blu-ray ISO probe'
        },
        'iso.enable': {
            zh: '探测 HTTP 蓝光 ISO',
            zhHant: '探測 HTTP 藍光 ISO',
            en: 'Probe HTTP Blu-ray ISO'
        },
        'iso.hint': {
            zh: '默认关闭。通过 Range 读取 UDF/BDMV 主播放列表与样本，写入媒体流、时长、真实大小与章节。',
            zhHant: '預設關閉。透過 Range 讀取 UDF/BDMV 主播放清單與樣本，寫入媒體流、時長、真實大小與章節。',
            en: 'Off by default. Reads the UDF/BDMV main playlist and samples via Range requests, filling in streams, duration, real size and chapters.'
        },
        'iso.timeout': {
            zh: 'ISO 探测超时（秒）',
            zhHant: 'ISO 探測逾時（秒）',
            en: 'ISO probe timeout (seconds)'
        },
        'iso.timeoutHint': {
            zh: '范围 15–600 秒，默认 120 秒。',
            zhHant: '範圍 15–600 秒，預設 120 秒。',
            en: 'Range 15-600 s, default 120 s.'
        },
        'iso.maxDownload': {
            zh: 'ISO 探测读取上限（MiB）',
            zhHant: 'ISO 探測讀取上限（MiB）',
            en: 'ISO probe read limit (MiB)'
        },
        'iso.maxDownloadHint': {
            zh: '范围 4–256 MiB，默认 16 MiB。',
            zhHant: '範圍 4–256 MiB，預設 16 MiB。',
            en: 'Range 4-256 MiB, default 16 MiB.'
        },
        'config.sectionAutoProbe': {
            zh: '入库自动探测',
            zhHant: '入庫自動探測',
            en: 'Auto-probe on import'
        },
        'config.autoProbeHint': {
            zh: '默认关闭。新入库的 .strm 条目自动在后台探测。',
            zhHant: '預設關閉。新入庫的 .strm 項目自動在背景探測。',
            en: 'Off by default. Newly imported .strm items are probed automatically in the background.'
        },
        'policy.sectionDefault': {
            zh: '默认播放策略',
            zhHant: '預設播放策略',
            en: 'Default playback policy'
        },
        'policy.globalMeta': {
            zh: '对所有未单独配置的用户生效',
            zhHant: '對所有未單獨設定的使用者生效',
            en: 'Applies to every user without a per-user policy'
        },
        'config.skipUnprobedHint': {
            zh: '默认开启。无流信息的 .strm 起播时也不等待 ffprobe。',
            zhHant: '預設開啟。無流資訊的 .strm 起播時也不等待 ffprobe。',
            en: 'On by default. Unprobed .strm items start without waiting for ffprobe.'
        },
        'config.afterStartHint': {
            zh: '仅在「跳过探测」开启时生效。',
            zhHant: '僅在「跳過探測」開啟時生效。',
            en: 'Only applies when "skip probing" is enabled.'
        },
        'config.backgroundDelayHint': {
            zh: '范围 0–3600 秒，默认 5 秒。',
            zhHant: '範圍 0–3600 秒，預設 5 秒。',
            en: 'Range 0-3600 s, default 5 s.'
        },
        'config.cancelOnStopHint': {
            zh: '默认开启。停止播放后取消尚未执行的补探测。',
            zhHant: '預設開啟。停止播放後取消尚未執行的補探測。',
            en: 'On by default. Cancels pending re-probes when playback stops.'
        },
        'userPolicy.hint': {
            zh: '用户级策略会覆盖全局默认策略；未配置的用户继承全局。',
            zhHant: '使用者層級策略會覆寫全域預設策略；未設定的使用者沿用全域。',
            en: 'Per-user policies override the default policy; unconfigured users inherit it.'
        },
        'strm302.followHint': {
            zh: '默认开启。关闭后直接把 .strm 中的地址写进 302 Location。',
            zhHant: '預設開啟。關閉後直接把 .strm 中的位址寫進 302 Location。',
            en: 'On by default. When off, the raw .strm URL is sent as the 302 Location.'
        },
        'strm302.timeoutHint': {
            zh: '范围 1–10 秒，默认 10 秒。',
            zhHant: '範圍 1–10 秒，預設 10 秒。',
            en: 'Range 1-10 s, default 10 s.'
        },
        'error.number': {
            zh: '{0} 需填写整数（{1}–{2}）。',
            zhHant: '{0} 需填寫整數（{1}–{2}）。',
            en: '{0} must be a whole number ({1}-{2}).'
        },
        'error.range': {
            zh: '{0} 需为 {1}–{2} 之间的整数。',
            zhHant: '{0} 需為 {1}–{2} 之間的整數。',
            en: '{0} must be a whole number between {1} and {2}.'
        },
        'error.rewrites': {
            zh: '第 {0} 行格式不正确，应为「原前缀 => 新前缀」。',
            zhHant: '第 {0} 行格式不正確，應為「原前綴 => 新前綴」。',
            en: 'Line {0} is invalid; expected "from => to".'
        },
        'save.invalid': {
            zh: '请先修正标红的配置项。',
            zhHant: '請先修正標紅的設定項目。',
            en: 'Please fix the highlighted fields first.'
        },
        'save.saved': {
            zh: '已保存。',
            zhHant: '已儲存。',
            en: 'Saved.'
        },
        'save.failed': {
            zh: '保存失败，请重试。',
            zhHant: '儲存失敗，請重試。',
            en: 'Save failed. Please try again.'
        },
        'load.failed': {
            zh: '加载配置失败，请刷新页面重试。',
            zhHant: '載入設定失敗，請重新整理頁面再試。',
            en: 'Failed to load configuration. Refresh the page and try again.'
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
    var chkEnableAccessControl = view.querySelector('#chkEnableAccessControl');
    var accessRuleRows = view.querySelector('#accessRuleRows');
    var accessRuleEmpty = view.querySelector('#accessRuleEmpty');
    var btnAddAccessRule = view.querySelector('#btnAddAccessRule');
    var accessRuleEditor = view.querySelector('#accessRuleEditor');
    var lblAccessRuleEditorTitle = view.querySelector('#lblAccessRuleEditorTitle');
    var txtAccessRuleName = view.querySelector('#txtAccessRuleName');
    var chkAccessRuleEnabled = view.querySelector('#chkAccessRuleEnabled');
    var txtAccessRuleDomains = view.querySelector('#txtAccessRuleDomains');
    var txtAccessRuleClients = view.querySelector('#txtAccessRuleClients');
    var lblAccessRuleError = view.querySelector('#lblAccessRuleError');
    var btnSaveAccessRule = view.querySelector('#btnSaveAccessRule');
    var btnCancelAccessRule = view.querySelector('#btnCancelAccessRule');
    var chkEnableStrmPathPrivacy = view.querySelector('#chkEnableStrmPathPrivacy');
    var strmPathPrivacyUsers = view.querySelector('#strmPathPrivacyUsers');
    var strmPathPrivacyUsersEmpty = view.querySelector('#strmPathPrivacyUsersEmpty');
    var chkEnableIntroOutroFetch = view.querySelector('#chkEnableIntroOutroFetch');
    var chkIntroOutroSkipExistingSegments = view.querySelector('#chkIntroOutroSkipExistingSegments');
    var chkIntroOutroAllowMissingRuntime = view.querySelector('#chkIntroOutroAllowMissingRuntime');
    var chkIntroOutroWebCard = view.querySelector('#chkIntroOutroWebCard');
    var chkWebExternalPlayers = view.querySelector('#chkWebExternalPlayers');
    var chkWebSeriesProbe = view.querySelector('#chkWebSeriesProbe');
    var chkWebIconMetadataCss = view.querySelector('#chkWebIconMetadataCss');
    var chkWebAbyssThemeCss = view.querySelector('#chkWebAbyssThemeCss');
    var txtIntroOutroTheIntroDbApiKey = view.querySelector('#txtIntroOutroTheIntroDbApiKey');
    var txtIntroOutroTheOtherDbApiKey = view.querySelector('#txtIntroOutroTheOtherDbApiKey');
    var introOutroLibraryRows = view.querySelector('#introOutroLibraryRows');
    var introOutroLibraryEmpty = view.querySelector('#introOutroLibraryEmpty');
    var lblIntroOutroCleanupStatus = view.querySelector('#lblIntroOutroCleanupStatus');
    var form = view.querySelector('.fastStrmConfigurationForm');
    var isoProbeOptions = view.querySelector('#isoProbeOptions');
    var lblSaveStatus = view.querySelector('#lblSaveStatus');
    var tabButtons = view.querySelectorAll('.fsrm-tab');
    var tabPanels = view.querySelectorAll('.fsrm-tab-panel');
    var currentTab = 'general';
    var saveStatusTimer = null;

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
    var accessRules = [];
    var accessRuleEditingId = null;
    var users = [];
    var usersLoaded = false;
    var strmPathAllowedUserIds = [];
    var MAX_STRM_PATH_ALLOWED_USERS = 1000;
    var globalDelaySeconds = 5;
    var introOutroLibraries = [];
    var introOutroSelection = {};
    var introOutroLibrariesLoaded = false;
    var introOutroCleanupBusy = false;
    var introOutroCleanupTimer = null;
    var introOutroCleanupPolling = false;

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
        var dashboard = window.Dashboard;

        if (dashboard && typeof dashboard.confirm === 'function') {
            return new Promise(function (resolve) {
                var settled = false;
                var done = function (result) {
                    if (settled) {
                        return;
                    }
                    settled = true;
                    resolve(result === true);
                };

                try {
                    var result = dashboard.confirm(message, title, done);
                    if (result && typeof result.then === 'function') {
                        result.then(done, function () {
                            done(false);
                        });
                    } else if (typeof result === 'boolean') {
                        done(result);
                    }
                } catch (e) {
                    done(window.confirm(title + '\n\n' + message));
                }
            });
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

    function normalizeIntroOutroSelection(items) {
        var selection = {};
        if (!Array.isArray(items)) {
            return selection;
        }

        for (var i = 0; i < items.length; i++) {
            var item = items[i];
            if (!item) {
                continue;
            }

            var id = String(item.LibraryId || item.libraryId || '').toLowerCase();
            if (!id) {
                continue;
            }

            var useTheIntroDb = item.UseTheIntroDb === true || item.useTheIntroDb === true;
            var useTheOtherDb = item.UseTheOtherDb === true || item.useTheOtherDb === true;
            var useIntroDb = item.UseIntroDb === true || item.useIntroDb === true;
            if (!useTheIntroDb && !useTheOtherDb && !useIntroDb) {
                continue;
            }

            var current = selection[id] || { useTheIntroDb: false, useTheOtherDb: false, useIntroDb: false };
            current.useTheIntroDb = current.useTheIntroDb || useTheIntroDb;
            current.useTheOtherDb = current.useTheOtherDb || useTheOtherDb;
            current.useIntroDb = current.useIntroDb || useIntroDb;
            selection[id] = current;
        }

        return selection;
    }

    function collectIntroOutroLibraries() {
        var result = [];
        for (var i = 0; i < introOutroLibraries.length; i++) {
            var library = introOutroLibraries[i];
            var selected = introOutroSelection[library.id] || {};
            var useTheIntroDb = selected.useTheIntroDb === true;
            var useTheOtherDb = selected.useTheOtherDb === true;
            var useIntroDb = selected.useIntroDb === true;
            if (!useTheIntroDb && !useTheOtherDb && !useIntroDb) {
                continue;
            }

            result.push({
                LibraryId: library.id,
                UseTheIntroDb: useTheIntroDb,
                UseTheOtherDb: useTheOtherDb,
                UseIntroDb: useIntroDb
            });
        }

        return result;
    }

    function renderIntroOutroLibraries() {
        while (introOutroLibraryRows.firstChild) {
            introOutroLibraryRows.removeChild(introOutroLibraryRows.firstChild);
        }

        var hasLibraries = introOutroLibraries.length > 0;
        introOutroLibraryEmpty.hidden = hasLibraries;
        introOutroLibraryRows.hidden = !hasLibraries;

        for (var i = 0; i < introOutroLibraries.length; i++) {
            (function (library) {
                var row = document.createElement('div');
                row.className = 'fsrm-intro-lib';

                var name = document.createElement('div');
                name.className = 'fsrm-intro-lib-name';
                name.textContent = library.name;
                name.title = library.name;
                row.appendChild(name);

                var selected = introOutroSelection[library.id] || {};

                var introLabel = document.createElement('label');
                introLabel.className = 'fsrm-intro-source';
                var introCheck = document.createElement('input');
                introCheck.type = 'checkbox';
                introCheck.checked = selected.useTheIntroDb === true;
                introLabel.appendChild(introCheck);
                var introText = document.createElement('span');
                introText.textContent = 'TheIntroDB';
                introLabel.appendChild(introText);
                row.appendChild(introLabel);

                var otherLabel = document.createElement('label');
                otherLabel.className = 'fsrm-intro-source';
                var otherCheck = document.createElement('input');
                otherCheck.type = 'checkbox';
                otherCheck.checked = selected.useTheOtherDb === true;
                otherLabel.appendChild(otherCheck);
                var otherText = document.createElement('span');
                otherText.textContent = 'TheOtherDB';
                otherLabel.appendChild(otherText);
                row.appendChild(otherLabel);

                var introDbLabel = document.createElement('label');
                introDbLabel.className = 'fsrm-intro-source';
                var introDbCheck = document.createElement('input');
                introDbCheck.type = 'checkbox';
                introDbCheck.checked = selected.useIntroDb === true;
                introDbLabel.appendChild(introDbCheck);
                var introDbText = document.createElement('span');
                introDbText.textContent = 'IntroDB';
                introDbLabel.appendChild(introDbText);
                row.appendChild(introDbLabel);

                var updateSelection = function () {
                    var current = introOutroSelection[library.id] || {};
                    current.useTheIntroDb = introCheck.checked;
                    current.useTheOtherDb = otherCheck.checked;
                    current.useIntroDb = introDbCheck.checked;
                    introOutroSelection[library.id] = current;
                };
                introCheck.addEventListener('change', updateSelection);
                otherCheck.addEventListener('change', updateSelection);
                introDbCheck.addEventListener('change', updateSelection);

                var clearButton = document.createElement('button');
                clearButton.type = 'button';
                clearButton.setAttribute('is', 'emby-button');
                clearButton.className = 'raised emby-button fsrm-intro-clear';
                clearButton.textContent = t('introOutro.clear');
                clearButton.disabled = introOutroCleanupBusy;
                clearButton.addEventListener('click', function () {
                    requestIntroOutroCleanup(library);
                });
                row.appendChild(clearButton);

                introOutroLibraryRows.appendChild(row);
            })(introOutroLibraries[i]);
        }
    }

    function loadIntroOutroLibraries() {
        return apiGet('FastStrm/IntroOutro/Libraries').then(function (items) {
            introOutroLibraries = [];
            if (Array.isArray(items)) {
                for (var i = 0; i < items.length; i++) {
                    var item = items[i];
                    if (!item || !item.Id) {
                        continue;
                    }

                    var id = String(item.Id).toLowerCase();
                    introOutroLibraries.push({
                        id: id,
                        name: String(item.Name || item.Id)
                    });
                }
            }

            introOutroLibrariesLoaded = true;
            introOutroLibraryEmpty.textContent = t('introOutro.noLibraries');
            renderIntroOutroLibraries();
        }).catch(function () {
            introOutroLibrariesLoaded = false;
            introOutroLibraries = [];
            while (introOutroLibraryRows.firstChild) {
                introOutroLibraryRows.removeChild(introOutroLibraryRows.firstChild);
            }
            introOutroLibraryEmpty.hidden = false;
            introOutroLibraryEmpty.textContent = t('introOutro.loadFailed');
        });
    }

    function setIntroOutroClearButtonsDisabled(disabled) {
        var buttons = introOutroLibraryRows.querySelectorAll('.fsrm-intro-clear');
        for (var i = 0; i < buttons.length; i++) {
            buttons[i].disabled = disabled;
        }
    }

    function stopIntroOutroCleanupPolling() {
        introOutroCleanupPolling = false;
        if (introOutroCleanupTimer) {
            clearTimeout(introOutroCleanupTimer);
            introOutroCleanupTimer = null;
        }
    }

    function scheduleIntroOutroCleanupPolling(delay) {
        if (!visible) {
            return;
        }
        if (introOutroCleanupTimer) {
            clearTimeout(introOutroCleanupTimer);
        }
        introOutroCleanupPolling = true;
        introOutroCleanupTimer = setTimeout(function () {
            introOutroCleanupTimer = null;
            loadIntroOutroCleanupStatus();
        }, delay || 1000);
    }

    function updateIntroOutroCleanupUi(snapshot) {
        if (!snapshot) {
            return;
        }

        var state = snapshot.State || 'Idle';
        introOutroCleanupBusy = state === 'Running';
        setIntroOutroClearButtonsDisabled(introOutroCleanupBusy);

        var libraryName = snapshot.LibraryName || '';
        var text = '';
        var isError = false;
        if (state === 'Running') {
            text = t(
                'introOutro.statusRunning',
                libraryName,
                snapshot.Processed || 0,
                snapshot.Total || 0);
        } else if (state === 'Completed') {
            text = t(
                'introOutro.statusCompleted',
                snapshot.Processed || 0,
                snapshot.Total || 0,
                snapshot.ItemsCleared || 0,
                snapshot.SegmentsCleared || 0,
                snapshot.Failed || 0);
        } else if (state === 'Cancelled') {
            text = t(
                'introOutro.statusCancelled',
                snapshot.Processed || 0,
                snapshot.Total || 0,
                snapshot.ItemsCleared || 0,
                snapshot.SegmentsCleared || 0);
        } else if (state === 'Failed') {
            text = t('introOutro.statusFailed');
            isError = true;
        }

        lblIntroOutroCleanupStatus.textContent = text;
        lblIntroOutroCleanupStatus.classList.toggle('is-error', isError);

        if (state === 'Running') {
            scheduleIntroOutroCleanupPolling(1000);
        } else {
            stopIntroOutroCleanupPolling();
        }
    }

    function loadIntroOutroCleanupStatus() {
        return apiGet('FastStrm/IntroOutro/Clear/Status').then(function (snapshot) {
            updateIntroOutroCleanupUi(snapshot);
        }).catch(function () {
            if (introOutroCleanupBusy) {
                scheduleIntroOutroCleanupPolling(2000);
            } else if (!introOutroCleanupTimer) {
                lblIntroOutroCleanupStatus.textContent = t('introOutro.statusLoadFailed');
                lblIntroOutroCleanupStatus.classList.add('is-error');
            }
        });
    }

    function requestIntroOutroCleanup(library) {
        if (introOutroCleanupBusy) {
            return;
        }

        confirmDanger(
            t('introOutro.clearConfirm', library.name),
            t('introOutro.clearTitle')).then(function (confirmed) {
            if (!confirmed) {
                return;
            }

            introOutroCleanupBusy = true;
            setIntroOutroClearButtonsDisabled(true);
            stopIntroOutroCleanupPolling();
            lblIntroOutroCleanupStatus.classList.remove('is-error');
            lblIntroOutroCleanupStatus.textContent = t('introOutro.clearStarting');

            apiPost('FastStrm/IntroOutro/Clear?libraryId=' + encodeURIComponent(library.id))
                .then(function () {
                    return loadIntroOutroCleanupStatus();
                })
                .catch(function () {
                    introOutroCleanupBusy = false;
                    setIntroOutroClearButtonsDisabled(false);
                    lblIntroOutroCleanupStatus.classList.add('is-error');
                    lblIntroOutroCleanupStatus.textContent = t('introOutro.clearStartFailed');
                });
        });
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

    function normalizeGuidList(list, max) {
        var result = [];
        var seen = {};
        if (!Array.isArray(list)) {
            return result;
        }

        list.forEach(function (value) {
            if (result.length >= max) {
                return;
            }

            var id = String(value || '').replace(/^\{|\}$/g, '').toLowerCase();
            if (seen[id] || !/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/.test(id)) {
                return;
            }

            seen[id] = true;
            result.push(id);
        });

        return result;
    }

    function normalizeStrmPathAllowedUserIds(list) {
        return normalizeGuidList(list, MAX_STRM_PATH_ALLOWED_USERS);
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

    function updateIsoProbeState() {
        var enabled = chkEnableIsoProbe.checked;

        txtIsoProbeTimeout.disabled = !enabled;
        txtIsoProbeMaxDownload.disabled = !enabled;
        if (isoProbeOptions) {
            isoProbeOptions.style.opacity = enabled ? '1' : '0.55';
        }
    }

    function activateTab(name, focusTab) {
        var target = name || 'general';
        var matched = false;
        for (var i = 0; i < tabPanels.length; i++) {
            var panel = tabPanels[i];
            var active = panel.getAttribute('data-panel') === target;
            panel.hidden = !active;
            if (active) {
                panel.classList.add('is-active');
                matched = true;
            } else {
                panel.classList.remove('is-active');
            }
        }

        if (!matched) {
            return;
        }

        currentTab = target;
        for (var j = 0; j < tabButtons.length; j++) {
            var button = tabButtons[j];
            var selected = button.getAttribute('data-tab') === target;
            button.classList.toggle('is-active', selected);
            button.setAttribute('aria-selected', selected ? 'true' : 'false');
            button.tabIndex = selected ? 0 : -1;
            if (selected && focusTab) {
                button.focus();
            }
        }
    }

    function setSaveStatus(message, type) {
        if (!lblSaveStatus) {
            return;
        }

        if (saveStatusTimer) {
            clearTimeout(saveStatusTimer);
            saveStatusTimer = null;
        }

        lblSaveStatus.textContent = message || '';
        lblSaveStatus.className = 'fsrm-save-status' + (type ? ' is-' + type : '');

        if (type === 'success' && message) {
            saveStatusTimer = setTimeout(function () {
                saveStatusTimer = null;
                if (lblSaveStatus.textContent === message) {
                    lblSaveStatus.textContent = '';
                    lblSaveStatus.className = 'fsrm-save-status';
                }
            }, 3000);
        }
    }

    function findFieldHost(input) {
        if (!input) {
            return null;
        }
        return input.closest('.fsrm-field') || input.closest('.fsrm-policy-cell') || input.closest('.inputContainer');
    }

    function setFieldError(input, message) {
        var host = findFieldHost(input);
        if (!host) {
            return;
        }

        host.classList.add('is-invalid');
        var err = host.querySelector('.fsrm-error');
        if (!err) {
            err = document.createElement('div');
            err.className = 'fsrm-error';
            err.setAttribute('role', 'alert');
            host.appendChild(err);
        }
        err.textContent = message;
        input.setAttribute('aria-invalid', 'true');
    }

    function clearFieldError(input) {
        var host = findFieldHost(input);
        if (!host) {
            return;
        }

        host.classList.remove('is-invalid');
        var err = host.querySelector('.fsrm-error');
        if (err) {
            err.textContent = '';
        }
        input.removeAttribute('aria-invalid');
    }

    function getFieldLabel(input) {
        var key = input.getAttribute('data-label-key');
        if (!key && input.id) {
            var label = view.querySelector('label[for="' + input.id + '"]');
            if (label) {
                key = label.getAttribute('data-i18n');
            }
        }
        return key ? t(key) : '';
    }

    function allowsEmptyValue(input) {
        return input.id === 'txtAddUserPolicyDelay' || input.classList.contains('fsrm-policy-delay');
    }

    function validateNumberInput(input) {
        clearFieldError(input);
        if (input.disabled) {
            return true;
        }

        var raw = String(input.value).trim();
        if (raw === '' && allowsEmptyValue(input)) {
            return true;
        }

        var min = parseInt(input.getAttribute('min'), 10);
        var max = parseInt(input.getAttribute('max'), 10);
        var label = getFieldLabel(input);

        if (raw === '' || !/^\d+$/.test(raw)) {
            setFieldError(input, t('error.number', label, min, max));
            return false;
        }

        var value = parseInt(raw, 10);
        if (value < min || value > max) {
            setFieldError(input, t('error.range', label, min, max));
            return false;
        }

        return true;
    }

    function validateRewritesInput() {
        var input = txtStrmDirectRedirectUrlRewrites;
        clearFieldError(input);
        if (input.disabled) {
            return true;
        }

        var lines = String(input.value).split(/\r?\n/);
        for (var i = 0; i < lines.length; i++) {
            var line = lines[i].trim();
            if (!line) {
                continue;
            }
            var arrow = line.indexOf('=>');
            if (arrow <= 0 || !line.substring(arrow + 2).trim()) {
                setFieldError(input, t('error.rewrites', i + 1));
                return false;
            }
        }
        return true;
    }

    function validateForm() {
        var firstInvalid = null;
        var inputs = form.querySelectorAll('input[type="number"]');
        for (var i = 0; i < inputs.length; i++) {
            var input = inputs[i];
            if (!validateNumberInput(input) && !firstInvalid) {
                firstInvalid = input;
            }
        }

        if (!validateRewritesInput() && !firstInvalid) {
            firstInvalid = txtStrmDirectRedirectUrlRewrites;
        }

        return firstInvalid;
    }

    function focusInvalidField(input) {
        if (!input) {
            return;
        }

        var panel = input.closest('.fsrm-tab-panel');
        if (panel) {
            activateTab(panel.getAttribute('data-panel'));
        }

        if (typeof input.scrollIntoView === 'function') {
            try {
                input.scrollIntoView({ block: 'center', behavior: 'smooth' });
            } catch (e) {
                input.scrollIntoView();
            }
        }
        try {
            input.focus({ preventScroll: true });
        } catch (e2) {
            input.focus();
        }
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
            clearFieldError(delayInput);
        }
    }

    function createPolicyRow(policy) {
        var row = document.createElement('div');
        row.className = 'fsrm-policy-row';

        var nameCell = document.createElement('div');
        nameCell.className = 'fsrm-policy-name';
        nameCell.textContent = findUserName(policy.UserId);
        nameCell.title = String(policy.UserId);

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

        var delayCell = document.createElement('div');
        delayCell.className = 'fsrm-policy-cell fsrm-field';

        var delayInput = document.createElement('input');
        delayInput.type = 'number';
        delayInput.min = '0';
        delayInput.max = '3600';
        delayInput.step = '1';
        delayInput.className = 'emby-input fsrm-control fsrm-control-sm fsrm-policy-delay';
        delayInput.style.cssText = 'margin: 0;';
        delayInput.setAttribute('data-label-key', 'config.backgroundDelay');
        delayInput.setAttribute('aria-label', t('config.backgroundDelay'));
        delayInput.placeholder = t('userPolicy.inheritGlobal', globalDelaySeconds);
        delayInput.value = policy.BackgroundProbeDelaySeconds === null
            || policy.BackgroundProbeDelaySeconds === undefined
            ? ''
            : String(policy.BackgroundProbeDelaySeconds);
        delayCell.appendChild(delayInput);

        var removeBtn = document.createElement('button');
        removeBtn.type = 'button';
        removeBtn.className = 'raised fsrm-row-remove';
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
            if (delayInput.value.trim() === '') {
                clearFieldError(delayInput);
                policy.BackgroundProbeDelaySeconds = null;
                return;
            }

            if (!validateNumberInput(delayInput)) {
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
        row.appendChild(delayCell);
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

    function renderStrmPathPrivacyUsers() {
        if (!strmPathPrivacyUsers || !strmPathPrivacyUsersEmpty) {
            return;
        }

        var selected = {};
        strmPathAllowedUserIds.forEach(function (id) {
            selected[policyKey(id)] = true;
        });

        var selectable = users.filter(function (user) {
            return !user.IsAdministrator;
        });

        strmPathPrivacyUsers.innerHTML = '';
        strmPathPrivacyUsersEmpty.style.display = selectable.length ? 'none' : 'block';

        selectable.forEach(function (user) {
            var label = document.createElement('label');
            label.className = 'fsrm-access-check';

            var checkbox = document.createElement('input');
            checkbox.type = 'checkbox';
            checkbox.value = policyKey(user.Id);
            checkbox.checked = selected[checkbox.value] === true;
            checkbox.addEventListener('change', function () {
                strmPathAllowedUserIds = collectStrmPathAllowedUserIds();
            });

            var name = document.createElement('span');
            name.textContent = user.Name;

            label.appendChild(checkbox);
            label.appendChild(name);
            strmPathPrivacyUsers.appendChild(label);
        });
    }

    function collectStrmPathAllowedUserIds() {
        var ids = [];
        if (!strmPathPrivacyUsers || !usersLoaded) {
            return strmPathAllowedUserIds.slice();
        }

        var inputs = strmPathPrivacyUsers.querySelectorAll('input[type="checkbox"]');
        for (var i = 0; i < inputs.length; i++) {
            if (inputs[i].checked) {
                ids.push(inputs[i].value);
            }
        }

        return normalizeStrmPathAllowedUserIds(ids);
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

    function newAccessRuleId() {
        if (window.crypto && typeof window.crypto.randomUUID === 'function') {
            return window.crypto.randomUUID();
        }

        return 'xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx'.replace(/[xy]/g, function (c) {
            var r = Math.random() * 16 | 0;
            var v = c === 'x' ? r : (r & 0x3 | 0x8);
            return v.toString(16);
        });
    }

    function normalizeRuleLines(value) {
        var list = value;
        if (typeof list === 'string') {
            list = list.split(/\r?\n/);
        }
        if (!Array.isArray(list)) {
            return [];
        }

        var result = [];
        list.forEach(function (item) {
            if (item === null || item === undefined) {
                return;
            }
            var text = String(item).trim();
            if (text) {
                result.push(text);
            }
        });
        return result;
    }

    function normalizeAccessRules(raw) {
        if (!Array.isArray(raw)) {
            return [];
        }

        var seen = {};
        var result = [];
        raw.forEach(function (item) {
            if (!item) {
                return;
            }

            var id = String(item.Id || '').toLowerCase();
            if (!id || seen[id]) {
                id = newAccessRuleId();
            }
            seen[id] = true;

            result.push({
                Id: id,
                Name: typeof item.Name === 'string' ? item.Name.trim() : '',
                Enabled: item.Enabled !== false,
                Domains: normalizeRuleLines(item.Domains),
                Clients: normalizeRuleLines(item.Clients)
            });
        });
        return result;
    }

    function normalizeAccessDomain(value) {
        var text = String(value || '').trim();
        if (text.charAt(text.length - 1) === '.') {
            text = text.slice(0, -1);
        }
        if (!text || text.length > 253) {
            return null;
        }
        if (/[\u0000-\u0020\u007F-\u009F\/\\:*?#@\[\]\u2028\u2029]/.test(text)) {
            return null;
        }

        var ascii;
        try {
            ascii = new URL('http://' + text + '/').hostname.toLowerCase();
        } catch (e) {
            return null;
        }

        if (!ascii || ascii.length > 253 || ascii.indexOf('[') >= 0 || ascii.indexOf(':') >= 0) {
            return null;
        }
        if (/^\d{1,3}(\.\d{1,3}){3}$/.test(ascii)) {
            return null;
        }
        if (ascii.indexOf('.') < 0 && /^\d+$/.test(ascii)) {
            return null;
        }

        var labels = ascii.split('.');
        for (var i = 0; i < labels.length; i++) {
            var label = labels[i];
            if (!label || label.length > 63) {
                return null;
            }
            if (label.charAt(0) === '-' || label.charAt(label.length - 1) === '-') {
                return null;
            }
            if (!/^[a-z0-9-]+$/.test(label)) {
                return null;
            }
        }
        return ascii;
    }

    function normalizeAccessClient(value) {
        var text = String(value || '').trim();
        if (text.length < 2 || text.length > 128) {
            return null;
        }
        if (/[\u0000-\u001F\u007F-\u009F\u2028\u2029]/.test(text)) {
            return null;
        }
        return text;
    }

    function parseRuleList(value, normalizer) {
        var lines = normalizeRuleLines(value);
        var seen = {};
        var items = [];
        var invalid = [];
        lines.forEach(function (line) {
            var normalized = normalizer(line);
            if (!normalized) {
                invalid.push(line);
                return;
            }
            var key = normalized.toLowerCase();
            if (seen[key]) {
                return;
            }
            seen[key] = true;
            items.push(normalized);
        });
        return { Items: items, Invalid: invalid };
    }

    function validateAccessRuleDraft(name, domainsRaw, clientsRaw) {
        var ruleName = typeof name === 'string' ? name.trim() : '';
        if (ruleName.length > 64) {
            return { ok: false, message: t('accessControl.nameTooLong') };
        }

        var domains = parseRuleList(domainsRaw, normalizeAccessDomain);
        if (domains.Invalid.length) {
            return { ok: false, message: t('accessControl.invalidDomain', domains.Invalid[0]) };
        }

        var clients = parseRuleList(clientsRaw, normalizeAccessClient);
        if (clients.Invalid.length) {
            return { ok: false, message: t('accessControl.invalidClient', clients.Invalid[0]) };
        }

        if (!domains.Items.length || !clients.Items.length) {
            return { ok: false, message: t('accessControl.invalidEmpty') };
        }
        if (domains.Items.length > 50) {
            return { ok: false, message: t('accessControl.tooManyDomains') };
        }
        if (clients.Items.length > 50) {
            return { ok: false, message: t('accessControl.tooManyClients') };
        }

        return {
            ok: true,
            name: ruleName,
            domains: domains.Items,
            clients: clients.Items
        };
    }

    function findAccessRuleIndex(id) {
        for (var i = 0; i < accessRules.length; i++) {
            if (String(accessRules[i].Id).toLowerCase() === String(id).toLowerCase()) {
                return i;
            }
        }
        return -1;
    }

    function openAccessRuleEditor(rule) {
        accessRuleEditingId = rule ? rule.Id : null;
        lblAccessRuleEditorTitle.textContent = t(rule ? 'accessControl.editorEdit' : 'accessControl.editorAdd');
        txtAccessRuleName.value = rule ? (rule.Name || '') : '';
        chkAccessRuleEnabled.checked = rule ? rule.Enabled !== false : true;
        txtAccessRuleDomains.value = rule ? rule.Domains.join('\n') : '';
        txtAccessRuleClients.value = rule ? rule.Clients.join('\n') : '';
        lblAccessRuleError.textContent = '';
        accessRuleEditor.hidden = false;

        try {
            txtAccessRuleDomains.focus({ preventScroll: true });
        } catch (e) {
            txtAccessRuleDomains.focus();
        }
    }

    function closeAccessRuleEditor() {
        accessRuleEditingId = null;
        accessRuleEditor.hidden = true;
        lblAccessRuleError.textContent = '';
    }

    function createAccessRuleRow(rule) {
        var row = document.createElement('div');
        row.className = 'fsrm-access-rule';

        var main = document.createElement('div');
        main.className = 'fsrm-access-rule-main';

        var nameLine = document.createElement('div');
        nameLine.className = 'fsrm-access-rule-name';

        var name = document.createElement('span');
        name.textContent = rule.Name || t('accessControl.nameFallback');
        nameLine.appendChild(name);

        var badge = document.createElement('span');
        badge.className = 'fsrm-access-badge';
        badge.textContent = t(rule.Enabled ? 'accessControl.statusEnabled' : 'accessControl.statusDisabled');
        nameLine.appendChild(badge);
        main.appendChild(nameLine);

        var domains = document.createElement('div');
        domains.className = 'fsrm-access-rule-meta';
        domains.textContent = t('accessControl.domainsSummary') + (rule.Domains.join(', ') || '-');
        main.appendChild(domains);

        var clients = document.createElement('div');
        clients.className = 'fsrm-access-rule-meta';
        clients.textContent = t('accessControl.clientsSummary') + (rule.Clients.join(', ') || '-');
        main.appendChild(clients);

        var actions = document.createElement('div');
        actions.className = 'fsrm-access-rule-actions';

        var edit = document.createElement('button');
        edit.type = 'button';
        edit.className = 'raised fsrm-row-remove';
        edit.textContent = t('accessControl.edit');
        edit.addEventListener('click', function () {
            openAccessRuleEditor(rule);
        });
        actions.appendChild(edit);

        var remove = document.createElement('button');
        remove.type = 'button';
        remove.className = 'raised fsrm-row-remove';
        remove.textContent = t('accessControl.delete');
        remove.addEventListener('click', function () {
            accessRules = accessRules.filter(function (item) {
                return item.Id !== rule.Id;
            });
            if (accessRuleEditingId === rule.Id) {
                closeAccessRuleEditor();
            }
            renderAccessRules();
        });
        actions.appendChild(remove);

        row.appendChild(main);
        row.appendChild(actions);
        return row;
    }

    function renderAccessRules() {
        accessRuleRows.innerHTML = '';
        accessRuleEmpty.style.display = accessRules.length ? 'none' : 'block';
        accessRules.forEach(function (rule) {
            accessRuleRows.appendChild(createAccessRuleRow(rule));
        });
    }

    function commitAccessRuleEditor() {
        if (accessRuleEditor.hidden) {
            return true;
        }

        if (!accessRuleEditingId && accessRules.length >= 100) {
            lblAccessRuleError.textContent = t('accessControl.tooManyRules');
            return false;
        }

        var result = validateAccessRuleDraft(
            txtAccessRuleName.value,
            txtAccessRuleDomains.value,
            txtAccessRuleClients.value);
        if (!result.ok) {
            lblAccessRuleError.textContent = result.message;
            return false;
        }

        var normalized = {
            Id: accessRuleEditingId || newAccessRuleId(),
            Name: result.name,
            Enabled: chkAccessRuleEnabled.checked,
            Domains: result.domains,
            Clients: result.clients
        };

        var index = accessRuleEditingId ? findAccessRuleIndex(accessRuleEditingId) : -1;
        if (index >= 0) {
            accessRules[index] = normalized;
        } else {
            accessRules.push(normalized);
        }

        renderAccessRules();
        closeAccessRuleEditor();
        return true;
    }

    function collectAccessRules() {
        return accessRules.map(function (rule) {
            return {
                Id: rule.Id,
                Name: (rule.Name || '').trim(),
                Enabled: rule.Enabled !== false,
                Domains: rule.Domains.slice(),
                Clients: rule.Clients.slice()
            };
        });
    }

    function validateAccessRulesForSave() {
        if (accessRules.length > 100) {
            return t('accessControl.tooManyRules');
        }

        for (var i = 0; i < accessRules.length; i++) {
            var rule = accessRules[i];
            var result = validateAccessRuleDraft(rule.Name, rule.Domains, rule.Clients);
            if (!result.ok) {
                return result.message;
            }
            rule.Name = result.name;
            rule.Domains = result.domains;
            rule.Clients = result.clients;
        }

        if (chkEnableAccessControl.checked && accessRules.length === 0) {
            return t('accessControl.enableNeedsRule');
        }

        return '';
    }

    function accessControlConfirmationMessage() {
        if (!chkEnableAccessControl.checked || accessRules.length === 0) {
            return '';
        }

        var currentHost = normalizeAccessDomain(window.location.hostname) || '';
        var selfHost = currentHost && accessRules.some(function (rule) {
            return rule.Enabled !== false && rule.Domains.some(function (domain) {
                return normalizeAccessDomain(domain) === currentHost;
            });
        });

        return selfHost
            ? t('accessControl.confirmSelfHost', window.location.hostname)
            : t('accessControl.confirmSave');
    }

    btnAddAccessRule.addEventListener('click', function () {
        if (accessRules.length >= 100) {
            setSaveStatus(t('accessControl.tooManyRules'), 'error');
            return;
        }
        openAccessRuleEditor(null);
    });

    btnSaveAccessRule.addEventListener('click', function () {
        commitAccessRuleEditor();
    });

    btnCancelAccessRule.addEventListener('click', function () {
        closeAccessRuleEditor();
    });

    var txtRatingsMdbListApiKey = view.querySelector('#txtRatingsMdbListApiKey');
    var txtRatingsTmdbApiKey = view.querySelector('#txtRatingsTmdbApiKey');
    var txtRatingsKinopoiskApiKey = view.querySelector('#txtRatingsKinopoiskApiKey');
    var chkRatingsEnableMdbList = view.querySelector('#chkRatingsEnableMdbList');
    var chkRatingsEnableTmdb = view.querySelector('#chkRatingsEnableTmdb');
    var chkRatingsEnableAniList = view.querySelector('#chkRatingsEnableAniList');
    var chkRatingsEnableKinopoisk = view.querySelector('#chkRatingsEnableKinopoisk');
    var chkRatingsEnableDouban = view.querySelector('#chkRatingsEnableDouban');
    var chkRatingsEnableAllocine = view.querySelector('#chkRatingsEnableAllocine');
    var chkRatingsEnableCertifications = view.querySelector('#chkRatingsEnableCertifications');
    var chkRatingsEnableEpisodeRatings = view.querySelector('#chkRatingsEnableEpisodeRatings');
    var chkRatingsEnableWebInjection = view.querySelector('#chkRatingsEnableWebInjection');
    var chkWebRatingsInjection = view.querySelector('#chkWebRatingsInjection');
    var chkRatingsHideBuiltIn = view.querySelector('#chkRatingsHideBuiltIn');
    var chkRatingsShowTooltip = view.querySelector('#chkRatingsShowTooltip');
    var txtRatingsMaxPerItem = view.querySelector('#txtRatingsMaxPerItem');
    var txtRatingsCacheMinutes = view.querySelector('#txtRatingsCacheMinutes');
    var txtRatingsCacheRetentionDays = view.querySelector('#txtRatingsCacheRetentionDays');
    var txtRatingsMaxCacheEntries = view.querySelector('#txtRatingsMaxCacheEntries');
    var txtRatingsPrewarmMaxItems = view.querySelector('#txtRatingsPrewarmMaxItems');
    var txtRatingsPrewarmConcurrency = view.querySelector('#txtRatingsPrewarmConcurrency');
    var txtRatingsTimeoutSeconds = view.querySelector('#txtRatingsTimeoutSeconds');
    var txtRatingsEnrichmentGraceMs = view.querySelector('#txtRatingsEnrichmentGraceMs');
    var txtRatingsHttpProxy = view.querySelector('#txtRatingsHttpProxy');
    var txtRatingsFailureThreshold = view.querySelector('#txtRatingsFailureThreshold');
    var txtRatingsCooldownMinutes = view.querySelector('#txtRatingsCooldownMinutes');
    var txtRatingsRateLimitPerMinute = view.querySelector('#txtRatingsRateLimitPerMinute');
    var chkRatingsRequireAuth = view.querySelector('#chkRatingsRequireAuth');
    var chkRatingsExposeErrors = view.querySelector('#chkRatingsExposeErrors');
    var btnClearRatingsCache = view.querySelector('#btnClearRatingsCache');
    var lblRatingsClearStatus = view.querySelector('#lblRatingsClearStatus');
    var ratingsHealthLink = view.querySelector('#ratingsHealthLink');

    function clampRatingsInt(raw, fallback, min, max) {
        var parsed = parseInt(raw, 10);
        if (isNaN(parsed)) {
            return fallback;
        }
        return Math.min(max, Math.max(min, parsed));
    }

    function syncRatingsWebInjection(checked) {
        if (chkRatingsEnableWebInjection) {
            chkRatingsEnableWebInjection.checked = checked;
        }
        if (chkWebRatingsInjection) {
            chkWebRatingsInjection.checked = checked;
        }
    }

    if (chkRatingsEnableWebInjection) {
        chkRatingsEnableWebInjection.addEventListener('change', function () {
            syncRatingsWebInjection(chkRatingsEnableWebInjection.checked);
        });
    }

    if (chkWebRatingsInjection) {
        chkWebRatingsInjection.addEventListener('change', function () {
            syncRatingsWebInjection(chkWebRatingsInjection.checked);
        });
    }

    function updateRatingsHealthLink() {
        if (!ratingsHealthLink) {
            return;
        }
        var url = (window.ApiClient && typeof window.ApiClient.getUrl === 'function')
            ? window.ApiClient.getUrl('Ratings/v1/health')
            : '/Ratings/v1/health';
        ratingsHealthLink.href = url;
        ratingsHealthLink.textContent = url;
    }

    function loadRatingsConfig(config) {
        var ratings = (config && config.Ratings) ? config.Ratings : {};
        txtRatingsMdbListApiKey.value = ratings.MdbListApiKey || '';
        txtRatingsTmdbApiKey.value = ratings.TmdbApiKey || '';
        txtRatingsKinopoiskApiKey.value = ratings.KinopoiskApiKey || '';
        chkRatingsEnableMdbList.checked = ratings.EnableMdbList !== false;
        chkRatingsEnableTmdb.checked = ratings.EnableTmdb !== false;
        chkRatingsEnableAniList.checked = ratings.EnableAniList === true;
        chkRatingsEnableKinopoisk.checked = ratings.EnableKinopoisk === true;
        chkRatingsEnableDouban.checked = ratings.EnableDouban === true;
        chkRatingsEnableAllocine.checked = ratings.EnableAllocine === true;
        chkRatingsEnableCertifications.checked = ratings.EnableCertifications === true;
        chkRatingsEnableEpisodeRatings.checked = ratings.EnableEpisodeRatings !== false;
        syncRatingsWebInjection(ratings.EnableWebInjection === true);
        chkRatingsHideBuiltIn.checked = ratings.HideBuiltInRatings !== false;
        chkRatingsShowTooltip.checked = ratings.ShowSourceTooltip !== false;
        txtRatingsMaxPerItem.value = clampRatingsInt(ratings.MaxRatingsPerItem, 6, 1, 20);
        txtRatingsCacheMinutes.value = clampRatingsInt(ratings.CacheMinutes, 720, 0, 43200);
        txtRatingsCacheRetentionDays.value = clampRatingsInt(ratings.CacheRetentionDays, 30, 1, 365);
        txtRatingsMaxCacheEntries.value = clampRatingsInt(ratings.MaxCacheEntries, 20000, 500, 100000);
        txtRatingsPrewarmMaxItems.value = clampRatingsInt(ratings.PrewarmMaxItems, 200, 10, 5000);
        txtRatingsPrewarmConcurrency.value = clampRatingsInt(ratings.PrewarmConcurrency, 2, 1, 5);
        txtRatingsTimeoutSeconds.value = clampRatingsInt(ratings.TimeoutSeconds, 8, 2, 60);
        txtRatingsEnrichmentGraceMs.value = clampRatingsInt(ratings.EnrichmentGraceMs, 1200, 0, 15000);
        txtRatingsHttpProxy.value = ratings.HttpProxy || '';
        txtRatingsFailureThreshold.value = clampRatingsInt(ratings.FailureThreshold, 3, 1, 20);
        txtRatingsCooldownMinutes.value = clampRatingsInt(ratings.CooldownMinutes, 10, 1, 1440);
        txtRatingsRateLimitPerMinute.value = clampRatingsInt(ratings.RateLimitPerMinute, 120, 0, 6000);
        chkRatingsRequireAuth.checked = ratings.RequireAuthentication !== false;
        chkRatingsExposeErrors.checked = ratings.ExposeErrors === true;
        updateRatingsHealthLink();
    }

    function collectRatingsConfig(config) {
        var ratings = (config && config.Ratings) ? config.Ratings : {};
        ratings.MdbListApiKey = txtRatingsMdbListApiKey.value.trim();
        ratings.TmdbApiKey = txtRatingsTmdbApiKey.value.trim();
        ratings.KinopoiskApiKey = txtRatingsKinopoiskApiKey.value.trim();
        ratings.EnableMdbList = chkRatingsEnableMdbList.checked;
        ratings.EnableTmdb = chkRatingsEnableTmdb.checked;
        ratings.EnableAniList = chkRatingsEnableAniList.checked;
        ratings.EnableKinopoisk = chkRatingsEnableKinopoisk.checked;
        ratings.EnableDouban = chkRatingsEnableDouban.checked;
        ratings.EnableAllocine = chkRatingsEnableAllocine.checked;
        ratings.EnableCertifications = chkRatingsEnableCertifications.checked;
        ratings.EnableEpisodeRatings = chkRatingsEnableEpisodeRatings.checked;
        ratings.EnableWebInjection = chkRatingsEnableWebInjection.checked;
        ratings.HideBuiltInRatings = chkRatingsHideBuiltIn.checked;
        ratings.ShowSourceTooltip = chkRatingsShowTooltip.checked;
        ratings.MaxRatingsPerItem = clampRatingsInt(txtRatingsMaxPerItem.value, 6, 1, 20);
        ratings.CacheMinutes = clampRatingsInt(txtRatingsCacheMinutes.value, 720, 0, 43200);
        ratings.CacheRetentionDays = clampRatingsInt(txtRatingsCacheRetentionDays.value, 30, 1, 365);
        ratings.MaxCacheEntries = clampRatingsInt(txtRatingsMaxCacheEntries.value, 20000, 500, 100000);
        ratings.PrewarmMaxItems = clampRatingsInt(txtRatingsPrewarmMaxItems.value, 200, 10, 5000);
        ratings.PrewarmConcurrency = clampRatingsInt(txtRatingsPrewarmConcurrency.value, 2, 1, 5);
        ratings.TimeoutSeconds = clampRatingsInt(txtRatingsTimeoutSeconds.value, 8, 2, 60);
        ratings.EnrichmentGraceMs = clampRatingsInt(txtRatingsEnrichmentGraceMs.value, 1200, 0, 15000);
        ratings.HttpProxy = txtRatingsHttpProxy.value.trim();
        ratings.FailureThreshold = clampRatingsInt(txtRatingsFailureThreshold.value, 3, 1, 20);
        ratings.CooldownMinutes = clampRatingsInt(txtRatingsCooldownMinutes.value, 10, 1, 1440);
        ratings.RateLimitPerMinute = clampRatingsInt(txtRatingsRateLimitPerMinute.value, 120, 0, 6000);
        ratings.RequireAuthentication = chkRatingsRequireAuth.checked;
        ratings.ExposeErrors = chkRatingsExposeErrors.checked;
        txtRatingsMaxPerItem.value = ratings.MaxRatingsPerItem;
        txtRatingsCacheMinutes.value = ratings.CacheMinutes;
        txtRatingsCacheRetentionDays.value = ratings.CacheRetentionDays;
        txtRatingsMaxCacheEntries.value = ratings.MaxCacheEntries;
        txtRatingsPrewarmMaxItems.value = ratings.PrewarmMaxItems;
        txtRatingsPrewarmConcurrency.value = ratings.PrewarmConcurrency;
        txtRatingsTimeoutSeconds.value = ratings.TimeoutSeconds;
        txtRatingsEnrichmentGraceMs.value = ratings.EnrichmentGraceMs;
        txtRatingsFailureThreshold.value = ratings.FailureThreshold;
        txtRatingsCooldownMinutes.value = ratings.CooldownMinutes;
        txtRatingsRateLimitPerMinute.value = ratings.RateLimitPerMinute;
        return ratings;
    }

    if (btnClearRatingsCache) {
        btnClearRatingsCache.addEventListener('click', function () {
            btnClearRatingsCache.disabled = true;
            if (lblRatingsClearStatus) {
                lblRatingsClearStatus.classList.remove('is-error');
                lblRatingsClearStatus.textContent = t('ratings.clearingCache');
            }

            ApiClient.ajax({
                url: ApiClient.getUrl('Ratings/v1/cache/clear'),
                type: 'POST',
                dataType: 'json'
            }).then(function (data) {
                if (window.jellyfinRatings && typeof window.jellyfinRatings.clearClientCache === 'function') {
                    window.jellyfinRatings.clearClientCache();
                }
                if (lblRatingsClearStatus) {
                    lblRatingsClearStatus.classList.remove('is-error');
                    lblRatingsClearStatus.textContent = t('ratings.clearedCache', (data && data.cleared) || 0);
                }
            }).catch(function () {
                if (lblRatingsClearStatus) {
                    lblRatingsClearStatus.classList.add('is-error');
                    lblRatingsClearStatus.textContent = t('ratings.clearCacheFailed');
                }
            }).finally(function () {
                btnClearRatingsCache.disabled = false;
            });
        });
    }
    function loadUsers() {
        return ApiClient.getUsers().then(function (list) {
            users = (list || []).map(function (user) {
                return {
                    Id: user.Id,
                    Name: user.Name || String(user.Id),
                    IsAdministrator: !!(user.Policy && user.Policy.IsAdministrator === true)
                };
            });
            usersLoaded = true;
            renderUserPolicies();
            renderStrmPathPrivacyUsers();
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
            updateIsoProbeState();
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
            chkEnableAccessControl.checked = config.EnableAccessControl === true;
            accessRules = normalizeAccessRules(config.AccessControlRules);
            closeAccessRuleEditor();
            renderAccessRules();
            chkEnableStrmPathPrivacy.checked = config.EnableStrmPathPrivacy === true;
            strmPathAllowedUserIds = normalizeStrmPathAllowedUserIds(config.StrmPathAllowedUserIds);
            renderStrmPathPrivacyUsers();
            chkEnableIntroOutroFetch.checked = config.EnableIntroOutroFetch === true;
            chkIntroOutroSkipExistingSegments.checked = config.IntroOutroSkipExistingSegments !== false;
            chkIntroOutroAllowMissingRuntime.checked = config.IntroOutroAllowMissingRuntime === true;
            chkIntroOutroWebCard.checked = config.EnableWebIntroOutroCard === true;
            chkWebExternalPlayers.checked = config.EnableWebExternalPlayers !== false;
            chkWebSeriesProbe.checked = config.EnableWebSeriesProbe !== false;
            chkWebIconMetadataCss.checked = config.EnableWebIconMetadataCss === true;
            chkWebAbyssThemeCss.checked = config.EnableWebAbyssThemeCss === true;
            loadRatingsConfig(config);
            txtIntroOutroTheIntroDbApiKey.value = config.IntroOutroTheIntroDbApiKey || '';
            txtIntroOutroTheOtherDbApiKey.value = config.IntroOutroTheOtherDbApiKey || '';
            introOutroSelection = normalizeIntroOutroSelection(config.IntroOutroLibraries);
            if (introOutroLibrariesLoaded) {
                renderIntroOutroLibraries();
            }
            loadIntroOutroLibraries();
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
        clearRequested = false;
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
        if (!validateNumberInput(txtAddDelay)) {
            focusInvalidField(txtAddDelay);
            return;
        }
        var delay = txtAddDelay.value.trim() === '' ? null : clampDelaySeconds(txtAddDelay.value);

        userPolicies = userPolicies.filter(function (policy) {
            return policyKey(policy.UserId) !== policyKey(userId);
        });
        userPolicies.push({
            UserId: userId,
            Mode: mode,
            BackgroundProbeDelaySeconds: mode === 'InstantBackgroundProbe' ? delay : null
        });

        txtAddDelay.value = '';
        clearFieldError(txtAddDelay);
        renderUserPolicies();
    });

    function updateAddRowState() {
        var background = selectAddMode.value === 'InstantBackgroundProbe';
        txtAddDelay.disabled = !background;
        txtAddDelay.style.opacity = background ? '1' : '0.45';
        txtAddDelay.placeholder = t('userPolicy.inheritGlobal', globalDelaySeconds);
        if (!background) {
            txtAddDelay.value = '';
            clearFieldError(txtAddDelay);
        }
    }

    selectAddMode.addEventListener('change', updateAddRowState);

    form.addEventListener('submit', function (e) {
        e.preventDefault();

        var firstInvalid = validateForm();
        if (firstInvalid) {
            setSaveStatus(t('save.invalid'), 'error');
            focusInvalidField(firstInvalid);
            return;
        }

        if (!accessRuleEditor.hidden && !commitAccessRuleEditor()) {
            setSaveStatus(t('save.invalid'), 'error');
            activateTab('clients');
            return;
        }

        var accessError = validateAccessRulesForSave();
        if (accessError) {
            setSaveStatus(accessError, 'error');
            activateTab('clients');
            return;
        }

        var accessMessage = accessControlConfirmationMessage();
        if (accessMessage) {
            confirmDanger(accessMessage, t('accessControl.confirmTitle')).then(function (confirmed) {
                if (confirmed) {
                    saveConfiguration();
                }
            });
            return;
        }

        saveConfiguration();
    });

    function saveConfiguration() {
        setSaveStatus('');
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
            config.EnableAccessControl = chkEnableAccessControl.checked;
            config.AccessControlRules = collectAccessRules();
            config.EnableStrmPathPrivacy = chkEnableStrmPathPrivacy.checked;
            config.StrmPathAllowedUserIds = collectStrmPathAllowedUserIds();
            config.EnableIntroOutroFetch = chkEnableIntroOutroFetch.checked;
            config.IntroOutroSkipExistingSegments = chkIntroOutroSkipExistingSegments.checked;
            config.IntroOutroAllowMissingRuntime = chkIntroOutroAllowMissingRuntime.checked;
            config.EnableWebIntroOutroCard = chkIntroOutroWebCard.checked;
            config.EnableWebExternalPlayers = chkWebExternalPlayers.checked;
            config.EnableWebSeriesProbe = chkWebSeriesProbe.checked;
            config.EnableWebIconMetadataCss = chkWebIconMetadataCss.checked;
            config.EnableWebAbyssThemeCss = chkWebAbyssThemeCss.checked;
            config.Ratings = collectRatingsConfig(config);
            config.IntroOutroTheIntroDbApiKey = txtIntroOutroTheIntroDbApiKey.value.trim();
            config.IntroOutroTheOtherDbApiKey = txtIntroOutroTheOtherDbApiKey.value.trim();
            if (introOutroLibrariesLoaded) {
                config.IntroOutroLibraries = collectIntroOutroLibraries();
            }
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
            return ApiClient.updatePluginConfiguration(pluginId, config).then(function () {
                Dashboard.processPluginConfigurationUpdateResult();

                globalDelaySeconds = config.BackgroundProbeDelaySeconds;
                userPolicies = normalizePolicies(config.UserPolicies);
                renderUserPolicies();
                accessRules = normalizeAccessRules(config.AccessControlRules);
                closeAccessRuleEditor();
                renderAccessRules();
                strmPathAllowedUserIds = normalizeStrmPathAllowedUserIds(config.StrmPathAllowedUserIds);
                renderStrmPathPrivacyUsers();
                updateAddRowState();
                setSaveStatus(t('save.saved'), 'success');
            });
        }).catch(function () {
            setSaveStatus(t('save.failed'), 'error');
        });
    }

    form.addEventListener('blur', function (e) {
        var target = e.target;
        if (!target || !target.matches) {
            return;
        }
        if (target.matches('input[type="number"]')) {
            validateNumberInput(target);
        } else if (target === txtStrmDirectRedirectUrlRewrites) {
            validateRewritesInput();
        }
    }, true);

    form.addEventListener('input', function (e) {
        var target = e.target;
        if (!target || !target.matches) {
            return;
        }
        if (target === txtStrmDirectRedirectUrlRewrites || target.matches('input[type="number"]')) {
            clearFieldError(target);
        }
    });

    chkSkipProbeForUnprobed.addEventListener('change', updateUnprobedPlaybackState);
    selectUnprobedPlaybackMode.addEventListener('change', updateUnprobedPlaybackState);
    chkEnableLiveTvDirectPlay.addEventListener('change', updateLiveTvDirectPlayState);
    chkEnableIsoProbe.addEventListener('change', updateIsoProbeState);
    chkEnableStrmDirectRedirect.addEventListener('change', updateStrmDirectRedirectState);
    chkStrmDirectRedirectFollow302.addEventListener('change', updateStrmDirectRedirectState);

    for (var tabIndex = 0; tabIndex < tabButtons.length; tabIndex++) {
        (function (index) {
            var tabButton = tabButtons[index];
            tabButton.addEventListener('click', function () {
                activateTab(tabButton.getAttribute('data-tab'));
            });
            tabButton.addEventListener('keydown', function (e) {
                if (e.key === 'ArrowRight' || e.key === 'ArrowLeft') {
                    e.preventDefault();
                    var step = e.key === 'ArrowRight' ? 1 : -1;
                    var next = (index + step + tabButtons.length) % tabButtons.length;
                    activateTab(tabButtons[next].getAttribute('data-tab'), true);
                } else if (e.key === 'Home') {
                    e.preventDefault();
                    activateTab(tabButtons[0].getAttribute('data-tab'), true);
                } else if (e.key === 'End') {
                    e.preventDefault();
                    activateTab(tabButtons[tabButtons.length - 1].getAttribute('data-tab'), true);
                }
            });
        })(tabIndex);
    }

    activateTab(currentTab);

    view.addEventListener('viewshow', function () {
        applyAbyssTheme();
        visible = true;
        activateTab(currentTab);
        applyTranslations();
        loadSummary();
        loadStatus().catch(function () {
        });
        loadIntroOutroCleanupStatus();
        updateRatingsHealthLink();
        loadConfig().then(loadUsers).catch(function () {
            setSaveStatus(t('load.failed'), 'error');
        });
        updateUnprobedPlaybackState();
        updateAddRowState();
        updateLiveTvDirectPlayState();
        updateStrmDirectRedirectState();
        updateIsoProbeState();
    });

    view.addEventListener('viewhide', function () {
        visible = false;
        stopPolling();
        stopIntroOutroCleanupPolling();

        if (summaryRetryTimer) {
            clearTimeout(summaryRetryTimer);
            summaryRetryTimer = null;
        }
    });
}
