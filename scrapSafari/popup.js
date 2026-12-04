const names = {
    soundCloud: "SoundCloud",
    youTubeMusic: "YouTube Music",
    youTube: "YouTube",
    spotifyWeb: "Spotify",
    appleMusicWeb: "Apple Music",
    untitledWeb: "[untitled]"
};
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
        status.textContent = "Scrobbling from Safari is off.";
    } else if (!state.playbacks?.length) {
        status.textContent = "Nothing playing on a supported site.";
    } else {
        status.textContent = "Scrobbling from Safari is on.";
    }
}

async function request(message) {
    try {
        render(await browser.runtime.sendNativeMessage("com.swagrelated.scrap", message));
    } catch {
        toggle.disabled = true;
        status.textContent = "Couldn't reach scrap. Make sure it's installed and has been opened once.";
    }
}

document.getElementById("settings").addEventListener("click", async () => {
    try {
        await browser.runtime.sendNativeMessage("com.swagrelated.scrap", { type: "openSettings" });
        window.close();
    } catch {
        status.textContent = "Couldn't reach scrap. Make sure it's installed and has been opened once.";
    }
});

toggle.addEventListener("change", () => request({ type: "setEnabled", enabled: toggle.checked }));
request({ type: "state" });
