(function () {
    'use strict';

    if (window.__faststrmIntroOutroCardLoaded) {
        return;
    }

    window.__faststrmIntroOutroCardLoaded = true;

    var CARD_ID = 'faststrm-web-detail-card';
    var CARD_SECTION_CLASS = 'fsrm-has-detail-card';
    var STYLE_ID = 'faststrm-web-detail-card-style';
    var CREDENTIALS_KEY = 'jellyfin_credentials';
    var TICKS_PER_SECOND = 10000000;

    var scriptElement = document.currentScript;
    var basePath = normalizeBasePath(scriptElement && scriptElement.getAttribute('data-faststrm-base'));
    if (basePath === null) {
        basePath = deriveBasePath();
    }

    var strings = getStrings();
    var state = {
        itemId: null,
        segments: null
    };
    var scheduled = false;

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

    function getStrings() {
        var language = '';
        try {
            language = navigator.language || (document.documentElement && document.documentElement.lang) || '';
        } catch (e) {
            language = '';
        }

        var lower = String(language).toLowerCase();
        if (lower.indexOf('zh') === 0) {
            var traditional = lower.indexOf('zh-hant') === 0
                || lower.indexOf('zh-tw') === 0
                || lower.indexOf('zh-hk') === 0
                || lower.indexOf('zh-mo') === 0;

            return traditional
                ? {
                    title: '片頭片尾',
                    types: {
                        intro: '片頭',
                        recap: '回顧',
                        preview: '預告',
                        commercial: '廣告',
                        outro: '片尾'
                    }
                }
                : {
                    title: '片头片尾',
                    types: {
                        intro: '片头',
                        recap: '回顾',
                        preview: '预告',
                        commercial: '广告',
                        outro: '片尾'
                    }
                };
        }

        return {
            title: 'Intro & Outro',
            types: {
                intro: 'Intro',
                recap: 'Recap',
                preview: 'Preview',
                commercial: 'Commercial',
                outro: 'Outro'
            }
        };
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

        card.className = 'fsrm-detail-card' + (hasAbyssTheme() ? ' is-abyss' : '');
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

    function collectTokens() {
        var tokens = [];

        function add(value) {
            if (typeof value === 'string' && value.length > 0 && tokens.indexOf(value) < 0) {
                tokens.push(value);
            }
        }

        try {
            if (window.ApiClient && typeof window.ApiClient.accessToken === 'function') {
                add(window.ApiClient.accessToken());
            }
        } catch (e) {
        }

        collectTokensFromStorage('localStorage', add);
        collectTokensFromStorage('sessionStorage', add);
        return tokens;
    }

    function collectTokensFromStorage(storageName, add) {
        try {
            var storage = window[storageName];
            if (!storage) {
                return;
            }

            var raw = storage.getItem(CREDENTIALS_KEY);
            if (!raw) {
                return;
            }

            var credentials = JSON.parse(raw);
            if (!credentials) {
                return;
            }

            add(credentials.AccessToken);

            if (Array.isArray(credentials.Servers)) {
                credentials.Servers.forEach(function (server) {
                    if (server) {
                        add(server.AccessToken || server.accessToken);
                    }
                });
            }
        } catch (e) {
        }
    }

    function fetchSegments(itemId) {
        var tokens = collectTokens();
        if (!tokens.length) {
            return Promise.resolve([]);
        }

        var url = apiUrl('FastStrm/Web/segments/' + encodeURIComponent(itemId));

        return new Promise(function (resolve) {
            var index = 0;

            function tryNextToken() {
                if (index >= tokens.length) {
                    resolve([]);
                    return;
                }

                var token = tokens[index++];
                var headers = {
                    Accept: 'application/json',
                    'X-Emby-Token': token,
                    Authorization: 'MediaBrowser Token="' + token + '"'
                };

                Promise.resolve(window.fetch(url, {
                    method: 'GET',
                    headers: headers,
                    credentials: 'same-origin',
                    cache: 'no-store'
                })).then(function (response) {
                    if (!response || !response.ok) {
                        tryNextToken();
                        return;
                    }

                    response.json().then(function (data) {
                        resolve(normalizeSegments(data));
                    }, function () {
                        tryNextToken();
                    });
                }, function () {
                    tryNextToken();
                });
            }

            tryNextToken();
        });
    }

    function normalizeSegments(data) {
        var list = Array.isArray(data)
            ? data
            : (data && Array.isArray(data.Items) ? data.Items : (data && Array.isArray(data.items) ? data.items : []));
        var seen = {};
        var result = [];

        list.forEach(function (segment) {
            if (!segment) {
                return;
            }

            var rawType = segment.type !== undefined ? segment.type : segment.Type;
            var type = typeof rawType === 'string' ? rawType.toLowerCase() : '';
            if (type !== 'intro'
                && type !== 'recap'
                && type !== 'preview'
                && type !== 'commercial'
                && type !== 'outro') {
                return;
            }

            var start = toNumber(segment.startTicks !== undefined ? segment.startTicks : segment.StartTicks);
            var end = toNumber(segment.endTicks !== undefined ? segment.endTicks : segment.EndTicks);
            if (start === null || end === null || end <= start) {
                return;
            }

            var key = type + ':' + start + ':' + end;
            if (seen[key]) {
                return;
            }

            seen[key] = true;
            result.push({ type: type, start: start, end: end });
        });

        result.sort(function (left, right) {
            return left.start - right.start;
        });

        return result;
    }

    function toNumber(value) {
        if (value === null || value === undefined || value === '') {
            return null;
        }

        var number = Number(value);
        return isFinite(number) ? number : null;
    }

    function pad(value) {
        return value < 10 ? '0' + value : String(value);
    }

    function formatTicks(ticks) {
        var totalSeconds = Math.max(0, Math.floor(ticks / TICKS_PER_SECOND));
        var hours = Math.floor(totalSeconds / 3600);
        var minutes = Math.floor((totalSeconds % 3600) / 60);
        var seconds = totalSeconds % 60;

        return pad(hours) + ':' + pad(minutes) + ':' + pad(seconds);
    }

    function findDirectChild(parent, selector) {
        if (!parent) {
            return null;
        }

        for (var i = 0; i < parent.children.length; i++) {
            var child = parent.children[i];
            if (child.matches && child.matches(selector)) {
                return child;
            }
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

    function findPrimaryContent() {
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

        var nameContainer = document.querySelector('#itemDetailsPage .nameContainer')
            || document.querySelector('.itemDetailPage .nameContainer')
            || document.querySelector('.nameContainer');
        if (nameContainer && nameContainer.parentNode) {
            return nameContainer.parentNode;
        }

        var page = document.getElementById('itemDetailsPage') || document.querySelector('.itemDetailPage');
        if (page) {
            return page.querySelector('.detailPageWrapperContainer') || page;
        }

        return null;
    }

    function removeCard() {
        var cards = document.querySelectorAll('#' + CARD_ID);
        for (var i = 0; i < cards.length; i++) {
            if (cards[i].parentNode) {
                cards[i].parentNode.removeChild(cards[i]);
            }
        }

        var sections = document.querySelectorAll('.' + CARD_SECTION_CLASS);
        for (var j = 0; j < sections.length; j++) {
            if (sections[j].classList) {
                sections[j].classList.remove(CARD_SECTION_CLASS);
            }
        }
    }

    function findTrackSection(primary) {
        var trackSelections = primary.querySelector('.trackSelections');
        if (trackSelections && trackSelections.parentNode
            && trackSelections.parentNode.classList
            && trackSelections.parentNode.classList.contains('detailSection')) {
            return trackSelections.parentNode;
        }

        var content = primary.querySelector('.detailSectionContent');
        if (content && content.parentNode
            && content.parentNode.classList
            && content.parentNode.classList.contains('detailSection')) {
            return content.parentNode;
        }

        return null;
    }

    function placeCardInSection(card, section) {
        if (!section) {
            return false;
        }

        var content = findDirectChild(section, '.detailSectionContent');
        if (!content) {
            return false;
        }

        section.classList.add(CARD_SECTION_CLASS);
        if (card.parentNode !== section || card.nextElementSibling !== content) {
            section.insertBefore(card, content);
        }

        return true;
    }

    function buildCard(itemId, segments) {
        var card = document.createElement('section');
        card.id = CARD_ID;
        applyCardTheme(card);
        card.setAttribute('role', 'region');
        card.setAttribute('aria-label', strings.title);
        card.setAttribute('data-faststrm-item-id', itemId);

        var header = document.createElement('div');
        header.className = 'fsrm-detail-card-header';

        var dot = document.createElement('span');
        dot.className = 'fsrm-detail-card-dot';
        dot.setAttribute('aria-hidden', 'true');
        header.appendChild(dot);

        var title = document.createElement('span');
        title.className = 'fsrm-detail-card-title';
        title.textContent = strings.title;
        header.appendChild(title);
        card.appendChild(header);

        var rows = document.createElement('div');
        rows.className = 'fsrm-detail-card-rows';

        segments.forEach(function (segment) {
            var row = document.createElement('div');
            row.className = 'fsrm-detail-card-row';

            var label = document.createElement('span');
            label.className = 'fsrm-detail-card-type';
            label.textContent = strings.types[segment.type] || segment.type;
            row.appendChild(label);

            var time = document.createElement('span');
            time.className = 'fsrm-detail-card-time';
            time.textContent = formatTicks(segment.start) + ' – ' + formatTicks(segment.end);
            row.appendChild(time);

            rows.appendChild(row);
        });

        card.appendChild(rows);
        return card;
    }

    function ensureCard(itemId, segments) {
        var primary = findPrimaryContent();
        if (!primary) {
            return false;
        }

        var trackSection = findTrackSection(primary);
        var existing = primary.querySelector('#' + CARD_ID);
        if (existing) {
            if (existing.getAttribute('data-faststrm-item-id') === itemId) {
                applyCardTheme(existing);
                placeCardInSection(existing, trackSection);
                return true;
            }

            removeCard();
        }

        var card = buildCard(itemId, segments);
        if (placeCardInSection(card, trackSection)) {
            return true;
        }

        var anchor = primary.querySelector('.overview')
            || primary.querySelector('.itemTags')
            || primary.querySelector('.itemExternalLinks');

        if (anchor && anchor.parentNode) {
            anchor.parentNode.insertBefore(card, anchor);
            return true;
        }

        var buttons = findDirectChild(primary, '.mainDetailButtons') || primary.querySelector('.mainDetailButtons');
        if (buttons && buttons.parentNode) {
            buttons.parentNode.insertBefore(card, buttons.nextSibling);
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

    function injectStyle() {
        if (document.getElementById(STYLE_ID)) {
            return;
        }

        var style = document.createElement('style');
        style.id = STYLE_ID;
        style.textContent = [
            '#faststrm-web-detail-card {',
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
            '#faststrm-web-detail-card .fsrm-detail-card-header {',
            '    display: flex;',
            '    align-items: center;',
            '    gap: 0.45em;',
            '}',
            '#faststrm-web-detail-card .fsrm-detail-card-dot {',
            '    flex: 0 0 auto;',
            '    width: 8px;',
            '    height: 8px;',
            '    border-radius: 50%;',
            '    background: var(--accent, #00a4dc);',
            '}',
            '#faststrm-web-detail-card .fsrm-detail-card-title {',
            '    font-weight: 600;',
            '}',
            '#faststrm-web-detail-card .fsrm-detail-card-rows {',
            '    display: grid;',
            '    gap: 0.25em;',
            '    margin-top: 0.4em;',
            '}',
            '#faststrm-web-detail-card .fsrm-detail-card-row {',
            '    display: flex;',
            '    align-items: baseline;',
            '    flex-wrap: wrap;',
            '    gap: 0.35em 0.7em;',
            '}',
            '#faststrm-web-detail-card .fsrm-detail-card-type {',
            '    opacity: 0.78;',
            '}',
            '#faststrm-web-detail-card .fsrm-detail-card-time {',
            '    opacity: 0.9;',
            '    font-variant-numeric: tabular-nums;',
            '}',
            '#faststrm-web-detail-card.is-abyss {',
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
            '#faststrm-web-detail-card.is-abyss .fsrm-detail-card-dot {',
            '    background: rgba(var(--abyss-accent, 245, 245, 247), 0.92);',
            '}',
            '#faststrm-web-detail-card.is-abyss .fsrm-detail-card-type {',
            '    opacity: 0.58;',
            '}',
            '#faststrm-web-detail-card.is-abyss .fsrm-detail-card-time {',
            '    opacity: 0.94;',
            '}',
            '@media (min-width: 721px) {',
            '    #faststrm-web-detail-card {',
            '        margin-left: auto;',
            '        margin-right: 0;',
            '    }',
            '}',
            '@media (max-width: 720px) {',
            '    #faststrm-web-detail-card {',
            '        width: 100%;',
            '    }',
            '}',
            '.detailSection.fsrm-has-detail-card {',
            '    display: flex;',
            '    flex-wrap: wrap;',
            '    align-items: flex-start;',
            '    column-gap: 1.5em;',
            '    row-gap: 0.8em;',
            '}',
            '.detailSection.fsrm-has-detail-card > .trackSelections {',
            '    flex: 1 1 32em;',
            '    min-width: 0;',
            '}',
            '.detailSection.fsrm-has-detail-card > #faststrm-web-detail-card {',
            '    flex: 0 0 auto;',
            '    margin: 0 0 0 auto;',
            '}',
            '.detailSection.fsrm-has-detail-card > .detailSectionContent {',
            '    flex: 1 0 100%;',
            '    min-width: 0;',
            '}'
        ].join('\n');

        (document.head || document.documentElement).appendChild(style);
    }

    function tick() {
        var itemId = getDetailsItemId();

        if (!itemId) {
            if (state.itemId !== null || document.getElementById(CARD_ID)) {
                state.itemId = null;
                state.segments = null;
                removeCard();
            }

            return;
        }

        if (itemId !== state.itemId) {
            state.itemId = itemId;
            state.segments = null;
            removeCard();

            fetchSegments(itemId).then(function (segments) {
                if (state.itemId !== itemId) {
                    return;
                }

                state.segments = segments;
                if (segments.length > 0) {
                    ensureCard(itemId, segments);
                } else {
                    removeCard();
                }
            });

            return;
        }

        if (state.segments === null) {
            return;
        }

        if (state.segments.length > 0) {
            ensureCard(itemId, state.segments);
        } else {
            removeCard();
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
            if (typeof original !== 'function' || original.__faststrmWrapped) {
                return;
            }

            var wrapped = function () {
                var result = original.apply(this, arguments);
                schedule();
                return result;
            };

            wrapped.__faststrmWrapped = true;
            window.history[method] = wrapped;
        } catch (e) {
        }
    }

    function start() {
        injectStyle();

        window.addEventListener('hashchange', schedule, false);
        window.addEventListener('popstate', schedule, false);
        document.addEventListener('viewshow', schedule, true);
        patchHistory('pushState');
        patchHistory('replaceState');

        if (typeof MutationObserver === 'function') {
            new MutationObserver(schedule).observe(document.documentElement, {
                childList: true,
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
