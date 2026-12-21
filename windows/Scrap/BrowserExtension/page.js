(() => {
    let last = "";
    let media = null;

    // Some players (like untitled.stream) play through an <audio> that never goes into the page, so remember
    // whichever one last started.
    const play = HTMLMediaElement.prototype.play;
    HTMLMediaElement.prototype.play = function (...args) {
        media = this;
        return play.apply(this, args);
    };
    document.addEventListener("play", (event) => { if (event.target instanceof HTMLMediaElement) media = event.target; }, true);

    function mediaDetails() {
        const element = media || document.querySelector("audio, video");
        if (!element) return null;
        return {
            duration: Number.isFinite(element.duration) ? element.duration : null,
            position: Number.isFinite(element.currentTime) ? element.currentTime : 0,
            playing: !element.paused && !element.ended,
            src: element.currentSrc || ""
        };
    }

    function sessionDetails() {
        const session = navigator.mediaSession;
        const metadata = session?.metadata;
        if (!metadata) return null;
        return {
            title: metadata.title || "",
            artist: metadata.artist || "",
            album: metadata.album || "",
            artwork: [...(metadata.artwork || [])].map((item) => ({ src: item.src, sizes: item.sizes || "" })),
            state: session.playbackState || "none"
        };
    }

    function youTubeDetails() {
        if (location.hostname !== "www.youtube.com") return null;
        try {
            const response = document.getElementById("movie_player")?.getPlayerResponse?.();
            const details = response?.videoDetails;
            if (!details?.videoId) return null;
            return {
                videoId: details.videoId,
                title: details.title || "",
                author: details.author || "",
                musicVideoType: details.musicVideoType || "",
                description: details.shortDescription || ""
            };
        } catch {
            return null;
        }
    }

    function publish() {
        const value = sessionDetails();
        const youtube = youTubeDetails();
        const element = mediaDetails();
        const key = JSON.stringify([value, youtube, element]);
        if (key === last) return;
        last = key;
        window.postMessage({ source: "scrap-media-session", value, youtube, media: element }, location.origin);
    }

    setInterval(() => { last = ""; publish(); }, 2000);
    setInterval(publish, 500);
    publish();
})();
