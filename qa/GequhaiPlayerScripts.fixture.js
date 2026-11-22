// YRT-GPT. Offline coverage of the actual browser scripts without a website or media request.
'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const source = fs.readFileSync(path.join(__dirname, '../src/GequhaiPlayerScripts.cs'), 'utf8');
const control = '.aplayer .aplayer-pic';
const mediaUrl = 'https://media.example.com/song.mp3';

function scriptPart(name) {
    const match = source.match(new RegExp('const string ' + name + ' = (?:SelectedPage [+] )?@"([\\s\\S]*?)";'));
    assert.ok(match, 'Production browser script exists: ' + name);
    return match[1].replace(/""/g, '"');
}

const access = scriptPart('SelectedPage') + scriptPart('Access');
const scripts = {
    read: scriptPart('Read'),
    arm: scriptPart('Prepare'),
    stop: scriptPart('Finish')
};

class Audio extends EventTarget {
    constructor() {
        super();
        this.currentSrc = '';
        this.src = '';
        this.childSource = null;
        this.error = null;
        this.muted = false;
        this.paused = true;
    }

    getAttribute(name) { return name === 'src' && this.src ? this.src : null; }
    querySelector(name) { return name === 'source[src]' ? this.childSource : null; }
    pause() { this.paused = true; }
    play() {
        this.paused = false;
        this.dispatchEvent(new Event('play'));
    }
}

class APlayer {
    constructor(container, audio) {
        this.container = container;
        this.audio = audio;
    }

    pause() { this.audio.pause(); }
}

function fixture(url = 'https://www.gequhai.com/play/478') {
    const location = new URL(url);
    const audio = new Audio();
    const irrelevant = new Audio();
    irrelevant.currentSrc = 'https://ads.example.com/unrelated.mp3';
    const listeners = new Map();
    const container = { querySelectorAll: () => [] };
    const cover = {
        isConnected: true,
        closest: (query) => query === '.aplayer' ? container : null,
        getBoundingClientRect: () => ({ left: 80, top: 60, width: 40, height: 40 }),
        contains: (node) => node === cover
    };
    const player = new APlayer(container, audio);
    const document = {
        readyState: 'complete',
        querySelector: (query) => query === control ? cover : null,
        elementFromPoint: (x, y) => x === 100 && y === 80 ? cover : null,
        addEventListener(type, callback) {
            if (!listeners.has(type)) listeners.set(type, new Set());
            listeners.get(type).add(callback);
        },
        removeEventListener(type, callback) {
            const registered = listeners.get(type);
            if (registered) registered.delete(callback);
        }
    };
    const window = { other: new APlayer({}, irrelevant), samePlayer: player };
    const context = vm.createContext({ location, document, window, APlayer, HTMLAudioElement: Audio, ap: player });
    const run = (name, songId = '478', expectedPoint = null) => {
        const inputs = 'const songId=' + JSON.stringify(songId) +
            ',page={url:location.href},readLyrics=null,expectedPoint=' + JSON.stringify(expectedPoint) + ';';
        return vm.runInContext('(()=>{' + inputs + access + scripts[name] + '})()', context);
    };
    const dispatch = (type, { target = cover, trusted = true, button = 0, x = 100, y = 80 } = {}) => {
        const event = {
            type, target, isTrusted: trusted, button, clientX: x, clientY: y,
            composedPath: () => [target, document, window]
        };
        const registered = listeners.get(type);
        if (registered) for (const callback of [...registered]) callback(event);
    };
    return { audio, irrelevant, container, cover, document, window, context, player, run, dispatch, listeners };
}

const tests = [];
function check(name, test) {
    test();
    tests.push(name);
}

check('Detached player audio is selected without a download element', () => {
    const f = fixture();
    f.audio.currentSrc = mediaUrl;
    assert.equal(f.run('read').audio, mediaUrl);
    assert.equal(f.run('read').clickable, true);
    assert.equal(f.audio.muted, false);
});

