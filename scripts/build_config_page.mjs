import { readdirSync, readFileSync, writeFileSync } from 'node:fs';

const configDir = new URL('../Jellyfin.Plugin.FastSTRM/Configuration/', import.meta.url);
const fragmentDir = new URL('configPage/', configDir);
const target = new URL('configPage.js', configDir);

const fragments = readdirSync(fragmentDir)
    .filter((name) => name.endsWith('.js'))
    .sort();

if (fragments.length === 0) {
    console.error('No config page fragments found in Configuration/configPage/.');
    process.exit(1);
}

const body = fragments
    .map((name) => readFileSync(new URL(name, fragmentDir), 'utf8'))
    .join('');

const output = `export default function (view) {\n    'use strict';\n${body}}\n`;

if (process.argv.includes('--check')) {
    let current = '';
    try {
        current = readFileSync(target, 'utf8');
    } catch {
        current = '';
    }

    if (current !== output) {
        console.error('Configuration/configPage.js is out of sync with Configuration/configPage/*.js. Run: node scripts/build_config_page.mjs');
        process.exit(1);
    }

    console.log(`configPage.js matches ${fragments.length} fragment(s).`);
} else {
    writeFileSync(target, output, 'utf8');
    console.log(`Generated configPage.js from ${fragments.length} fragment(s).`);
}
