// Chrome and Edge call the extension API "chrome"; Firefox calls it "browser".
const api = globalThis.browser ?? globalThis.chrome;
const host = "com.swagrelated.scrap";
const names = {
    soundCloud: "SoundCloud",
    youTubeMusic: "YouTube Music",
    youTube: "YouTube",
    spotifyWeb: "Spotify",
    appleMusicWeb: "Apple Music",
    untitledWeb: "[untitled]"
};
const unreachable = "Couldn't reach scrap. Make sure scrap for Windows is installed and has been opened once.";
const toggle = document.getElementById("enabled");
const status = document.getElementById("status");
const list = document.getElementById("playing");

function render(state) {
    toggle.disabled = false;
    toggle.checked = state.enabled;
    list.replaceChildren(...(state.playbacks || []).map((playback) => {
        const item = document.createElement("li");
        for (const [className, value] of [
            ["service", `${names[playback.service] || playback.service} - ${playback.isMusic === false ? "Not music" : playback.isPlaying ? "Playing" : "Paused"}`],
            ["title", playback.title],
            ["artist", playback.album ? `${playback.artist} · ${playback.album}` : playback.artist]
        ]) {
            const line = document.createElement("div");
            line.className = className;
            line.textContent = value;
            item.append(line);
        }
        return item;
    }));
    if (!state.enabled) {
        status.textContent = "Scrobbling from your browser is off.";
    } else if (!state.playbacks?.length) {
        status.textContent = "Nothing playing on a supported site.";
    } else {
        status.textContent = "Scrobbling from your browser is on.";
    }
}

async function request(message) {
    try {
        render(await api.runtime.sendNativeMessage(host, message));
    } catch {
        toggle.disabled = true;
        status.textContent = unreachable;
    }
}

document.getElementById("settings").addEventListener("click", async () => {
    try {
        await api.runtime.sendNativeMessage(host, { type: "openSettings" });
        window.close();
    } catch {
        status.textContent = unreachable;
    }
});

toggle.addEventListener("change", () => request({ type: "setEnabled", enabled: toggle.checked }));
request({ type: "state" });
