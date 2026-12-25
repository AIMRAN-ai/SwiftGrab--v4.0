const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const crypto = require('node:crypto');
const root = path.resolve(__dirname, '..');
const read = file => fs.readFileSync(path.join(root, file), 'utf8');

test('the manifest public key matches the desktop origin', () => {
    const key = JSON.parse(read('BrowserExtension/manifest.json')).key;
    const id = crypto.createHash('sha256').update(Buffer.from(key, 'base64')).digest('hex')
        .slice(0, 32).replace(/./g, c => String.fromCharCode(97 + parseInt(c, 16)));
    assert.ok(read('Services/NativeHostBridgeService.cs').includes('chrome-extension://' + id));
});

test('service worker cancels only after acceptance and preserves video identity', async () => {
    const callbacks = {}, cancelled = [], sent = [];
    const event = name => ({ addListener: fn => callbacks[name] = fn });
    const noop = () => {};
    const chrome = {
        storage: {sync: {get: async () => ({settings:{autoIntercept:true}})}, local: {get:noop}},
        downloads: {onCreated: event('download'), cancel: async id => cancelled.push(id)},
        runtime: {onMessage:event('message'),onInstalled:event('installed')},
        tabs: {onRemoved:event('remove'),onUpdated:event('update')},
        action: {setBadgeText:noop,setBadgeBackgroundColor:noop},
        webRequest: {onBeforeRequest:event('request')},
        contextMenus: {onClicked:event('menu')}
    };
    let status = 'busy';
    async function fetch(url, options) {
        assert.equal(options.method, 'POST');
        if (url.endsWith('/ping')) return {ok:true,json:async()=>({status:'ok'})};
        sent.push({url, body:JSON.parse(options.body)});
        return {ok:true, json:async()=>({status})};
    }
    vm.runInNewContext(read('BrowserExtension/background.js'), {
        chrome, fetch, AbortSignal, setTimeout:noop, console:{log:noop,warn:noop,error:noop}
    });
    await callbacks.download({url:'https://example.org/login',mime:'text/html',id:1});
    assert.equal(sent.length, 0);
    await callbacks.download({url:'https://example.org/a.zip',id:2});
    assert.deepEqual(cancelled, []);
    status = 'ok';
    await callbacks.download({url:'https://example.org/item.torrent',id:3,totalBytes:200});
    assert.deepEqual(cancelled, [3]);
    for (const id of ['first','second']) {
        const pageUrl = 'https://www.youtube.com/watch?v=' + id;
        const result = await new Promise(resolve => callbacks.message({
            action:'downloadVideo', videoInfo:{pageUrl,src:'blob:abc',quality:'720p'}
        }, {}, resolve));
        assert.equal(result.success, true);
        assert.ok(sent.at(-1).url.endsWith('/api/video'));
        assert.deepEqual(sent.at(-1).body, {url:pageUrl,quality:'720p'});
    }
});
