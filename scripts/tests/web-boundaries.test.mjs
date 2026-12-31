import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import test from 'node:test';
import vm from 'node:vm';

const root = new URL('../../Jellyfin.Plugin.FastSTRM/Web/', import.meta.url);
const player = readFileSync(new URL('embyLaunchPotplayer.js', root), 'utf8');
const card = readFileSync(new URL('introOutroCard.js', root), 'utf8');
const seriesProbe = readFileSync(new URL('seriesProbeCard.js', root), 'utf8');
const ratings = readFileSync(new URL('ratingsClient.js', root), 'utf8');

test('both embedded scripts are valid classic JavaScript', () => {
    assert.doesNotThrow(() => new vm.Script(player));
    assert.doesNotThrow(() => new vm.Script(card));
    assert.doesNotThrow(() => new vm.Script(seriesProbe));
    assert.doesNotThrow(() => new vm.Script(ratings));
});

test('ratings client script resolves subpath via data-faststrm-base when ApiClient is absent', () => {
    assert.match(ratings, /__jellyfinRatingsLoaded/);
    assert.match(ratings, /data-faststrm-base/);
    assert.match(ratings, /Ratings\/v1/);

    const fetchedUrls = [];
    const sandbox = {
        console: { log() {}, warn() {}, error() {}, debug() {} },
        fetch(url) {
            fetchedUrls.push(String(url));
            return Promise.resolve({ ok: true, status: 200, json: () => Promise.resolve({}) });
        },
        document: {
            readyState: 'complete',
            visibilityState: 'visible',
            head: { appendChild() {} },
            body: {},
            documentElement: {},
            currentScript: {
                getAttribute(name) {
                    return name === 'data-faststrm-base' ? '/jellyfin/' : null;
                }
            },
            addEventListener() {},
            getElementById() { return null; },
            createElement() { return { id: '', textContent: '', style: {}, setAttribute() {}, appendChild() {} }; },
            querySelector() { return null; },
            querySelectorAll() { return []; }
        },
        localStorage: {
            getItem() { return null; },
            setItem() {},
            removeItem() {}
        },
        history: { pushState() {}, replaceState() {} },
        location: { hash: '#/home', search: '', pathname: '/jellyfin/web/' },
        setTimeout: () => 1,
        clearTimeout() {},
        addEventListener() {}
    };
    sandbox.window = sandbox;

    vm.runInNewContext(ratings, sandbox);

    assert.equal(sandbox.__jellyfinRatingsLoaded, true);
    assert.equal(sandbox.jellyfinRatings.status().apiBase, '/jellyfin/Ratings/v1');
    assert.ok(fetchedUrls.includes('/jellyfin/Ratings/v1/config'));
});

