const players = new Map();
const lifetime = 10000;

function best(current, candidate) {
    if (!current) return candidate;
    if (candidate.isPlaying !== current.isPlaying) return candidate.isPlaying ? candidate : current;
    return candidate.receivedAt > current.receivedAt ? candidate : current;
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
    browser.runtime.sendNativeMessage("com.swagrelated.scrap", { type: "playback", playbacks }).catch(() => {});
}

browser.runtime.onMessage.addListener((message, sender) => {
    if (message?.type !== "playback" || sender.tab?.id === undefined) return;
    if (message.playback) {
        players.set(sender.tab.id, { ...message.playback, receivedAt: Date.now() });
    } else if (!players.delete(sender.tab.id)) {
        return;
    }
    forward();
});

browser.tabs.onRemoved.addListener((tabID) => {
    if (players.delete(tabID)) forward();
});

async function injectIntoOpenTabs() {
    const matches = browser.runtime.getManifest().content_scripts.flatMap((script) => script.matches);
    const tabs = await browser.tabs.query({ url: matches }).catch(() => []);
    for (const tab of tabs) {
        browser.scripting.executeScript({ target: { tabId: tab.id }, files: ["content.js"] }).catch(() => {});
    }
}

browser.runtime.onInstalled.addListener(injectIntoOpenTabs);
browser.runtime.onStartup?.addListener(injectIntoOpenTabs);
