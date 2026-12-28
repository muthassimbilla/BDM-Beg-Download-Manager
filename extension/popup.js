const BRIDGE = "http://127.0.0.1:47892";
const statusEl = document.getElementById("status");
const toggleEl = document.getElementById("toggle");
const mediaListEl = document.getElementById("mediaList");
const btnPageVideo = document.getElementById("btnPageVideo");

async function init() {
  const { enabled = true } = await chrome.storage.local.get("enabled");
  toggleEl.checked = enabled;
  toggleEl.addEventListener("change", () => chrome.storage.local.set({ enabled: toggleEl.checked }));

  try {
    const res = await fetch(`${BRIDGE}/api/ping`);
    statusEl.textContent = res.ok ? "Connected" : "Offline";
    statusEl.className = res.ok ? "status ok" : "status off";
  } catch {
    statusEl.textContent = "App Not Running";
    statusEl.className = "status off";
  }

  const [tab] = await chrome.tabs.query({ active: true, currentWindow: true });
  if (!tab?.id) return;

  btnPageVideo.onclick = () => {
    btnPageVideo.textContent = "⏳ Sending...";
    chrome.runtime.sendMessage(
      { type: "SEND_DOWNLOAD", payload: { url: tab.url, referrer: tab.url } },
      (r) => (btnPageVideo.textContent = r?.ok ? "✅ Sent to BDM!" : "⚠ Start BDM First")
    );
  };

  chrome.runtime.sendMessage({ type: "GET_MEDIA", tabId: tab.id }, (resp) => {
    const items = resp?.items || [];
    if (!items.length) return;
    mediaListEl.innerHTML = "";
    items.forEach((url) => {
      const div = document.createElement("div");
      div.className = "media-item";
      const span = document.createElement("span");
      span.className = "url";
      span.textContent = url.split("/").pop()?.split("?")[0] || url;
      span.title = url;
      const btn = document.createElement("button");
      btn.className = "dl";
      btn.textContent = "Download";
      btn.onclick = () => {
        chrome.runtime.sendMessage({ type: "SEND_DOWNLOAD", payload: { url, referrer: tab.url || "" } }, () => {
          btn.textContent = "Sent!";
        });
      };
      div.append(span, btn);
      mediaListEl.append(div);
    });
  });
}
init();