check('Exact secure song page required for any player action', () => {
    for (const address of [
        'http://www.gequhai.com/play/478',
        'https://www.gequhai.com:444/play/478',
        'https://www.gequhai.com.fake.example/play/478',
        'https://www.gequhai.com/play/479',
        'https://www.gequhai.com/play/478/other'
    ]) {
        const f = fixture(address);
        f.audio.currentSrc = mediaUrl;
        assert.equal(f.run('read').audio, '');
        assert.equal(f.run('arm').clickable, false);
    }
});

check('Nonmatching and ambiguous players do not yield audio, and media errors remain visible', () => {
    const f = fixture();
    f.context.ap = f.window.other;
    delete f.window.samePlayer;
    assert.equal(f.run('read').audio, '');
    assert.equal(f.run('arm').clickable, false);
    f.context.ap = f.player;
    f.audio.currentSrc = mediaUrl;
    f.window.duplicate = new APlayer(f.container, f.irrelevant);
    assert.equal(f.run('read').audio, '');
    delete f.window.duplicate;
    f.audio.error = { code: 4 };
    assert.equal(f.run('read').audio, mediaUrl);
    assert.equal(f.run('read').audioError, true);
    f.audio.currentSrc = '';
    f.audio.childSource = { getAttribute: () => mediaUrl };
    assert.equal(f.run('read').unselectedSource, true);
});

check('Cover must be the current unobstructed hit target', () => {
    const f = fixture();
    const visible = f.run('read');
    assert.equal(visible.clickable, true);
    assert.equal(visible.x, 100);
    assert.equal(visible.y, 80);
    f.document.elementFromPoint = () => ({ overlay: true });
    assert.equal(f.run('read').clickable, false);
    assert.equal(f.run('arm').clickable, false);
    assert.equal(f.audio.muted, false);
});

check('The cover must remain at the coordinate selected for the next press', () => {
    const f = fixture();
    const visible = f.run('read');
    const expected = { x: visible.x, y: visible.y };
    f.cover.getBoundingClientRect = () => ({ left: 83, top: 60, width: 40, height: 40 });
    f.document.elementFromPoint = (x, y) => x === 103 && y === 80 ? f.cover : null;
    assert.equal(f.run('arm', '478', expected).clickable, false);
    assert.equal(f.audio.muted, false);
    assert.equal(f.run('arm', '478', { x: 103, y: 80 }).clickable, true);
    assert.equal(f.audio.muted, true);
});

check('On-demand player produces the URL and is paused after capture', () => {
    const f = fixture();
    assert.equal(f.run('read').audio, '');
    const point = f.run('arm');
    assert.equal(point.x, 100);
    assert.equal(point.y, 80);
    assert.equal(f.audio.muted, true);
    // The browser delivers a normal pointer gesture before the site supplies media.
    for (const event of ['pointerdown', 'mousedown', 'pointerup', 'mouseup', 'click']) f.dispatch(event);
    const gesture = f.run('read');
    assert.equal(gesture.pressed, true);
    assert.equal(gesture.released, true);
    assert.equal(gesture.delivered, true);
    assert.equal(gesture.gestureObserved, true);
    assert.equal(gesture.audio, '');
    f.audio.src = mediaUrl;
    f.audio.play();
    assert.equal(f.run('read').audio, mediaUrl);
    assert.equal(f.run('stop'), true);
    assert.equal(f.audio.paused, true);
    assert.equal(f.audio.muted, false);
    assert.equal(f.run('stop'), false);
});

check('A trusted gesture elsewhere is observed without counting as delivery to the cover', () => {
    const f = fixture();
    assert.equal(f.run('arm').clickable, true);
    for (const event of ['mousedown', 'mouseup', 'click']) {
        f.dispatch(event, { target: { overlay: true } });
    }
    const gesture = f.run('read');
    assert.equal(gesture.pressed, false);
    assert.equal(gesture.released, false);
    assert.equal(gesture.delivered, false);
    assert.equal(gesture.gestureObserved, true);
    assert.equal(f.run('stop'), true);
    assert.equal(f.audio.muted, false);
    assert.ok([...f.listeners.values()].every(group => group.size === 0));
});

