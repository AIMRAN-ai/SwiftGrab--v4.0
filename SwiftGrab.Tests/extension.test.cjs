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

const PING = 'http://127.0.0.1:19615/api/ping';

/** Runs the service worker against a simulated browser and SwiftGrab. */
function load({ running = true, nativeHost = true, settings = {autoIntercept:true}, publicFile = true } = {}) {
    const callbacks = {}, log = [], sent = [];
    const state = { status: 'ok', running, publicFile };
    const event = name => ({ addListener: fn => callbacks[name] = fn });
    const noop = () => {};
    const record = name => async value => { log.push([name, value]); };
    const chrome = {
        storage: {sync:{get:async () => ({settings})}, local:{get:noop}, session:{get:async () => ({}), set:async () => {}}},
        downloads: {onCreated:event('download'), pause:record('pause'), resume:record('resume'),
            cancel:record('cancel'), erase:async () => {}},
        runtime: {onMessage:event('message'), onInstalled:event('installed'), sendNativeMessage: async (host, message) => {
            log.push(['launch', host + ':' + message.action]);
            if (!nativeHost) throw new Error('Specified native messaging host not found.');
            state.running = true;
            return {status:'ok'};
        }},
        tabs: {onRemoved:event('remove'), onUpdated:event('update'), update: async (id, {url}) => {
            log.push(['open', url]);
            state.running = true;
        }},
        action: {setBadgeText:noop, setBadgeBackgroundColor:noop},
        webRequest: {onBeforeRequest:event('request')},
        contextMenus: {onClicked:event('menu')}
    };
    async function fetch(url, options) {
        if (!url.startsWith('http://127.0.0.1:19615')) {
            assert.equal(options.credentials, 'omit');
            return {ok:state.publicFile, headers:{get:() => 'application/octet-stream'}};
        }
        assert.equal(options.method, 'POST');
        if (!state.running) throw new TypeError('Failed to fetch');
        if (url === PING) return {ok:true, json:async () => ({status:'ok'})};
        sent.push({url, body:JSON.parse(options.body)});
        return {ok:true, json:async () => ({status:state.status})};
    }
    vm.runInNewContext(read('BrowserExtension/background.js'), {
        chrome, fetch, AbortSignal, AbortController, URLSearchParams, clearTimeout,
        // The status poll and long waits must not keep the test alive.
        setTimeout: (fn, ms) => ms <= 500 ? setImmediate(fn) : 0, console:{log:noop,warn:noop,error:noop}
    });
    const send = (message, sender = {tab:{id:7}}) => new Promise(resolve => callbacks.message(message, sender, resolve));
    return { callbacks, log, sent, state, send, video: info => send({action:'downloadVideo', videoInfo:info}) };
}

test('service worker cancels only after acceptance and preserves video identity', async () => {
    const { callbacks, log, sent, state, video } = load();
    await callbacks.download({url:'https://example.org/login',mime:'text/html',id:1});
    assert.equal(sent.length, 0);
    state.status = 'busy';
    await callbacks.download({url:'https://example.org/a.zip',id:2});
    assert.deepEqual(log, [['pause', 2], ['resume', 2]]);
    state.status = 'ok';
    await callbacks.download({url:'https://example.org/item.torrent',id:3,totalBytes:200});
    assert.deepEqual(log.slice(2), [['pause', 3], ['cancel', 3]]);
    for (const id of ['first','second']) {
        const pageUrl = 'https://www.youtube.com/watch?v=' + id;
        const result = await video({pageUrl,src:'blob:abc',quality:'720p'});
        assert.equal(result.success, true);
        assert.ok(sent.at(-1).url.endsWith('/api/video'));
        assert.deepEqual(sent.at(-1).body, {url:pageUrl,quality:'720p'});
    }
});

test('files that need a login stay with the browser', async () => {
    const { callbacks, log, sent } = load({publicFile:false});
    await callbacks.download({url:'https://example.org/private.zip',id:4});
    assert.deepEqual(log, [['pause', 4], ['resume', 4]]);
    assert.equal(sent.length, 0);
});

test('a download starts SwiftGrab once and is sent once', async () => {
    const { callbacks, log, sent } = load({running:false});
    await Promise.all([5, 6].map(id => callbacks.download({url:`https://example.org/${id}.zip`,id,referrer:'https://example.org/'})));
    assert.deepEqual(log.filter(([name]) => name === 'launch'), [['launch', 'com.swiftgrab.downloader:launch']]);
    assert.deepEqual(sent.map(job => job.body.url).sort(), ['https://example.org/5.zip', 'https://example.org/6.zip']);
    assert.equal(sent[0].body.referrer, 'https://example.org/');
});

test('without the helper only a click opens the swiftgrab link, and it is not sent twice', async () => {
    const { callbacks, log, sent, state, video } = load({running:false, nativeHost:false});
    await callbacks.download({url:'https://example.org/a.zip',id:8});
    assert.deepEqual(log.map(([name]) => name), ['pause', 'launch', 'resume']);
    assert.equal(state.running, false);
    const result = await video({pageUrl:'https://youtu.be/abc?a=1&b=2',quality:'4K'});
    assert.equal(result.success, true);
    const link = new URL(log.at(-1)[1]);
    assert.equal(link.protocol + link.host, 'swiftgrab:download');
    assert.equal(link.searchParams.get('url'), 'https://youtu.be/abc?a=1&b=2');
    assert.equal(link.searchParams.get('kind'), 'video');
    assert.equal(sent.length, 0);
});

test('the best address is chosen for each kind of page', async () => {
    const { callbacks, sent, video } = load();
    const body = async info => { assert.equal((await video(info)).success, true); return sent.at(-1).body; };
    const page = 'https://news.example/story';
    callbacks.request({tabId:7, url:'https://cdn.example/site/manifest.json'});
    callbacks.request({tabId:7, url:'https://cdn.example/v/720.m3u8'});
    callbacks.request({tabId:7, url:'https://cdn.example/v/master.m3u8?t=1'});
    assert.deepEqual(await body({pageUrl:page, src:'blob:x', title:'T', quality:'best'}),
        {url:page, quality:'best', title:'T', mediaUrl:'https://cdn.example/v/master.m3u8?t=1'});
    assert.deepEqual(await body({pageUrl:page, iframeSrc:'https://www.youtube.com/embed/abc', title:'T', quality:'mp3'}),
        {url:'https://www.youtube.com/embed/abc', quality:'mp3', referrer:page, title:'T'});
    assert.equal((await body({pageUrl:page, src:'https://cdn.example/two.mp4', onlyVideo:false})).url, 'https://cdn.example/two.mp4');
    assert.equal((await body({pageUrl:page, src:'https://cdn.example/one.mp4', onlyVideo:true})).mediaUrl, 'https://cdn.example/one.mp4');
    callbacks.update(7, {url:'https://news.example/other'});
    assert.deepEqual(await body({pageUrl:page, src:'blob:x'}), {url:page});
});
