'use strict';
// TayroSmart TV companion Shard. TayroSmart is a native Tizen app installed on its own (a Shard bundle is text only and
// cannot carry it); this Shard is its place in Vetro: whether it is installed and which version, and a switch that makes it
// the launcher the Home key opens (Vetro's "custom launcher"). Plain ES5: the TV runs Node 4.4.
//
// It talks to Vetro the way TayroSmart does: plain HTTP to the dashboard on 127.0.0.1, which answers requests made on the
// TV itself. No `exec` permission is needed.

var http = require('http');
var fs = require('fs');

var APP_ID = 'TayroSmartTV.Native';
var MANIFEST = '/opt/usr/apps/TayroSmartTV/tizen-manifest.xml';
var VETRO_PORT = 8099;

module.exports = function (ctx) {
    var busy = false;

    // One request to Vetro's own API. Resolves with the parsed JSON (or {} for an empty answer); rejects on a network
    // error, a timeout or an HTTP error.
    function vetro(method, path, body, timeoutMs) {
        return new Promise(function (resolve, reject) {
            var data = body == null ? null : JSON.stringify(body);
            var headers = {};
            if (data != null) { headers['content-type'] = 'application/json'; headers['content-length'] = Buffer.byteLength(data); }
            var req = http.request({ host: '127.0.0.1', port: VETRO_PORT, method: method, path: path, headers: headers }, function (res) {
                var chunks = [];
                res.on('data', function (c) { chunks.push(c); });
                res.on('end', function () {
                    var text = Buffer.concat(chunks).toString('utf8');
                    var json = {};
                    try { json = text ? JSON.parse(text) : {}; } catch (e) { return reject(new Error(path + ': not JSON')); }
                    if (res.statusCode >= 400) return reject(new Error(json.error || path + ' answered ' + res.statusCode));
                    resolve(json);
                });
            });
            req.setTimeout(timeoutMs || 8000, function () { req.abort(); reject(new Error(path + ': no answer in time')); });
            req.on('error', reject);
            if (data != null) req.write(data);
            req.end();
        });
    }

    // The installed version, read from the app's own manifest; null when TayroSmart is not installed.
    function installedVersion() {
        try {
            var xml = fs.readFileSync(MANIFEST, 'utf8');
            var m = /<manifest\b[^>]*?\sversion="([0-9][0-9A-Za-z.\-]{0,23})"/.exec(xml);      // not "api-version"
            return m ? m[1] : '?';
        } catch (e) { return null; }
    }

    // Who answers the Home key: 'tayro', 'vetro' (Vetro's own launcher), 'other' (another custom launcher) or 'samsung'.
    function launcherOf(d) {
        if (d.mode === 'custom') return d.customApp === APP_ID ? 'tayro' : 'other';
        if (d.mode === 'vetro' || d.enabled === true) return 'vetro';
        return 'samsung';
    }

    function state() {
        var version = installedVersion();
        return vetro('GET', '/dock').then(function (d) {
            return { installed: version != null, version: version, launcher: launcherOf(d), other: d.mode === 'custom' ? d.customApp || null : null, busy: busy };
        }, function (e) {
            return { installed: version != null, version: version, launcher: null, error: e.message, busy: busy };
        });
    }

    // Makes TayroSmart the Home key's launcher. Vetro's own launcher and a custom one exclude each other, so Vetro's is
    // turned off first, as the dashboard does; another custom app is simply replaced.
    function use() {
        if (installedVersion() == null) return Promise.reject(new Error('TayroSmart TV is not installed on this TV'));
        return vetro('GET', '/dock').then(function (d) {
            var who = launcherOf(d);
            if (who === 'tayro') return null;
            var first = who === 'vetro' ? vetro('POST', '/dock', { action: 'disable' }, 60000) : Promise.resolve();
            return first.then(function () { return vetro('POST', '/dock', { action: 'enableCustom', appId: APP_ID }, 60000); });
        });
    }

    // Gives the Home key back to Samsung's Home. Only when TayroSmart is the one on.
    function release() {
        return vetro('GET', '/dock').then(function (d) {
            if (launcherOf(d) !== 'tayro') return null;
            return vetro('POST', '/dock', { action: 'disableCustom' }, 60000);
        });
    }

    function json(res, body, code) {
        res.writeHead(code || 200, { 'content-type': 'application/json', 'cache-control': 'no-store' });
        res.end(JSON.stringify(body));
    }

    function action(res, task, what) {
        if (busy) return json(res, { ok: false, error: 'busy' }, 409);
        busy = true;
        task().then(function () {
            busy = false;
            return state().then(function (s) { s.ok = true; json(res, s); });
        }, function (e) {
            busy = false;
            ctx.config.set({ lastError: what + ': ' + e.message, at: Date.now() });
            json(res, { ok: false, error: e.message }, 502);
        });
    }

    return {
        start: function () {},
        stop: function () {},
        status: function () { var v = installedVersion(); return { installed: v != null, version: v }; },
        route: function (req, res, sub) {
            if (sub === 'ui' && req.method === 'GET') {
                res.writeHead(200, { 'content-type': 'text/html; charset=utf-8', 'cache-control': 'no-store' });
                res.end(PAGE);
                return true;
            }
            if (sub === 'state' && req.method === 'GET') { state().then(function (s) { json(res, s); }); return true; }
            if (sub === 'use' && req.method === 'POST') { action(res, use, 'use'); return true; }
            if (sub === 'release' && req.method === 'POST') { action(res, release, 'release'); return true; }
            return false;
        }
    };
};

