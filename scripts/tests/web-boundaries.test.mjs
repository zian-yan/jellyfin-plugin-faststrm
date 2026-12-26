import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import test from 'node:test';
import vm from 'node:vm';

const root = new URL('../../Jellyfin.Plugin.FastSTRM/Web/', import.meta.url);
const player = readFileSync(new URL('embyLaunchPotplayer.js', root), 'utf8');
const card = readFileSync(new URL('introOutroCard.js', root), 'utf8');
const seriesProbe = readFileSync(new URL('seriesProbeCard.js', root), 'utf8');

test('both embedded scripts are valid classic JavaScript', () => {
    assert.doesNotThrow(() => new vm.Script(player));
    assert.doesNotThrow(() => new vm.Script(card));
    assert.doesNotThrow(() => new vm.Script(seriesProbe));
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
    const block = player.slice(player.indexOf('async function getEmbyMediaInfo()'), player.indexOf('async function getIntent('));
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

test('series probe card also covers movie details with the same card', () => {
    assert.match(seriesProbe, /ItemKind/);
    assert.match(seriesProbe, /movieStrings/);
    assert.match(seriesProbe, /Movie probe/);
    assert.match(seriesProbe, /单片探测/);
});