check('Script-generated events do not prove browser input was delivered', () => {
    const f = fixture();
    assert.equal(f.run('arm').clickable, true);
    for (const event of ['pointerdown', 'mousedown', 'pointerup', 'mouseup', 'click']) f.dispatch(event, { trusted: false });
    const gesture = f.run('read');
    assert.equal(gesture.pressed, false);
    assert.equal(gesture.released, false);
    assert.equal(gesture.delivered, false);
    assert.equal(gesture.gestureObserved, false);
    assert.equal(f.run('stop'), true);
    assert.equal(f.audio.muted, false);
});

check('Native pointer events confirm their individual down and up steps', () => {
    const f = fixture();
    assert.equal(f.run('arm').clickable, true);
    f.dispatch('pointerdown');
    assert.equal(f.run('read').pressed, true);
    assert.equal(f.run('read').released, false);
    f.dispatch('pointerup');
    assert.equal(f.run('read').released, true);
    assert.equal(f.run('read').delivered, false);
});

check('A repeated arm preserves partial gesture evidence', () => {
    const f = fixture();
    assert.equal(f.run('arm').clickable, true);
    f.dispatch('mousedown');
    const first = f.run('read');
    assert.equal(first.pressed, true);
    assert.equal(first.released, false);
    assert.equal(first.delivered, false);
    assert.equal(f.run('arm').clickable, true);
    f.dispatch('mouseup', { target: { overlay: true } });
    const second = f.run('read');
    assert.equal(second.pressed, true);
    assert.equal(second.released, false);
    assert.equal(second.delivered, false);
    f.dispatch('mouseup');
    assert.equal(f.run('read').released, true);
    f.dispatch('click');
    assert.equal(f.run('read').delivered, true);
    assert.equal(f.run('arm').clickable, true);
    assert.equal(f.run('read').delivered, true);
});

check('A replacement element at the same point cannot replace the original armed cover', () => {
    const f = fixture();
    assert.equal(f.run('arm').clickable, true);
    const replacement = { ...f.cover };
    f.document.querySelector = () => replacement;
    f.document.elementFromPoint = () => replacement;
    assert.equal(f.run('arm', '478', { x: 100, y: 80 }).clickable, false);
    f.dispatch('click', { target: replacement });
    assert.equal(f.run('read').gestureObserved, true);
    assert.equal(f.run('read').delivered, false);
});

check('A click without other captured steps still counts as delivery', () => {
    const f = fixture();
    assert.equal(f.run('arm').clickable, true);
    f.dispatch('click');
    const gesture = f.run('read');
    assert.equal(gesture.pressed, false);
    assert.equal(gesture.released, false);
    assert.equal(gesture.delivered, true);
});

check('The play icon inside the original cover is a valid click target', () => {
    const f = fixture();
    const icon = {};
    f.cover.contains = node => node === f.cover || node === icon;
    f.document.elementFromPoint = () => icon;
    assert.equal(f.run('arm').clickable, true);
    f.dispatch('click', { target: icon });
    assert.equal(f.run('read').delivered, true);
});

check('Cancellation suppresses a late start if a press reached the cover', () => {
    const f = fixture();
    assert.equal(f.run('arm').clickable, true);
    f.dispatch('mousedown');
    assert.equal(f.run('stop'), true);
    assert.equal(f.audio.muted, true);
    assert.ok([...f.listeners.values()].every(group => group.size === 0));
    f.audio.src = mediaUrl;
    f.audio.play();
    assert.equal(f.audio.paused, true);
    assert.equal(f.audio.muted, false);
});

console.log(JSON.stringify({ passed: true, networkRequests: 0, tests }, null, 2));