test('player scripts do not log authenticated playback or deep links', () => {
    const forbidden = [
        /console\.(?:log|error)\([^\n]*(?:streamUrl|subUrl|potUrl|vlcUrl|MPVUrl|iinaUrl|infuseUrl|ddplayUrl|copyUrl)/i,
        /console\.(?:log|error)\([^\n]*剪切板/,
        /console\.(?:log|error)\([^\n]*[?&](?:api_key|Token)=/i
    ];
    for (const pattern of forbidden) {
        assert.doesNotMatch(player, pattern);
    }
});

test('PotPlayer launches directly without a clipboard action', () => {
    const normalStart = player.indexOf('async function embyPot()');
    const vlcStart = player.indexOf('async function embyVlc()');
    assert.ok(normalStart >= 0 && vlcStart > normalStart);
    const normal = player.slice(normalStart, vlcStart);
    assert.doesNotMatch(normal, /writeClipboard|navigator\.clipboard/);
    assert.match(normal, /window\.open\(potUrl/);
    assert.match(normal, /potplayer:\/\/\$\{encodeURI\(mediaInfo\.streamUrl\)\}/);
    assert.doesNotMatch(normal, /potplayer:\/\/\$\{encodeURIComponent/);
    assert.doesNotMatch(player, /embyPotClipboard|复制并打开 Potplayer/);
});

test('detail card never enumerates tokens or builds its own credential headers', () => {
    assert.doesNotMatch(card, /jellyfin_credentials|localStorage|sessionStorage/);
    assert.doesNotMatch(card, /\.accessToken\s*\(/);
    assert.doesNotMatch(card, /X-Emby-Token|MediaBrowser Token=/);
    assert.match(card, /api\.getJSON\(url\)/);
});

test('external players use the standard stream route with the selected media source', () => {
    assert.doesNotMatch(player, /\/smartstrm/);
    const block = player.slice(player.indexOf('async function buildMediaInfo('), player.indexOf('async function getIntent('));
    assert.match(block, /\/Videos\/\$\{encodeURIComponent\(itemInfo\.Id\)\}\/stream/);
    assert.match(block, /static=true&mediaSourceId=\$\{encodeURIComponent\(mediaSourceId\)\}/);
    assert.match(block, /&ApiKey=\$\{encodeURIComponent\(accessToken\)\}/);
});

test('detail page injections wait for the rendered detail content', () => {
    assert.match(player, /function showFlag\(page\)/);
    assert.match(player, /detailPage\.querySelector\("\.nameContainer"\)/);
    assert.match(card, /function isDetailContentReady\(primary\)/);
    assert.match(card, /if \(!isDetailContentReady\(primary\)\)/);
});

test('series probe card uses the ApiClient only and checks the administrator policy', () => {
    assert.match(seriesProbe, /getCurrentUser\(\)/);
    assert.match(seriesProbe, /IsAdministrator/);
    assert.match(seriesProbe, /FastStrm\/SeriesProbe\/Status/);
    assert.match(seriesProbe, /FastStrm\/SeriesProbe\/Start/);
    assert.doesNotMatch(seriesProbe, /jellyfin_credentials|localStorage|sessionStorage/);
    assert.doesNotMatch(seriesProbe, /X-Emby-Token|MediaBrowser Token=/);
});

test('series probe card uses the same Abyss theme hooks as the intro/outro card', () => {
    assert.match(seriesProbe, /function hasAbyssTheme\(\)/);
    assert.match(seriesProbe, /applyCardTheme\(card\)/);
    assert.match(seriesProbe, /is-abyss/);
    assert.match(seriesProbe, /--abyss-accent/);
    assert.match(seriesProbe, /--abyss-glass-tint/);
    assert.match(seriesProbe, /--abyss-glass-blur/);
});

test('series probe card renders localized status codes instead of backend messages', () => {
    assert.doesNotMatch(seriesProbe, /pick\(status,\s*'Message'\)/);
    assert.match(seriesProbe, /MessageCode/);
    assert.match(seriesProbe, /NoUnprobedItems/);
    assert.match(seriesProbe, /TargetNotFound/);
    assert.match(seriesProbe, /failedLog/);
    assert.match(seriesProbe, /targetNotFound/);
});

test('series probe card also covers movie details with the same card', () => {
    assert.match(seriesProbe, /ItemKind/);
    assert.match(seriesProbe, /movieStrings/);
    assert.match(seriesProbe, /Movie probe/);
    assert.match(seriesProbe, /单片探测/);
});

test('external player uses stream.Index, handles redacted STRM paths, and disconnects observers on navigation', async () => {
    const listeners = new Map();
    const openedUrls = [];
    const observers = [];
    const buttonsById = new Map();

    const detailPage = {
        classList: {
            contains: name => name === 'itemDetailPage'
        },
        querySelector: selector => selector === '.nameContainer' ? { textContent: 'Sample Movie' } : null
    };

    const wrapper = {
        style: {},
        classList: {
            classes: new Set(),
            add(name) { this.classes.add(name); },
            toggle(name, on) { if (on) this.classes.add(name); else this.classes.delete(name); },
            contains(name) { return this.classes.has(name); }
        },
        getElementsByTagName() { return []; },
        querySelectorAll() { return []; },
        querySelector() { return null; },
        remove() {}
    };

    const createBtn = id => {
        const btn = {
            id,
            style: {},
            classList: {
                classes: new Set(),
                add(name) { this.classes.add(name); },
                toggle(name, on) { if (on) this.classes.add(name); else this.classes.delete(name); }
            },
            onclick: null
        };
        buttonsById.set(id, btn);
        return btn;
    };

    const mainDetailButtons = {
        insertAdjacentHTML() {
            ['embyPot', 'embyVlc', 'embyIINA', 'embyNPlayer', 'embyMX', 'embyMXPro', 'embyInfuse', 'embyStellarPlayer',
                'embyMPV', 'embyDDPlay', 'embyFileball', 'embySenPlayer', 'embyOmniPlayer', 'embyFigPlayer',
                'embyCopyUrl', 'hideByOS', 'iconOnly', 'notCurrentPot', 'strmDirect']
                .forEach(createBtn);
        }
    };

    class FakeMutationObserver {
        constructor(cb) {
            this.cb = cb;
            this.disconnected = false;
            observers.push(this);
        }
        observe() {}
        disconnect() {
            this.disconnected = true;
        }
    }

    const sandbox = {
        console: { log() {}, error() {}, warn() {} },
        navigator: { userAgent: 'Mozilla/5.0 (Windows NT 10.0; Win64; x64)' },
        localStorage: {
            data: new Map(),
            getItem(k) { return this.data.has(k) ? this.data.get(k) : null; },
            setItem(k, v) { this.data.set(k, String(v)); }
        },
        document: {
            head: { appendChild() {} },
            body: {},
            documentElement: {},
            addEventListener(type, fn) {
                if (!listeners.has(type)) listeners.set(type, []);
                listeners.get(type).push(fn);
            },
            createElement() { return { style: {}, textContent: '', id: '' }; },
            getElementById(id) {
                if (id === 'ExternalPlayersBtns') return wrapper;
                return buttonsById.get(id) || null;
            },
            querySelector(selector) {
                if (selector.includes('div.detailSection')) return mainDetailButtons;
                if (selector.includes('select.select')) return null;
                if (selector.includes('itemDetailPage')) return detailPage;
                if (selector.startsWith('#')) return buttonsById.get(selector.slice(1)) || null;
                return null;
            }
        },
        MutationObserver: FakeMutationObserver,
        ApiClient: {
            _appVersion: '12.0.0',
            _serverAddress: 'https://jf.example',
            _deviceId: 'dev-1',
            _serverInfo: { UserId: 'u1' },
            accessToken: () => 'tok123',
            async getItem() {
                return {
                    Id: 'item1',
                    Name: '100% Pure',
                    MediaSources: [{
                        Id: 'src1',
                        Name: '100% Pure',
                        Path: '100% Pure.mkv',
                        Protocol: 'Http',
                        IsRemote: true,
                        IsInfiniteStream: false,
                        MediaStreams: [
                            { Index: 0, Type: 'Video', IsExternal: false },
                            { Index: 2, Type: 'Audio', IsExternal: true, Codec: 'mka' },
                            { Index: 7, Type: 'Subtitle', Language: 'chi', IsExternal: true, Codec: 'ass', DisplayTitle: 'Chinese', Path: 'C:\\subs\\movie.chi.ass' }
                        ]
                    }]
                };
            }
        }
    };
    sandbox.window = {
        location: { hash: '#/details?id=item1' },
        getComputedStyle: () => ({ getPropertyValue: () => '' }),
        setTimeout: () => 1,
        clearTimeout() {},
        open(url) { openedUrls.push(url); }
    };

    vm.runInNewContext(player, sandbox);

    // 1. Navigating to a not-yet-rendered detail page creates an observer, and navigating away disconnects it.
    const emptyPage = {
        classList: { contains: name => name === 'itemDetailPage' },
        querySelector: () => ({ textContent: '' })
    };
    for (const fn of listeners.get('viewbeforeshow') || []) {
        fn({ detail: { params: { id: 'item1' } }, target: emptyPage });
    }
    assert.equal(observers.length, 1);
    assert.equal(observers[0].disconnected, false);

    for (const fn of listeners.get('viewhide') || []) {
        fn({});
    }
    assert.equal(observers[0].disconnected, true);

    // 2. Rendered detail page attaches immediately and launches PotPlayer with stream route + stream.Index=7.
    for (const fn of listeners.get('viewbeforeshow') || []) {
        fn({ detail: { params: { id: 'item1' } }, target: detailPage });
    }
    const potBtn = buttonsById.get('embyPot');
    assert.ok(potBtn && typeof potBtn.onclick === 'function');
    await potBtn.onclick();

    assert.equal(openedUrls.length, 1);
    assert.match(openedUrls[0], /^potplayer:\/\/https:\/\/jf\.example\/Videos\/item1\/stream\?static=true&mediaSourceId=src1&DeviceId=dev-1&ApiKey=tok123/);
    assert.match(openedUrls[0], /\/Subtitles\/7\/Stream\.ass\?api_key=tok123/);
    assert.doesNotMatch(openedUrls[0], /\/Subtitles\/2\/Stream\./);
});

test('detail card MutationObservers do not short-circuit batches and detect reused .detailSection updates without self-looping', () => {
    const verifyObserver = (scriptText, cardId, styleId) => {
        const observers = [];
        let pendingTimer = null;
        let scheduleCount = 0;

        class FakeMutationObserver {
            constructor(cb) {
                this.cb = cb;
                observers.push(this);
            }
            observe() {}
            disconnect() {}
        }

        const sandbox = {
            console: { log() {}, error() {}, warn() {} },
            navigator: { language: 'en-US' },
            MutationObserver: FakeMutationObserver,
            document: {
                readyState: 'complete',
                head: { appendChild() {} },
                documentElement: {},
                addEventListener() {},
                getElementById() { return null; },
                createElement() { return { id: '', textContent: '' }; },
                querySelector() { return null; },
                querySelectorAll() { return []; }
            }
        };
        sandbox.window = {
            location: { hash: '#/details?id=item1', search: '', pathname: '' },
            history: { pushState() {}, replaceState() {} },
            addEventListener() {},
            setTimeout(fn) {
                scheduleCount++;
                pendingTimer = fn;
                return scheduleCount;
            },
            clearTimeout() {
                pendingTimer = null;
            },
            getComputedStyle: () => ({ getPropertyValue: () => '' })
        };

        vm.runInNewContext(scriptText, sandbox);
        assert.equal(observers.length, 1);

        // Flush initial start() schedule so subsequent observer triggers can schedule cleanly.
        if (pendingTimer) {
            const fn = pendingTimer;
            pendingTimer = null;
            fn();
        }
        scheduleCount = 0;

        const bodyTarget = { nodeType: 1, id: '', closest: () => null };

        // 1. Own card/style node earlier in the same mutation batch must not short-circuit later .detailSection nodes.
        observers[0].cb([
            { target: bodyTarget, addedNodes: [{ nodeType: 1, id: cardId, closest: () => null }] },
            { target: bodyTarget, addedNodes: [{ nodeType: 1, id: styleId, closest: () => null }] },
            {
                target: bodyTarget,
                addedNodes: [{
                    nodeType: 1,
                    id: '',
                    classList: { contains: name => name === 'detailSection' },
                    querySelector: () => null,
                    closest: () => null
                }]
            }
        ]);
        assert.equal(scheduleCount, 1);
        if (pendingTimer) {
            const fn = pendingTimer;
            pendingTimer = null;
            fn();
        }
        scheduleCount = 0;

        // 2. Adding an anchor child inside an existing reused .detailSection container triggers schedule().
        const detailSectionTarget = {
            nodeType: 1,
            id: '',
            closest: sel => sel === '.detailSection' ? detailSectionTarget : null
        };
        observers[0].cb([
            {
                target: detailSectionTarget,
                addedNodes: [{
                    nodeType: 1,
                    id: '',
                    classList: { contains: () => false },
                    querySelector: () => null,
                    closest: () => null
                }]
            }
        ]);
        assert.equal(scheduleCount, 1);
        if (pendingTimer) {
            const fn = pendingTimer;
            pendingTimer = null;
            fn();
        }
        scheduleCount = 0;

        // 3. Mutations inside the plugin's own card do not trigger a self-loop even when the card lives in .detailSection.
        const ownCardInnerTarget = {
            nodeType: 1,
            id: '',
            closest: sel => (sel === '#' + cardId || sel === '.detailSection') ? ownCardInnerTarget : null
        };
        observers[0].cb([
            {
                target: ownCardInnerTarget,
                addedNodes: [{
                    nodeType: 1,
                    id: '',
                    classList: { contains: () => false },
                    querySelector: () => null,
                    closest: sel => sel === '#' + cardId ? ownCardInnerTarget : null
                }]
            }
        ]);
        assert.equal(scheduleCount, 0);
    };

    verifyObserver(card, 'faststrm-web-detail-card', 'faststrm-web-detail-card-style');
    verifyObserver(seriesProbe, 'faststrm-series-probe-card', 'faststrm-series-probe-card-style');
});

test('detail card MutationObservers wake up on .nameContainer element and text mutations', () => {
    const verifyNameContainerWakeup = (scriptText, cardId) => {
        const observers = [];
        let pendingTimer = null;
        let scheduleCount = 0;

        class FakeMutationObserver {
            constructor(cb) {
                this.cb = cb;
                this.options = null;
                observers.push(this);
            }
            observe(_target, options) {
                this.options = options;
            }
            disconnect() {}
        }

        const sandbox = {
            console: { log() {}, error() {}, warn() {} },
            navigator: { language: 'en-US' },
            MutationObserver: FakeMutationObserver,
            document: {
                readyState: 'complete',
                head: { appendChild() {} },
                documentElement: {},
                addEventListener() {},
                getElementById() { return null; },
                createElement() { return { id: '', textContent: '' }; },
                querySelector() { return null; },
                querySelectorAll() { return []; }
            }
        };
        sandbox.window = {
            location: { hash: '#/details?id=ep1', search: '', pathname: '' },
            history: { pushState() {}, replaceState() {} },
            addEventListener() {},
            setTimeout(fn) {
                scheduleCount++;
                pendingTimer = fn;
                return scheduleCount;
            },
            clearTimeout() {
                pendingTimer = null;
            },
            getComputedStyle: () => ({ getPropertyValue: () => '' })
        };

        vm.runInNewContext(scriptText, sandbox);
        assert.equal(observers.length, 1);
        assert.equal(observers[0].options.characterData, true);

        const flush = () => {
            if (pendingTimer) {
                const fn = pendingTimer;
                pendingTimer = null;
                fn();
            }
            scheduleCount = 0;
        };
        flush();

        const nameContainer = {
            nodeType: 1,
            id: '',
            closest: sel => sel === '.nameContainer' ? nameContainer : null
        };

        // 1. Text node inserted into .nameContainer triggers schedule().
        observers[0].cb([
            { target: nameContainer, addedNodes: [{ nodeType: 3 }] }
        ]);
        assert.equal(scheduleCount, 1);
        flush();

        // 2. characterData update inside .nameContainer triggers schedule().
        observers[0].cb([
            { type: 'characterData', target: { nodeType: 3, parentNode: nameContainer } }
        ]);
        assert.equal(scheduleCount, 1);
        flush();

        // 3. characterData update inside own card does not trigger schedule().
        const ownCardTextParent = {
            nodeType: 1,
            id: '',
            closest: sel => (sel === '#' + cardId || sel === '.nameContainer') ? ownCardTextParent : null
        };
        observers[0].cb([
            { type: 'characterData', target: { nodeType: 3, parentNode: ownCardTextParent } }
        ]);
        assert.equal(scheduleCount, 0);
    };

    verifyNameContainerWakeup(card, 'faststrm-web-detail-card');
    verifyNameContainerWakeup(seriesProbe, 'faststrm-series-probe-card');
});

test('external player survives old-view viewhide during Series-to-Episode navigation and mounts via viewshow', () => {
    const listeners = new Map();
    const observers = [];
    const insertedInto = [];

    const createWrapper = () => ({
        style: {},
        classList: {
            classes: new Set(),
            add(name) { this.classes.add(name); },
            toggle(name, on) { if (on) this.classes.add(name); else this.classes.delete(name); },
            contains(name) { return this.classes.has(name); }
        },
        getElementsByTagName() { return []; },
        querySelectorAll() { return []; },
        querySelector() { return null; },
        remove() {}
    });

    const createDetailPage = (name, initialTitle) => {
        let title = initialTitle;
        let wrapper = null;
        const detailSection = {
            insertAdjacentHTML() {
                insertedInto.push(name);
                wrapper = createWrapper();
            }
        };
        return {
            setTitle(v) { title = v; },
            hasWrapper() { return !!wrapper; },
            classList: { contains: cls => cls === 'itemDetailPage' },
            querySelector(sel) {
                if (sel === '.nameContainer') return { textContent: title };
                if (sel === 'div.detailSection') return detailSection;
                if (sel === '#ExternalPlayersBtns') return wrapper;
                return null;
            }
        };
    };

    class FakeMutationObserver {
        constructor(cb) {
            this.cb = cb;
            this.disconnected = false;
            observers.push(this);
        }
        observe() {}
        disconnect() {
            this.disconnected = true;
        }
    }

    const oldSeriesPage = createDetailPage('series', 'My Series');
    const newEpisodePage = createDetailPage('episode', '');

    const sandbox = {
        console: { log() {}, error() {}, warn() {} },
        navigator: { userAgent: 'Mozilla/5.0 (Windows NT 10.0; Win64; x64)' },
        localStorage: {
            data: new Map(),
            getItem(k) { return this.data.has(k) ? this.data.get(k) : null; },
            setItem(k, v) { this.data.set(k, String(v)); }
        },
        document: {
            head: { appendChild() {} },
            body: {},
            documentElement: {},
            addEventListener(type, fn) {
                if (!listeners.has(type)) listeners.set(type, []);
                listeners.get(type).push(fn);
            },
            createElement() { return { style: {}, textContent: '', id: '' }; },
            getElementById() { return null; },
            querySelector() { return null; },
            querySelectorAll() { return []; }
        },
        MutationObserver: FakeMutationObserver,
        ApiClient: { _appVersion: '12.0.0' }
    };
    sandbox.window = {
        location: { hash: '#/details?id=ep1' },
        getComputedStyle: () => ({ getPropertyValue: () => '' }),
        setTimeout: () => 1,
        clearTimeout() {},
        open() {}
    };

    vm.runInNewContext(player, sandbox);

    // 1. Episode page fires viewbeforeshow while empty, then old Series page fires viewhide.
    for (const fn of listeners.get('viewbeforeshow') || []) {
        fn({ detail: { params: { id: 'ep1' } }, target: newEpisodePage });
    }
    assert.equal(observers.length, 1);
    assert.equal(observers[0].disconnected, false);

    for (const fn of listeners.get('viewhide') || []) {
        fn({ target: oldSeriesPage });
    }
    assert.equal(observers[0].disconnected, false);

    // 2. Episode title renders and triggers the surviving observer -> mounts into newEpisodePage.
    newEpisodePage.setTitle('S1:E1 Pilot');
    observers[0].cb([]);
    assert.deepEqual(insertedInto, ['episode']);
    assert.equal(newEpisodePage.hasWrapper(), true);

    // 3. viewshow mounts into a rendered detail page when viewbeforeshow was missed.
    const lateEpisodePage = createDetailPage('late-episode', 'S1:E2 Next');
    for (const fn of listeners.get('viewshow') || []) {
        fn({ detail: { params: { id: 'ep2' } }, target: lateEpisodePage });
    }
    assert.deepEqual(insertedInto, ['episode', 'late-episode']);
    assert.equal(lateEpisodePage.hasWrapper(), true);
});
