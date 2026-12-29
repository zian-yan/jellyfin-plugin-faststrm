(function () {
    'use strict';

    if (window.__faststrmSeriesProbeCardLoaded) {
        return;
    }

    window.__faststrmSeriesProbeCardLoaded = true;

    var CARD_ID = 'faststrm-series-probe-card';
    var STYLE_ID = 'faststrm-series-probe-card-style';
    var MAX_READY_RETRIES = 15;
    var READY_RETRY_MS = 120;

    var scriptElement = document.currentScript;
    var basePath = normalizeBasePath(scriptElement && scriptElement.getAttribute('data-faststrm-base'));
    if (basePath === null) {
        basePath = deriveBasePath();
    }

    var strings = getStrings();
    var movieStrings = getMovieStrings();
    var state = {
        itemId: null,
        identityKey: null,
        requestSerial: 0,
        isAdmin: null,
        adminChecked: false,
        status: null,
        startPending: false,
        localMessage: '',
        pollTimer: null,
        readyRetryTimer: null,
        readyRetryCount: 0
    };
    var scheduled = false;
    var adminCache = { key: null, promise: null };

    function normalizeBasePath(value) {
        if (value === null || value === undefined) {
            return null;
        }

        var normalized = String(value).replace(/\/+$/, '');
        if (!normalized) {
            return '';
        }

        return normalized.charAt(0) === '/' ? normalized : '/' + normalized;
    }

    function deriveBasePath() {
        var path = window.location.pathname || '';
        var lower = path.toLowerCase();
        var index = lower.lastIndexOf('/web/');

        if (index < 0 && lower.length >= 4 && lower.slice(-4) === '/web') {
            index = lower.length - 4;
        }

        if (index < 0) {
            return '';
        }

        return normalizeBasePath(path.substring(0, index)) || '';
    }

    function isZh() {
        var language = '';
        try {
            language = navigator.language || (document.documentElement && document.documentElement.lang) || '';
        } catch (e) {
            language = '';
        }

        return String(language).toLowerCase().indexOf('zh') === 0;
    }

    function getStrings() {
        if (isZh()) {
            var lower = '';
            try {
                lower = String(navigator.language || '').toLowerCase();
            } catch (e) {
                lower = '';
            }

            var traditional = lower.indexOf('zh-hant') === 0
                || lower.indexOf('zh-tw') === 0
                || lower.indexOf('zh-hk') === 0
                || lower.indexOf('zh-mo') === 0;

            if (traditional) {
                return {
                    title: '單劇探測',
                    button: '探測',
                    probing: '探測中…',
                    summary: '共 {0} 條，已探測 {1} 條，未探測 {2} 條',
                    idle: '點擊「探測」只補充該劇尚未探測的媒體資訊，不覆蓋已有資料。',
                    running: '正在探測：已處理 {0} / {1} 條…',
                    completed: '探測成功：補充 {0} 條。',
                    completedPartial: '探測完成：成功補充 {0} 條，失敗 {1} 條。',
                    cancelled: '探測已取消：已補充 {0} 條。',
                    failedLog: '探測失敗，請查看伺服器日誌。',
                    targetNotFound: '探測失敗：找不到所選的劇集或電影。',
                    nothing: '該劇沒有尚未探測的媒體資訊。',
                    busy: '探測失敗：已有探測或清理任務正在執行，請稍後再試。',
                    requestFailed: '探測失敗：請求無法完成，請稍後再試。'
                };
            }

            return {
                title: '单剧探测',
                button: '探测',
                probing: '探测中…',
                summary: '共 {0} 条，已探测 {1} 条，未探测 {2} 条',
                idle: '点击「探测」只补充该剧尚未探测的媒体信息，不覆盖已有数据。',
                running: '正在探测：已处理 {0} / {1} 条…',
                completed: '探测成功：补充 {0} 条。',
                completedPartial: '探测完成：成功补充 {0} 条，失败 {1} 条。',
                cancelled: '探测已取消：已补充 {0} 条。',
                failedLog: '探测失败，请查看服务端日志。',
                targetNotFound: '探测失败：找不到所选的剧集或电影。',
                nothing: '该剧没有尚未探测的媒体信息。',
                busy: '探测失败：已有探测或清理任务正在执行，请稍后再试。',
                requestFailed: '探测失败：请求无法完成，请稍后再试。'
            };
        }

        return {
            title: 'Series probe',
            button: 'Probe',
            probing: 'Probing…',
            summary: '{0} items · {1} probed · {2} unprobed',
            idle: 'Probe only fills in this series\' unprobed media info and never overwrites existing data.',
            running: 'Probing: {0} / {1} processed…',
            completed: 'Probe succeeded: {0} item(s) supplemented.',
            completedPartial: 'Probe completed: {0} supplemented, {1} failed.',
            cancelled: 'Probe cancelled: {0} item(s) supplemented.',
            failedLog: 'Probe failed. Check the server log.',
            targetNotFound: 'Probe failed: the selected series or movie was not found.',
            nothing: 'This series has no unprobed media info.',
            busy: 'Probe failed: another probe or cleanup task is running. Try again later.',
            requestFailed: 'Probe failed: the request could not be completed. Try again later.'
        };
    }

    function getMovieStrings() {
        var movie = {};
        var source = getStrings();
        for (var key in source) {
            if (Object.prototype.hasOwnProperty.call(source, key)) {
                movie[key] = source[key];
            }
        }

        if (isZh()) {
            var lower = '';
            try {
                lower = String(navigator.language || '').toLowerCase();
            } catch (e) {
                lower = '';
            }

            var traditional = lower.indexOf('zh-hant') === 0
                || lower.indexOf('zh-tw') === 0
                || lower.indexOf('zh-hk') === 0
                || lower.indexOf('zh-mo') === 0;

            if (traditional) {
                movie.title = '單片探測';
                movie.idle = '點擊「探測」只補充該電影尚未探測的媒體資訊，不覆蓋已有資料。';
                movie.nothing = '該電影沒有尚未探測的媒體資訊。';
            } else {
                movie.title = '单片探测';
                movie.idle = '点击「探测」只补充该电影尚未探测的媒体信息，不覆盖已有数据。';
                movie.nothing = '该电影没有尚未探测的媒体信息。';
            }

            return movie;
        }

        movie.title = 'Movie probe';
        movie.idle = 'Probe only fills in this movie\'s unprobed media info and never overwrites existing data.';
        movie.nothing = 'This movie has no unprobed media info.';
        return movie;
    }

    function stringsForStatus(status) {
        var kind = String(pick(status, 'ItemKind') || 'Series').toLowerCase();
        return kind === 'movie' ? movieStrings : strings;
    }

    function format(template, values) {
        var result = template;
        for (var i = 0; i < values.length; i++) {
            result = result.replace('{' + i + '}', String(values[i]));
        }
        return result;
    }

    function hasAbyssTheme() {
        try {
            var computed = window.getComputedStyle(document.documentElement);
            return !!(computed.getPropertyValue('--abyss-accent').trim()
                || computed.getPropertyValue('--abyss-glass-tint').trim());
        } catch (e) {
            return false;
        }
    }

    function applyCardTheme(card) {
        if (!card) {
            return;
        }

        card.className = 'fsrm-series-probe-card' + (hasAbyssTheme() ? ' is-abyss' : '');
    }

    function parseQuery(query) {
        var result = {};

        query.split('&').forEach(function (part) {
            if (!part) {
                return;
            }

            var equals = part.indexOf('=');
            var key = equals < 0 ? part : part.substring(0, equals);
            var value = equals < 0 ? '' : part.substring(equals + 1);

            try {
                result[decodeURIComponent(key.replace(/\+/g, ' '))] =
                    decodeURIComponent(value.replace(/\+/g, ' '));
            } catch (e) {
            }
        });

        return result;
    }

    function getDetailsItemId() {
        var hash = window.location.hash || '';
        if (hash.indexOf('#!') === 0) {
            hash = hash.substring(2);
        } else if (hash.charAt(0) === '#') {
            hash = hash.substring(1);
        }

        var queryIndex = hash.indexOf('?');
        if (queryIndex < 0) {
            return null;
        }

        var route = hash.substring(0, queryIndex).replace(/^!?\/+/, '').replace(/\/+$/, '').toLowerCase();
        if (route !== 'details') {
            return null;
        }

        return parseQuery(hash.substring(queryIndex + 1)).id || null;
    }

    function apiUrl(path) {
        return basePath + '/' + path.replace(/^\/+/, '');
    }

    function endpointUrl(api, path) {
        try {
            if (typeof api.getUrl === 'function') {
                var resolved = api.getUrl(path);
                if (typeof resolved === 'string' && resolved.length > 0) {
                    return resolved;
                }
            }
        } catch (e) {
        }

        return apiUrl(path);
    }

    function currentApiBinding() {
        try {
            var api = window.ApiClient;
            if (!api) {
                return null;
            }

            var serverId = typeof api.serverId === 'function' ? api.serverId() : api._serverId;
            var userId = typeof api.getCurrentUserId === 'function' ? api.getCurrentUserId() : api._currentUserId;
            if (typeof serverId !== 'string' || !serverId
                || typeof userId !== 'string' || !userId) {
                return null;
            }

            return {
                api: api,
                serverId: serverId,
                userId: userId,
                key: serverId + '\n' + userId
            };
        } catch (e) {
            return null;
        }
    }

    function isStillCurrent(binding) {
        var current = currentApiBinding();
        return !!current && current.key === binding.key && current.api === binding.api;
    }

    function pick(data, name) {
        if (!data) {
            return undefined;
        }

        if (data[name] !== undefined) {
            return data[name];
        }

        var lower = name.charAt(0).toLowerCase() + name.substring(1);
        return data[lower];
    }

    function toNumber(value) {
        var number = Number(value);
        return isFinite(number) ? number : 0;
    }

    function isStatusPayload(data) {
        return !!data
            && pick(data, 'State') !== undefined
            && (pick(data, 'SeriesId') !== undefined || pick(data, 'ItemId') !== undefined);
    }

    function checkAdministrator(binding) {
        if (adminCache.key === binding.key && adminCache.promise) {
            return adminCache.promise;
        }

        var promise = new Promise(function (resolve) {
            try {
                var api = binding.api;
                if (typeof api.getCurrentUser !== 'function') {
                    // Let the admin-only API decide when the client has no user API.
                    resolve(true);
                    return;
                }

                Promise.resolve(api.getCurrentUser()).then(function (user) {
                    var policy = user && (user.Policy || user.policy);
                    var isAdministrator = policy && (policy.IsAdministrator !== undefined
                        ? policy.IsAdministrator
                        : policy.isAdministrator);
                    resolve(isAdministrator === true);
                }, function () {
                    resolve(false);
                });
            } catch (e) {
                resolve(false);
            }
        });

        adminCache.key = binding.key;
        adminCache.promise = promise;
        return promise;
    }

    function fetchStatus(itemId, binding) {
        var api = binding.api;
        var url = endpointUrl(api, 'FastStrm/SeriesProbe/Status?seriesId=' + encodeURIComponent(itemId));

        try {
            if (typeof api.getJSON === 'function') {
                return Promise.resolve(api.getJSON(url)).then(function (data) {
                    return isStillCurrent(binding) ? data : null;
                }, function () {
                    return null;
                });
            }

            if (typeof api.ajax === 'function') {
                return Promise.resolve(api.ajax({
                    type: 'GET',
                    url: url,
                    dataType: 'json'
                })).then(function (data) {
                    return isStillCurrent(binding) ? data : null;
                }, function () {
                    return null;
                });
            }
        } catch (e) {
        }

        return Promise.resolve(null);
    }

    function startRequest(itemId, binding) {
        var api = binding.api;
        var url = endpointUrl(api, 'FastStrm/SeriesProbe/Start?seriesId=' + encodeURIComponent(itemId));

        try {
            if (typeof api.ajax === 'function') {
                return Promise.resolve(api.ajax({
                    type: 'POST',
                    url: url,
                    dataType: 'json'
                }));
            }
        } catch (e) {
        }

        return Promise.reject(new Error('unsupported'));
    }

    function removeCard() {
        var cards = document.querySelectorAll('#' + CARD_ID);
        for (var i = 0; i < cards.length; i++) {
            if (cards[i].parentNode) {
                cards[i].parentNode.removeChild(cards[i]);
            }
        }
    }

    function findPrimaryContent() {
        var visibleCandidates = document.querySelectorAll('.itemDetailPage:not(.hide) .detailPagePrimaryContent');
        var firstVisiblePage = null;

        for (var v = 0; v < visibleCandidates.length; v++) {
            if (isVisible(visibleCandidates[v])) {
                return visibleCandidates[v];
            }

            if (!firstVisiblePage) {
                firstVisiblePage = visibleCandidates[v];
            }
        }

        if (firstVisiblePage) {
            return firstVisiblePage;
        }

        var candidates = document.querySelectorAll('.detailPagePrimaryContent');
        var first = null;

        for (var i = 0; i < candidates.length; i++) {
            if (isVisible(candidates[i])) {
                return candidates[i];
            }

            if (!first) {
                first = candidates[i];
            }
        }

        if (first) {
            return first;
        }

        var nameContainer = document.querySelector('.itemDetailPage:not(.hide) .nameContainer')
            || document.querySelector('#itemDetailsPage .nameContainer')
            || document.querySelector('.itemDetailPage .nameContainer')
            || document.querySelector('.nameContainer');
        if (nameContainer && nameContainer.parentNode) {
            return nameContainer.parentNode;
        }

        var page = document.querySelector('.itemDetailPage:not(.hide)')
            || document.getElementById('itemDetailsPage')
            || document.querySelector('.itemDetailPage');
        if (page) {
            return page.querySelector('.detailPageWrapperContainer') || page;
        }

        return null;
    }

    function isVisible(element) {
        try {
            return !!(element.offsetWidth || element.offsetHeight || element.getClientRects().length);
        } catch (e) {
            return true;
        }
    }

    function isDetailContentReady(primary) {
        var nameContainer = primary ? primary.querySelector('.nameContainer') : null;
        if (!nameContainer) {
            var scope = primary;
            while (scope && (!scope.classList || !scope.classList.contains('itemDetailPage'))) {
                scope = scope.parentNode;
            }

            nameContainer = scope ? scope.querySelector('.nameContainer') : null;
        }

        if (!nameContainer) {
            return false;
        }

        return !!(nameContainer.textContent && nameContainer.textContent.trim().length > 0);
    }

    function buildCard(itemId, status) {
        var copy = stringsForStatus(status);
        var card = document.createElement('section');
        card.id = CARD_ID;
        applyCardTheme(card);
        card.setAttribute('role', 'region');
        card.setAttribute('aria-label', copy.title);
        card.setAttribute('data-faststrm-item-id', itemId);

        var header = document.createElement('div');
        header.className = 'fsrm-series-probe-header';

        var dot = document.createElement('span');
        dot.className = 'fsrm-series-probe-dot';
        dot.setAttribute('aria-hidden', 'true');
        header.appendChild(dot);

        var title = document.createElement('span');
        title.className = 'fsrm-series-probe-title';
        title.textContent = copy.title;
        header.appendChild(title);

        var summary = document.createElement('span');
        summary.className = 'fsrm-series-probe-summary';
        header.appendChild(summary);

        card.appendChild(header);

        var actions = document.createElement('div');
        actions.className = 'fsrm-series-probe-actions';

        var button = document.createElement('button');
        button.type = 'button';
        button.className = 'fsrm-series-probe-button';
        button.textContent = copy.button;
        button.addEventListener('click', onProbeClick);
        actions.appendChild(button);

        var result = document.createElement('span');
        result.className = 'fsrm-series-probe-result';
        result.setAttribute('role', 'status');
        result.setAttribute('aria-live', 'polite');
        actions.appendChild(result);

        card.appendChild(actions);
        return card;
    }

    function placeCard(card, primary) {
        var buttons = primary.querySelector('.mainDetailButtons');
        if (buttons && buttons.parentNode) {
            buttons.parentNode.insertBefore(card, buttons.nextSibling);
            return true;
        }

        var anchor = primary.querySelector('.overview')
            || primary.querySelector('.itemTags')
            || primary.querySelector('.itemExternalLinks');
        if (anchor && anchor.parentNode) {
            anchor.parentNode.insertBefore(card, anchor);
            return true;
        }

        var name = primary.querySelector('.nameContainer');
        if (name && name.parentNode) {
            name.parentNode.insertBefore(card, name.nextSibling);
            return true;
        }

        primary.insertBefore(card, primary.firstChild);
        return true;
    }

    function setText(element, value) {
        if (element && element.textContent !== value) {
            element.textContent = value;
        }
    }

    function describeStatus(status) {
        var copy = stringsForStatus(status);
        var runState = String(pick(status, 'State') || 'Idle');
        var supplemented = toNumber(pick(status, 'Supplemented'));
        var failed = toNumber(pick(status, 'Failed'));
        var unprobed = toNumber(pick(status, 'Unprobed'));
        var messageCode = String(pick(status, 'MessageCode') || '');

        if (state.startPending) {
            return copy.probing;
        }

        if (state.localMessage) {
            return state.localMessage;
        }

        if (runState === 'Running') {
            return format(copy.running, [toNumber(pick(status, 'Processed')), toNumber(pick(status, 'RunTotal'))]);
        }

        if (runState === 'Completed') {
            if (messageCode === 'NoUnprobedItems') {
                return copy.nothing;
            }
            return failed > 0
                ? format(copy.completedPartial, [supplemented, failed])
                : format(copy.completed, [supplemented]);
        }

        if (runState === 'Failed') {
            if (messageCode === 'TargetNotFound') {
                return copy.targetNotFound;
            }
            return copy.failedLog;
        }

        if (runState === 'Cancelled') {
            return format(copy.cancelled, [supplemented]);
        }

        return unprobed > 0 ? copy.idle : copy.nothing;
    }

    function updateCard(card, status) {
        var copy = stringsForStatus(status);
        applyCardTheme(card);
        var total = toNumber(pick(status, 'Total'));
        var probed = toNumber(pick(status, 'Probed'));
        var unprobed = toNumber(pick(status, 'Unprobed'));
        var runState = String(pick(status, 'State') || 'Idle');

        setText(card.querySelector('.fsrm-series-probe-title'), copy.title);
        setText(card.querySelector('.fsrm-series-probe-summary'), format(copy.summary, [total, probed, unprobed]));
        setText(card.querySelector('.fsrm-series-probe-result'), describeStatus(status));

        var button = card.querySelector('.fsrm-series-probe-button');
        if (button) {
            var disabled = state.startPending || runState === 'Running' || unprobed <= 0;
            button.disabled = disabled;
            setText(button, state.startPending || runState === 'Running' ? copy.probing : copy.button);
        }

        card.setAttribute('data-faststrm-state', runState);
        card.setAttribute('data-faststrm-item-kind', String(pick(status, 'ItemKind') || 'Series'));
    }

    function ensureCard(itemId, status) {
        var primary = findPrimaryContent();
        if (!primary) {
            return false;
        }

        if (!isDetailContentReady(primary)) {
            return false;
        }

        var existing = primary.querySelector('#' + CARD_ID);
        if (existing && existing.getAttribute('data-faststrm-item-id') !== itemId) {
            removeCard();
            existing = null;
        }

        if (!existing) {
            removeCard();
            existing = buildCard(itemId, status);
            placeCard(existing, primary);
        }

        updateCard(existing, status);
        return true;
    }

    function injectStyle() {
        if (document.getElementById(STYLE_ID)) {
            return;
        }

        var style = document.createElement('style');
        style.id = STYLE_ID;
        style.textContent = [
            '#faststrm-series-probe-card {',
            '    display: block;',
            '    width: fit-content;',
            '    max-width: 100%;',
            '    box-sizing: border-box;',
            '    margin: 0.65em 0 0.9em;',
            '    padding: 0.7em 0.95em;',
            '    border: 1px solid rgba(128, 128, 128, 0.24);',
            '    border-left: 3px solid var(--accent, #00a4dc);',
            '    border-radius: 10px;',
            '    background: rgba(128, 128, 128, 0.09);',
            '    color: inherit;',
            '    font-size: 0.92em;',
            '    line-height: 1.4;',
            '}',
            '#faststrm-series-probe-card .fsrm-series-probe-header {',
            '    display: flex;',
            '    align-items: center;',
            '    flex-wrap: wrap;',
            '    gap: 0.45em;',
            '}',
            '#faststrm-series-probe-card .fsrm-series-probe-dot {',
            '    flex: 0 0 auto;',
            '    width: 8px;',
            '    height: 8px;',
            '    border-radius: 50%;',
            '    background: var(--accent, #00a4dc);',
            '}',
            '#faststrm-series-probe-card .fsrm-series-probe-title {',
            '    font-weight: 600;',
            '}',
            '#faststrm-series-probe-card .fsrm-series-probe-summary {',
            '    opacity: 0.8;',
            '}',
            '#faststrm-series-probe-card .fsrm-series-probe-actions {',
            '    display: flex;',
            '    align-items: center;',
            '    flex-wrap: wrap;',
            '    gap: 0.6em;',
            '    margin-top: 0.45em;',
            '}',
            '#faststrm-series-probe-card .fsrm-series-probe-button {',
            '    padding: 0.25em 0.9em;',
            '    border: 0;',
            '    border-radius: 6px;',
            '    background: var(--accent, #00a4dc);',
            '    color: #fff;',
            '    font: inherit;',
            '    cursor: pointer;',
            '}',
            '#faststrm-series-probe-card .fsrm-series-probe-button:disabled {',
            '    opacity: 0.5;',
            '    cursor: default;',
            '}',
            '#faststrm-series-probe-card .fsrm-series-probe-result {',
            '    opacity: 0.9;',
            '}',
            '#faststrm-series-probe-card.is-abyss {',
            '    border: 1px solid rgba(var(--abyss-accent, 245, 245, 247), 0.18);',
            '    border-radius: var(--abyss-radius, 12px);',
            '    background: rgba(var(--abyss-glass-tint, 42, 42, 42), 0.69);',
            '    color: rgb(var(--abyss-accent, 245, 245, 247));',
            '    box-shadow: 0 4px 30px rgba(0, 0, 0, 0.1);',
            '    -webkit-backdrop-filter: blur(var(--abyss-glass-blur, 15px));',
            '    backdrop-filter: blur(var(--abyss-glass-blur, 15px));',
            '    font-family: "Google Sans", sans-serif;',
            '    padding: 12px 16px;',
            '}',
            '#faststrm-series-probe-card.is-abyss .fsrm-series-probe-dot {',
            '    background: rgba(var(--abyss-accent, 245, 245, 247), 0.92);',
            '}',
            '#faststrm-series-probe-card.is-abyss .fsrm-series-probe-summary {',
            '    opacity: 0.58;',
            '}',
            '#faststrm-series-probe-card.is-abyss .fsrm-series-probe-result {',
            '    opacity: 0.94;',
            '}',
            '#faststrm-series-probe-card.is-abyss .fsrm-series-probe-button {',
            '    border: 1px solid rgba(var(--abyss-accent, 245, 245, 247), 0.4);',
            '    border-radius: var(--abyss-radius, 12px);',
            '    background: rgba(var(--abyss-accent, 245, 245, 247), 0.14);',
            '    color: rgb(var(--abyss-accent, 245, 245, 247));',
            '}',
            '#faststrm-series-probe-card.is-abyss .fsrm-series-probe-button:hover:not(:disabled) {',
            '    background: rgba(var(--abyss-accent, 245, 245, 247), 0.24);',
            '}',
            '#faststrm-series-probe-card.is-abyss .fsrm-series-probe-button:disabled {',
            '    opacity: 0.45;',
            '}'
        ].join('\n');

        (document.head || document.documentElement).appendChild(style);
    }

    function clearPollTimer() {
        if (state.pollTimer) {
            window.clearTimeout(state.pollTimer);
            state.pollTimer = null;
        }
    }

    function clearReadyRetry() {
        if (state.readyRetryTimer !== null) {
            window.clearTimeout(state.readyRetryTimer);
            state.readyRetryTimer = null;
        }
        state.readyRetryCount = 0;
    }

    function scheduleReadyRetry(itemId, serial) {
        if (state.readyRetryTimer !== null || state.readyRetryCount >= MAX_READY_RETRIES) {
            return;
        }

        state.readyRetryCount++;
        state.readyRetryTimer = window.setTimeout(function () {
            state.readyRetryTimer = null;
            if (state.requestSerial !== serial
                || state.itemId !== itemId
                || !state.isAdmin
                || !state.status) {
                return;
            }

            if (ensureCard(itemId, state.status)) {
                clearReadyRetry();
            } else {
                scheduleReadyRetry(itemId, serial);
            }
        }, READY_RETRY_MS);
    }

    function render() {
        if (!state.isAdmin || !state.status || state.itemId === null) {
            clearReadyRetry();
            removeCard();
            return;
        }

        if (ensureCard(state.itemId, state.status)) {
            clearReadyRetry();
        } else {
            scheduleReadyRetry(state.itemId, state.requestSerial);
        }
    }

    function schedulePoll(itemId, binding, serial) {
        clearPollTimer();
        state.pollTimer = window.setTimeout(function () {
            state.pollTimer = null;
            if (state.requestSerial !== serial || state.itemId !== itemId || !isStillCurrent(binding)) {
                return;
            }

            fetchStatus(itemId, binding).then(function (data) {
                if (state.requestSerial !== serial || state.itemId !== itemId || !isStillCurrent(binding)) {
                    return;
                }

                if (isStatusPayload(data)) {
                    state.status = data;
                    render();
                }

                var runState = isStatusPayload(data) ? String(pick(data, 'State') || 'Idle') : 'Idle';
                if (runState === 'Running') {
                    schedulePoll(itemId, binding, serial);
                }
            });
        }, 800);
    }

    function loadStatus(itemId, binding, serial) {
        return fetchStatus(itemId, binding).then(function (data) {
            if (state.requestSerial !== serial || state.itemId !== itemId || !isStillCurrent(binding)) {
                return;
            }

            if (!data) {
                state.status = null;
                removeCard();
                return;
            }

            if (!isStatusPayload(data)) {
                state.status = null;
                removeCard();
                return;
            }

            state.status = data;
            render();
            if (String(pick(data, 'State') || 'Idle') === 'Running') {
                schedulePoll(itemId, binding, serial);
            }
        });
    }

    function onProbeClick(event) {
        if (event && typeof event.preventDefault === 'function') {
            event.preventDefault();
        }

        if (state.startPending || !state.status || !state.isAdmin) {
            return;
        }

        if (String(pick(state.status, 'State') || 'Idle') === 'Running') {
            return;
        }

        if (toNumber(pick(state.status, 'Unprobed')) <= 0) {
            return;
        }

        var binding = currentApiBinding();
        if (!binding || binding.key !== state.identityKey || !isStillCurrent(binding)) {
            return;
        }

        var itemId = state.itemId;
        var serial = state.requestSerial;
        state.startPending = true;
        state.localMessage = '';
        render();

        startRequest(itemId, binding).then(function (data) {
            if (state.requestSerial !== serial || state.itemId !== itemId || !isStillCurrent(binding)) {
                return;
            }

            state.startPending = false;
            if (isStatusPayload(data)) {
                state.status = data;
            }
            render();
            schedulePoll(itemId, binding, serial);
        }, function () {
            if (state.requestSerial !== serial || state.itemId !== itemId) {
                return;
            }

            state.startPending = false;
            state.localMessage = stringsForStatus(state.status).busy;
            render();
        });
    }

    function resetForNewTarget(itemId, identityKey) {
        clearPollTimer();
        clearReadyRetry();
        state.requestSerial++;
        state.itemId = itemId;
        state.identityKey = identityKey;
        state.isAdmin = null;
        state.adminChecked = false;
        state.status = null;
        state.startPending = false;
        state.localMessage = '';
        removeCard();
    }

    function clearTarget() {
        clearPollTimer();
        clearReadyRetry();
        state.requestSerial++;
        state.itemId = null;
        state.identityKey = null;
        state.isAdmin = null;
        state.adminChecked = false;
        state.status = null;
        state.startPending = false;
        state.localMessage = '';
        removeCard();
    }

    function tick() {
        var itemId = getDetailsItemId();
        if (!itemId) {
            if (state.itemId !== null) {
                clearTarget();
            }

            return;
        }

        var binding = currentApiBinding();
        if (!binding) {
            if (state.itemId !== null) {
                clearTarget();
            }

            return;
        }

        if (itemId !== state.itemId || binding.key !== state.identityKey) {
            resetForNewTarget(itemId, binding.key);
            var serial = state.requestSerial;

            checkAdministrator(binding).then(function (isAdmin) {
                if (state.requestSerial !== serial || state.itemId !== itemId || !isStillCurrent(binding)) {
                    return;
                }

                state.adminChecked = true;
                state.isAdmin = isAdmin === true;
                if (!state.isAdmin) {
                    removeCard();
                    return;
                }

                loadStatus(itemId, binding, serial);
            });

            return;
        }

        if (state.adminChecked && state.isAdmin && state.status) {
            render();
        }
    }

    function schedule() {
        if (scheduled) {
            return;
        }

        scheduled = true;
        window.setTimeout(function () {
            scheduled = false;
            tick();
        }, 60);
    }

    function patchHistory(method) {
        try {
            var original = window.history && window.history[method];
            if (typeof original !== 'function' || original.__faststrmSeriesProbeWrapped) {
                return;
            }

            var wrapped = function () {
                var result = original.apply(this, arguments);
                schedule();
                return result;
            };

            wrapped.__faststrmSeriesProbeWrapped = true;
            window.history[method] = wrapped;
        } catch (e) {
        }
    }

    function isInsideOwnCard(node) {
        if (!node || node.nodeType !== 1) {
            return false;
        }

        if (node.id === CARD_ID || node.id === STYLE_ID) {
            return true;
        }

        return typeof node.closest === 'function' && !!node.closest('#' + CARD_ID);
    }

    function hasRelevantDetailMutation(mutations) {
        if (!mutations || !mutations.length) {
            return false;
        }

        if (!getDetailsItemId()) {
            return false;
        }

        for (var i = 0; i < mutations.length; i++) {
            var mutation = mutations[i];
            if (!mutation) {
                continue;
            }

            var target = mutation.target;
            if (mutation.type === 'characterData') {
                var parent = target && target.parentNode;
                if (parent
                    && parent.nodeType === 1
                    && !isInsideOwnCard(parent)
                    && typeof parent.closest === 'function'
                    && parent.closest('.nameContainer')) {
                    return true;
                }
                continue;
            }

            var added = mutation.addedNodes;
            if (!added || !added.length) {
                continue;
            }

            if (isInsideOwnCard(target)) {
                continue;
            }

            var targetInDetailSection = !!(target
                && target.nodeType === 1
                && typeof target.closest === 'function'
                && target.closest('.detailSection'));
            var targetInNameContainer = !!(target
                && target.nodeType === 1
                && typeof target.closest === 'function'
                && target.closest('.nameContainer'));

            for (var j = 0; j < added.length; j++) {
                var node = added[j];
                if (!node) {
                    continue;
                }

                if (node.nodeType === 3) {
                    if (targetInNameContainer) {
                        return true;
                    }
                    continue;
                }

                if (node.nodeType !== 1) {
                    continue;
                }

                if (isInsideOwnCard(node)) {
                    continue;
                }

                if (targetInDetailSection
                    || targetInNameContainer
                    || (node.classList && (node.classList.contains('detailSection') || node.classList.contains('nameContainer')))
                    || (typeof node.querySelector === 'function' && (node.querySelector('.detailSection') || node.querySelector('.nameContainer')))) {
                    return true;
                }
            }
        }

        return false;
    }

    function start() {
        injectStyle();

        window.addEventListener('hashchange', schedule, false);
        window.addEventListener('popstate', schedule, false);
        document.addEventListener('viewshow', schedule, true);
        patchHistory('pushState');
        patchHistory('replaceState');

        if (typeof MutationObserver === 'function') {
            new MutationObserver(function (mutations) {
                if (hasRelevantDetailMutation(mutations)) {
                    schedule();
                }
            }).observe(document.documentElement, {
                childList: true,
                characterData: true,
                subtree: true
            });
        }

        schedule();
    }

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', start, { once: true });
    } else {
        start();
    }
})();
