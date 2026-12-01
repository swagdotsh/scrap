(() => {
    let last = "";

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
        const key = JSON.stringify([value, youtube]);
        if (key === last) return;
        last = key;
        window.postMessage({ source: "scrap-media-session", value, youtube }, location.origin);
    }

    setInterval(() => { last = ""; publish(); }, 2000);
    setInterval(publish, 500);
    publish();
})();
