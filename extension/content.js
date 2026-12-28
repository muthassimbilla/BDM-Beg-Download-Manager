(() => {
  if (window.__bdmInjected) return;
  window.__bdmInjected = true;

  let mediaStreams = [];
  let floatingBar = null;

  function isVideoPlatform() {
    return /youtube\.com\/watch|youtube\.com\/shorts|facebook\.com|tiktok\.com|vimeo\.com|instagram\.com/i.test(location.href);
  }

  function createFloatingButton() {
    if (floatingBar) return floatingBar;
    const wrap = document.createElement("div");
    wrap.id = "bdm-float-wrap";
    Object.assign(wrap.style, {
      position: "fixed",
      top: "74px",
      right: "18px",
      zIndex: "2147483647",
      fontFamily: "Segoe UI, system-ui, sans-serif",
      display: "none"
    });

    const btn = document.createElement("button");
    Object.assign(btn.style, {
      display: "inline-flex",
      alignItems: "center",
      gap: "8px",
      background: "linear-gradient(135deg, #0f172a, #1e293b)",
      color: "#f8fafc",
      border: "1px solid rgba(96, 165, 250, 0.55)",
      borderRadius: "999px",
      padding: "6px 14px 6px 8px",
      fontSize: "12.5px",
      fontWeight: "600",
      cursor: "pointer",
      boxShadow: "0 10px 26px rgba(15, 23, 42, 0.45)"
    });

    const logo = document.createElement("img");
    logo.src = chrome.runtime.getURL("icons/icon48.png");
    Object.assign(logo.style, { width: "20px", height: "20px", borderRadius: "5px", display: "block" });

    const label = document.createElement("span");
    label.textContent = "Download with BDM";

    btn.append(logo, label);

    btn.onclick = () => {
      const targetUrl = isVideoPlatform() ? location.href : (mediaStreams[0] || findDomVideoUrl() || location.href);
      label.textContent = "Sending...";
      chrome.runtime.sendMessage(
        { type: "SEND_DOWNLOAD", payload: { url: targetUrl, referrer: location.href } },
        (resp) => {
          label.textContent = resp?.ok ? "Sent to BDM!" : "Open BDM App";
          setTimeout(() => (label.textContent = "Download with BDM"), 2200);
        }
      );
    };

    wrap.appendChild(btn);
    document.documentElement.appendChild(wrap);
    floatingBar = wrap;
    return wrap;
  }

  function findDomVideoUrl() {
    const v = document.querySelector("video");
    if (!v) return null;
    if (v.currentSrc && v.currentSrc.startsWith("http")) return v.currentSrc;
    const src = v.querySelector("source");
    if (src?.src && src.src.startsWith("http")) return src.src;
    return null;
  }

  function refreshVisibility() {
    const hasVideo = document.querySelectorAll("video").length > 0 || mediaStreams.length > 0 || isVideoPlatform();
    const bar = createFloatingButton();
    bar.style.display = hasVideo ? "block" : "none";
  }

  chrome.runtime.onMessage.addListener((msg) => {
    if (msg.type === "MEDIA_UPDATED") {
      mediaStreams = msg.items || [];
      refreshVisibility();
    }
  });

  chrome.runtime.sendMessage({ type: "GET_MEDIA" }, (resp) => {
    mediaStreams = resp?.items || [];
    refreshVisibility();
  });

  const observer = new MutationObserver(() => refreshVisibility());
  observer.observe(document.documentElement, { childList: true, subtree: true });
})();
