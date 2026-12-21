// Chrome and Edge call the extension API "chrome"; Firefox calls it "browser".
const api = globalThis.browser ?? globalThis.chrome;
const host = "com.swagrelated.scrap";
const players = new Map();
const lifetime = 10000;
let port = null;

function best(current, candidate) {
    if (!current) return candidate;
    if (candidate.isPlaying !== current.isPlaying) return candidate.isPlaying ? candidate : current;
    return candidate.receivedAt > current.receivedAt ? candidate : current;
}

// One connection to scrap (Scrap.exe, started by the browser) stays open while something is playing.
function connection() {
    if (port) return port;
    try {
        port = api.runtime.connectNative(host);
        port.onDisconnect.addListener(() => {
            void api.runtime.lastError;
            port = null;
        });
    } catch {
        port = null;
    }
    return port;
}

function forward() {
    const now = Date.now();
    const chosen = {};
    for (const [tabID, playback] of players) {
        if (now - playback.receivedAt > lifetime) {
            players.delete(tabID);
            continue;
        }
        chosen[playback.service] = best(chosen[playback.service], playback);
    }
    const playbacks = Object.values(chosen).map(({ receivedAt, ...playback }) => playback);
    const target = playbacks.length ? connection() : port;
    if (!target) return;
    try {
        target.postMessage({ type: "playback", playbacks });
        // Nothing left to report: let scrap's helper process exit.
        if (!playbacks.length) {
            target.disconnect();
            port = null;
        }
    } catch {
        port = null;
    }
}

api.runtime.onMessage.addListener((message, sender) => {
    if (message?.type !== "playback" || sender.tab?.id === undefined) return;
    if (message.playback) {
        players.set(sender.tab.id, { ...message.playback, receivedAt: Date.now() });
    } else if (!players.delete(sender.tab.id)) {
        return;
    }
    forward();
});

api.tabs.onRemoved.addListener((tabID) => {
    if (players.delete(tabID)) forward();
});

async function injectIntoOpenTabs() {
    const matches = api.runtime.getManifest().content_scripts.flatMap((script) => script.matches);
    const tabs = await api.tabs.query({ url: matches }).catch(() => []);
    for (const tab of tabs) {
        api.scripting.executeScript({ target: { tabId: tab.id }, files: ["content.js"] }).catch(() => {});
    }
}

api.runtime.onInstalled.addListener(injectIntoOpenTabs);
api.runtime.onStartup?.addListener(injectIntoOpenTabs);