// The page shown in the Shard's tab. Spanish or English after the browser's language. A sandboxed frame: relative URLs
// only, no confirm() (it returns false there), so turning TayroSmart off asks with a second press.
var PAGE = '<!doctype html><meta charset="utf-8"><meta name="color-scheme" content="light dark">' +
    '<meta name="viewport" content="width=device-width,initial-scale=1">' +
    '<style>body{font:16px system-ui,sans-serif;margin:24px;max-width:640px}h2{margin:0 0 4px}' +
    '.muted{opacity:.7}.card{border:1px solid rgba(128,128,128,.35);border-radius:12px;padding:16px;margin:16px 0}' +
    '.row{display:flex;justify-content:space-between;gap:12px;margin:6px 0}' +
    'button{font:inherit;padding:10px 16px;border-radius:10px;border:0;background:#6d4aff;color:#fff;cursor:pointer}' +
    'button.quiet{background:transparent;color:inherit;border:1px solid rgba(128,128,128,.5)}button:disabled{opacity:.5}' +
    '#err{color:#d33}</style>' +
    '<body><h2>TayroSmart TV</h2><p class="muted" id="intro"></p>' +
    '<div class="card"><div class="row"><span id="lInst"></span><b id="inst">…</b></div>' +
    '<div class="row"><span id="lHome"></span><b id="home">…</b></div></div>' +
    '<p><button id="go"></button> <button id="off" class="quiet"></button></p><p id="err"></p><p class="muted" id="note"></p>' +
    '<script>' +
    'var es=/^es/i.test(navigator.language||"");' +
    'var T=es?{intro:"Inicio para televisores Samsung. Funciona como launcher de Vetro: la tecla Home lo abre.",lInst:"Instalado",lHome:"La tecla Home abre",' +
    'no:"No instalado",tayro:"TayroSmart TV",vetro:"El launcher de Vetro",other:"Otra app",samsung:"El inicio de Samsung",unknown:"Vetro no responde",' +
    'go:"Usar TayroSmart con la tecla Home",off:"Volver al inicio de Samsung",sure:"Pulsa otra vez para confirmar",wait:"Un momento…",' +
    'note:"Para cambiar cómo se ve TayroSmart, abre sus Ajustes en la TV.",missing:"Instala TayroSmart TV en la TV para poder usarlo."}' +
    ':{intro:"A home screen for Samsung TVs. It runs as Vetro\'s launcher: the Home key opens it.",lInst:"Installed",lHome:"The Home key opens",' +
    'no:"Not installed",tayro:"TayroSmart TV",vetro:"Vetro\'s launcher",other:"Another app",samsung:"Samsung\'s Home",unknown:"Vetro does not answer",' +
    'go:"Use TayroSmart on the Home key",off:"Back to Samsung\'s Home",sure:"Press again to confirm",wait:"One moment…",' +
    'note:"To change how TayroSmart looks, open its Settings on the TV.",missing:"Install TayroSmart TV on the TV to use it."};' +
    'function $(i){return document.getElementById(i)}' +
    '["intro","lInst","lHome","note"].forEach(function(k){$(k).textContent=T[k]});' +
    'var armed=false;' +
    'function show(s){$("inst").textContent=s.installed?(s.version||"?"):T.no;' +
    '$("home").textContent=s.launcher?T[s.launcher]+(s.launcher==="other"&&s.other?" ("+s.other+")":""):T.unknown;' +
    '$("go").textContent=T.go;$("off").textContent=armed?T.sure:T.off;' +
    '$("go").style.display=s.launcher==="tayro"?"none":"";$("off").style.display=s.launcher==="tayro"?"":"none";' +
    '$("go").disabled=!s.installed||s.busy;$("off").disabled=!!s.busy;' +
    '$("err").textContent=s.error||(!s.installed?T.missing:"")}' +
    // Vetro restarting or out of reach: say so instead of leaving the dots, and look again in a few seconds.
    'function down(){armed=false;$("inst").textContent="?";$("home").textContent=T.unknown;$("err").textContent="";' +
    '$("go").style.display=$("off").style.display="none";setTimeout(load,5000)}' +
    'function load(){fetch("state").then(function(r){return r.json()}).then(show,down)}' +
    'function post(p){$("go").disabled=$("off").disabled=true;$("err").textContent=T.wait;' +
    'fetch(p,{method:"POST",headers:{"Content-Type":"application/json"},body:"{}"}).then(function(r){return r.json()})' +
    '.then(function(s){armed=false;if(s.ok)show(s);else{$("err").textContent=s.error;load()}},down)}' +
    '$("go").onclick=function(){post("use")};' +
    '$("off").onclick=function(){if(!armed){armed=true;$("off").textContent=T.sure;setTimeout(function(){armed=false;$("off").textContent=T.off},4000);return}post("release")};' +
    'load();' +
    '</script></body>';
