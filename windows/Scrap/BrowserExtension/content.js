(() => {
    // Chrome and Edge call the extension API "chrome"; Firefox calls it "browser".
    const api = globalThis.browser ?? globalThis.chrome;
    if (Date.now() - (window.__scrapContentScriptTick || 0) < 3000) return;
    window.__scrapContentScriptTick = Date.now();
    const heartbeat = 2000;
    let lastSent = "";
    let lastSentAt = 0;
    let bridged = null;
    let bridgedYouTube = null;
    let bridgedMedia = null;
    let bridgedAt = 0;

    window.addEventListener("message", (event) => {
        if (event.source !== window || event.data?.source !== "scrap-media-session") return;
        bridged = event.data.value;
        bridgedYouTube = event.data.youtube || null;
        bridgedMedia = event.data.media || null;
        bridgedAt = Date.now();
    });

    const bridge = document.createElement("script");
    bridge.src = api.runtime.getURL("page.js");
    bridge.onload = () => bridge.remove();
    (document.head || document.documentElement).appendChild(bridge);

    function text(element) {
        return (element?.getAttribute("title") || element?.textContent || "").replace(/\s+/g, " ").trim();
    }

    function clock(value) {
        const parts = (value || "").trim().replace(/^-/, "").split(":").map(Number);
        if (parts.length < 2 || parts.length > 3 || parts.some((part) => !Number.isFinite(part))) return null;
        return parts.reduce((total, part) => total * 60 + part, 0);
    }

    function number(value) {
        const result = Number(value);
        return Number.isFinite(result) && result > 0 ? result : null;
    }

    function session() {
        if (bridged && Date.now() - bridgedAt < 5000) return bridged;
        try {
            const metadata = navigator.mediaSession?.metadata;
            if (!metadata) return null;
            return {
                title: metadata.title || "", artist: metadata.artist || "", album: metadata.album || "",
                artwork: [...(metadata.artwork || [])], state: navigator.mediaSession.playbackState || "none"
            };
        } catch {
            return null;
        }
    }

    function artworkURL(metadata) {
        const artwork = [...(metadata?.artwork || [])]
            .filter((item) => item?.src?.startsWith("https://"))
            .sort((a, b) => parseInt(b.sizes || "0", 10) - parseInt(a.sizes || "0", 10));
        return artwork[0]?.src || null;
    }

    function backgroundImage(element) {
        const match = (element && getComputedStyle(element).backgroundImage || "").match(/url\(["']?(https:\/\/[^"')]+)["']?\)/);
        return match ? match[1] : null;
    }

    function soundCloudArtwork(badge) {
        const url = backgroundImage(badge.querySelector(".playbackSoundBadge__avatar .image span, .playbackSoundBadge__avatar span[style*='background-image']"));
        return url ? url.replace(/-t\d+x\d+(\.\w+)$/, "-t500x500$1") : null;
    }

    function youTubeMusicArtwork(bar) {
        const src = bar.querySelector("img.image, .thumbnail-image-wrapper img")?.getAttribute("src") || "";
        if (!src.startsWith("https://")) return null;
        return src.replace(/=w\d+-h\d+[^/]*$/, "=w544-h544-l90-rj");
    }

    function youTubeArtwork(metadata, videoID) {
        const session = artworkURL(metadata);
        if (session && videoID && session.includes(videoID)) return session;
        return videoID ? `https://i.ytimg.com/vi/${videoID}/hqdefault.jpg` : session;
    }

    function splitArtist(title) {
        const match = title.match(/^(.+?)\s+[-–—]\s+(.+)$/);
        return match ? { artist: match[1].trim(), title: match[2].trim() } : null;
    }

    function cleanVideoTitle(title) {
        return title
            .replace(/\s*[\(\[][^\)\]]*\b(official|video|audio|lyrics?|visuali[sz]er|hd|4k|mv|m\/v|hq)\b[^\)\]]*[\)\]]/gi, "")
            .replace(/\s+\|\s+.*$/, "")
            .replace(/^["“](.+)["”]$/, "$1")
            .replace(/\s+/g, " ")
            .trim();
    }

    function mediaState(media, metadata) {
        if (metadata?.state === "playing") return true;
        if (metadata?.state === "paused") return false;
        return media ? !media.paused && !media.ended : false;
    }

    function soundCloud() {
        const badge = document.querySelector(".playbackSoundBadge");
        const titleLink = badge?.querySelector(".playbackSoundBadge__titleLink");
        if (!titleLink) return null;
        const metadata = session();
        const rawTitle = text(titleLink.querySelector("span[aria-hidden]")) || text(titleLink) || metadata?.title || "";
        const uploader = text(badge.querySelector(".playbackSoundBadge__lightLink")) || metadata?.artist || "";
        const { title, artist } = splitArtist(rawTitle) || { title: rawTitle, artist: uploader };
        const progress = document.querySelector(".playbackTimeline__progressWrapper");
        const href = titleLink.getAttribute("href");
        return {
            service: "soundCloud", title, artist, album: "",
            duration: number(progress?.getAttribute("aria-valuemax"))
                ?? clock(document.querySelector(".playbackTimeline__duration span[aria-hidden]")?.textContent),
            position: number(progress?.getAttribute("aria-valuenow"))
                ?? clock(document.querySelector(".playbackTimeline__timePassed span[aria-hidden]")?.textContent) ?? 0,
            isPlaying: document.querySelector(".playControls__play")?.classList.contains("playing") ?? false,
            id: href ? new URL(href, location.origin).pathname : null,
            artwork: soundCloudArtwork(badge) || artworkURL(metadata)
        };
    }

    function youTubeMusic() {
        const bar = document.querySelector("ytmusic-player-bar");
        const player = document.querySelector("#movie_player, .html5-video-player");
        const video = document.querySelector("video");
        if (!bar || !video || player?.classList.contains("ad-showing")) return null;
        const metadata = session();
        const bylineParts = text(bar.querySelector(".byline")).split(" • ").map((part) => part.trim()).filter(Boolean);
        const bylineAlbum = bylineParts.length >= 3 && !/\b(views|likes|plays)\b/i.test(bylineParts[1]) ? bylineParts[1] : "";
        return {
            service: "youTubeMusic",
            title: metadata?.title || text(bar.querySelector(".title")),
            artist: metadata?.artist || bylineParts[0] || "",
            album: metadata?.album || bylineAlbum,
            duration: number(video.duration),
            position: Number.isFinite(video.currentTime) ? video.currentTime : 0,
            isPlaying: !video.paused && !video.ended,
            id: new URLSearchParams(location.search).get("v"),
            artwork: artworkURL(metadata) || youTubeMusicArtwork(bar)
        };
    }

    function sameArtist(a, b) {
        const normalize = (value) => value.toLowerCase().normalize("NFKD").replace(/[^\p{L}\p{N}]/gu, "");
        const left = normalize(a);
        const right = normalize(b);
        return !!left && !!right && (left.includes(right) || right.includes(left));
    }

    function artTrack(description) {
        const blocks = (description || "").split(/\n\s*\n/).map((block) => block.trim()).filter(Boolean);
        if (!/^Provided to YouTube by/i.test(blocks[0] || "")) return null;
        const [title, ...artists] = (blocks[1] || "").split(" · ").map((part) => part.trim()).filter(Boolean);
        if (!title || !artists.length) return null;
        const album = blocks[2] && !/^(℗|©|Released on|Auto-generated)/i.test(blocks[2]) ? blocks[2] : "";
        return { title, artist: artists[0], album };
    }

    function youTube() {
        if (location.pathname !== "/watch") return null;
        const player = document.querySelector("#movie_player");
        const video = player?.querySelector("video");
        if (!video || player.classList.contains("ad-showing")) return null;
        const videoID = new URLSearchParams(location.search).get("v");
        const metadata = session();
        const info = bridgedYouTube?.videoId === videoID && Date.now() - bridgedAt < 5000 ? bridgedYouTube : null;
        const owner = document.querySelector("ytd-watch-metadata #owner, #owner");
        const channel = info?.author || text(owner?.querySelector("ytd-channel-name a")) || metadata?.artist || "";
        const artistName = channel.replace(/\s-\sTopic$/, "").replace(/\s*VEVO$/i, "").trim();
        const type = info?.musicVideoType || "";
        const verified = !!owner?.querySelector(
            '.badge-style-type-verified-artist, [aria-label="Official Artist Channel"], [aria-label*="Official Artist Channel"]'
        );
        const official = type === "MUSIC_VIDEO_TYPE_ATV" || type === "MUSIC_VIDEO_TYPE_OMV"
            || /\s-\sTopic$/.test(channel) || /VEVO$/i.test(channel) || verified;
        const timing = {
            duration: number(video.duration),
            position: Number.isFinite(video.currentTime) ? video.currentTime : 0,
            isPlaying: !video.paused && !video.ended,
            id: videoID,
            artwork: youTubeArtwork(metadata, videoID)
        };
        const track = type === "MUSIC_VIDEO_TYPE_ATV" || /\s-\sTopic$/.test(channel) ? artTrack(info?.description) : null;
        if (track) return { service: "youTube", ...track, ...timing };
        const rawTitle = info?.title || text(document.querySelector("ytd-watch-metadata h1 yt-formatted-string")) || metadata?.title
            || document.title.replace(/\s+-\s+YouTube$/, "");
        const title = cleanVideoTitle(rawTitle);
        const split = splitArtist(title);
        if (split && (!official || sameArtist(split.artist, artistName))) {
            return { service: "youTube", title: split.title, artist: split.artist, album: "", ...timing };
        }
        if (!artistName) return null;
        return { service: "youTube", title, artist: artistName, album: "", isMusic: official, ...timing };
    }

    function spotifyWeb() {
        const metadata = session();
        const widget = document.querySelector('[data-testid="now-playing-widget"]');
        const title = metadata?.title || text(document.querySelector('[data-testid="context-item-info-title"]'));
        const artist = metadata?.artist
            || [...document.querySelectorAll('[data-testid="context-item-info-artist"]')].map(text).filter(Boolean).join(", ");
        if (!title || !artist) return null;
        const button = document.querySelector('[data-testid="control-button-playpause"]');
        const fallbackPlaying = /pause/i.test(button?.getAttribute("aria-label") || "");
        const links = [...(widget?.querySelectorAll("a[href]") || [])].map((link) => link.getAttribute("href"));
        const trackID = links.map((href) => href.match(/(?:\/track\/|spotify:track:|%3Atrack%3A)([A-Za-z0-9]+)/)?.[1]).find(Boolean);
        return {
            service: "spotifyWeb", title, artist, album: metadata?.album || "",
            duration: clock(text(document.querySelector('[data-testid="playback-duration"]'))),
            position: clock(text(document.querySelector('[data-testid="playback-position"]'))) ?? 0,
            isPlaying: metadata?.state === "playing" ? true : metadata?.state === "paused" ? false : fallbackPlaying,
            id: trackID ? `spotify:track:${trackID}` : null,
            artwork: artworkURL(metadata)
        };
    }

    function appleMusicWeb() {
        const metadata = session();
        if (!metadata?.title || !metadata.artist) return null;
        const media = document.querySelector("audio#apple-music-player") || document.querySelector("audio, video");
        return {
            service: "appleMusicWeb", title: metadata.title, artist: metadata.artist, album: metadata.album || "",
            duration: number(media?.duration),
            position: Number.isFinite(media?.currentTime) ? media.currentTime : 0,
            isPlaying: mediaState(media, metadata),
            id: null,
            artwork: artworkURL(metadata)
        };
    }

    // untitled.stream: the song comes from the media session; the time comes from its audio element, which the page
    // script finds even when it isn't in the page.
    function untitledWeb() {
        const metadata = session();
        if (!metadata?.title || !metadata.artist) return null;
        const element = document.querySelector("audio, video");
        const media = bridgedMedia && Date.now() - bridgedAt < 5000 ? bridgedMedia : element && {
            duration: element.duration, position: element.currentTime, playing: !element.paused && !element.ended
        };
        const playing = metadata.state === "playing" ? true : metadata.state === "paused" ? false : !!media?.playing;
        return {
            service: "untitledWeb", title: metadata.title, artist: metadata.artist, album: metadata.album || "",
            duration: number(media?.duration),
            position: Number.isFinite(media?.position) ? media.position : 0,
            isPlaying: playing,
            id: null,
            artwork: artworkURL(metadata)
        };
    }

    const readers = {
        "soundcloud.com": soundCloud,
        "m.soundcloud.com": soundCloud,
        "music.youtube.com": youTubeMusic,
        "www.youtube.com": youTube,
        "open.spotify.com": spotifyWeb,
        "music.apple.com": appleMusicWeb,
        "beta.music.apple.com": appleMusicWeb,
        "untitled.stream": untitledWeb,
        "www.untitled.stream": untitledWeb
    };

    function read() {
        const playback = readers[location.hostname]?.();
        if (!playback?.title || !playback.artist) return null;
        playback.id = playback.id || `${playback.title}\u001f${playback.artist}\u001f${playback.album}`;
        return playback;
    }

    function send(force) {
        const playback = read();
        const key = JSON.stringify(playback && { ...playback, position: undefined });
        const now = Date.now();
        if (!force && key === lastSent && (!playback || now - lastSentAt < heartbeat)) return;
        lastSent = key;
        lastSentAt = now;
        api.runtime.sendMessage({ type: "playback", playback }).catch(() => {});
    }

    const timer = setInterval(() => {
        if (!api.runtime?.id) {
            clearInterval(timer);
            return;
        }
        window.__scrapContentScriptTick = Date.now();
        send(false);
    }, 1000);
    document.addEventListener("play", () => send(true), true);
    document.addEventListener("pause", () => send(true), true);
    window.addEventListener("pagehide", () => api.runtime.sendMessage({ type: "playback", playback: null }).catch(() => {}));
    send(true);
})();
