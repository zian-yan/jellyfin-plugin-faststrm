import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { readFileSync } from 'node:fs';
import test from 'node:test';
import { fileURLToPath } from 'node:url';

const root = new URL('../../', import.meta.url);
const configPage = new URL('Jellyfin.Plugin.FastSTRM/Configuration/configPage.js', root);

test('configPage.js stays in sync with its source fragments', () => {
    const result = spawnSync(
        process.execPath,
        [fileURLToPath(new URL('scripts/build_config_page.mjs', root)), '--check'],
        { encoding: 'utf8' });

    assert.equal(result.status, 0, result.stderr || result.stdout);
    assert.match(result.stdout, /configPage\.js matches \d+ fragment\(s\)/);
});

test('generated configPage.js is a valid ES module with a default export', async () => {
    const source = readFileSync(configPage, 'utf8');
    const url = 'data:text/javascript;base64,' + Buffer.from(source, 'utf8').toString('base64');
    const loaded = await import(url);

    assert.equal(typeof loaded.default, 'function');
});
