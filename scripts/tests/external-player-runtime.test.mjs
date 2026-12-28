import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import test from 'node:test';
import vm from 'node:vm';

const playerSource = readFileSync(
    new URL('../../Jellyfin.Plugin.FastSTRM/Web/embyLaunchPotplayer.js', import.meta.url),
    'utf8');

function loadPlayerExports() {
    const module = { exports: {} };
    const sandbox = {
        console: { log() {}, error() {}, warn() {} },
        navigator: { userAgent: 'Mozilla/5.0 (Windows NT 10.0; Win64; x64)', language: 'en' },
        localStorage: { getItem: () => null, setItem() {} },
        window: {
            __faststrmExternalPlayersLoaded: false,
            location: { hash: '#/details?id=item1' },
            getComputedStyle: () => ({ getPropertyValue: () => '' }),
            setTimeout: () => 1,
            clearTimeout() {},
            open() {}
        },
        document: {
            documentElement: {},
            body: {},
            addEventListener() {},
            getElementById: () => null,
            querySelector: () => null,
            createElement: () => ({ style: {}, textContent: '', id: '' })
        },
        MutationObserver: class {
            observe() {}
            disconnect() {}
        },
        module
    };

    vm.runInNewContext(playerSource, sandbox);
    return module.exports;
}

const api = loadPlayerExports();

function itemWith(overrides) {
    return {
        Id: 'item1',
        Name: 'Episode',
        MediaSources: [{
            Id: 'src1',
            Name: 'Episode',
            IsInfiniteStream: false,
            MediaStreams: [
                { Index: 0, Type: 'Video', IsExternal: false },
                { Index: 7, Type: 'Subtitle', Language: 'chi', IsExternal: true, Codec: 'ass', Path: 'C:\\subs\\movie.chi.ass' }
            ],
            ...overrides
        }]
    };
}

test('redacted STRM path still uses the standard stream route via Protocol', async () => {
    const info = await api.buildMediaInfo(
        itemWith({ Path: 'episode.mkv', Protocol: 'Http' }),
        'src1',
        'tok',
        { serverAddress: 'https://jf.example', deviceId: 'dev-1' },
        '12.0.0',
        '');

    assert.match(info.streamUrl, /^https:\/\/jf\.example\/Videos\/item1\/stream\?static=true&mediaSourceId=src1&DeviceId=dev-1&ApiKey=tok$/);
    assert.doesNotMatch(info.streamUrl, /episode\.mkv/);
    assert.match(info.subUrl, /\/src1\/Subtitles\/7\/Stream\.ass\?api_key=tok$/);
});

test('empty redacted path still uses the stream route via IsRemote and legacy api_key', async () => {
    const info = await api.buildMediaInfo(
        itemWith({ Path: '', IsRemote: true }),
        'src1',
        'tok',
        { serverAddress: 'https://jf.example', deviceId: 'dev-1' },
        '11.0.0',
        '');

    assert.match(info.streamUrl, /^https:\/\/jf\.example\/Videos\/item1\/stream\?static=true&mediaSourceId=src1&DeviceId=dev-1&api_key=tok$/);
    assert.doesNotMatch(info.streamUrl, /ApiKey=/);
});

test('missing Path does not throw and falls back to Download with the source name', async () => {
    const info = await api.buildMediaInfo(
        itemWith({ Path: undefined, Name: '100% Pure' }),
        'src1',
        'tok',
        { serverAddress: 'https://jf.example', deviceId: 'dev-1' },
        '12.0.0',
        '');

    assert.equal(
        info.streamUrl,
        'https://jf.example/Items/item1/Download?api_key=tok&Static=true&MediaSourceId=src1&DeviceId=dev-1');
    assert.equal(info.intent.title, '100% Pure');
});

test('external subtitle filenames expose only the file name and never a server directory', async () => {
    const info = await api.buildMediaInfo(
        itemWith({ Path: 'episode.mkv', Protocol: 'Http' }),
        'src1',
        'tok',
        { serverAddress: 'https://jf.example', deviceId: 'dev-1' },
        '12.0.0',
        '');

    assert.deepEqual(info.intent.subs_filename, ['movie.chi.ass']);
    assert.doesNotMatch(JSON.stringify(info.intent.subs_filename), /C:\\\\subs/i);
});

test('buildMediaInfo rejects an item without media sources', async () => {
    await assert.rejects(
        api.buildMediaInfo({ Id: 'item1', MediaSources: [] }, 'src1', 'tok', { serverAddress: 'https://jf.example' }, '12.0.0', ''),
        /No media sources available/);
});
