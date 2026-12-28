const BRIDGE = "http://127.0.0.1:47892";
const detectedMedia = new Map();
const handledDownloadIds = new Set();
const recentSentUrls = new Map(); // url -> timestamp

let interceptionEnabled = true;

// Keep enabled state cached in memory so onCreated can act synchronously without await race
chrome.storage.local.get({ enabled: true }, (res) => {
  interceptionEnabled = res.enabled !== false;
});
chrome.storage.onChanged.addListener((changes, area) => {
  if (area === "local" && changes.enabled) {
    interceptionEnabled = changes.enabled.newValue !== false;
  }
});

function isDuplicateRecent(url) {
  const now = Date.now();
  const prev = recentSentUrls.get(url);
  if (prev && now - prev < 3500) return true;
  recentSentUrls.set(url, now);
  for (const [k, ts] of recentSentUrls) {
    if (now - ts > 10000) recentSentUrls.delete(k);
  }
  return false;
}

async function pingBDM() {
  const ctrl = new AbortController();
  const timer = setTimeout(() => ctrl.abort(), 900);
  try {
    const res = await fetch(`${BRIDGE}/api/ping`, { signal: ctrl.signal });
    return res.ok;
  } catch {
    return false;
  } finally {
    clearTimeout(timer);
  }
}

async function sendToBDM(payload) {
  if (!payload?.url || !/^https?:\/\//i.test(payload.url)) return false;
  if (isDuplicateRecent(payload.url)) return true;

  let cookieHeader = "";
  try {
    const cookies = await chrome.cookies.getAll({ url: payload.url });
    cookieHeader = cookies.map(c => `${c.name}=${c.value}`).join("; ");
  } catch {}

  const ctrl = new AbortController();
  const timer = setTimeout(() => ctrl.abort(), 2500);
  try {
    const res = await fetch(`${BRIDGE}/api/download`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      signal: ctrl.signal,
      body: JSON.stringify({
        url: payload.url,
        fileName: payload.fileName || "",
        referrer: payload.referrer || "",
        cookies: cookieHeader,
        userAgent: navigator.userAgent
      })
    });

    if (res.ok) {
      try {
        chrome.notifications.create({
          type: "basic",
          iconUrl: "icons/icon128.png",
          title: "BDM — Beg Download Manager",
          message: `Download captured: ${payload.fileName || payload.url.slice(0, 60)}`
        });
      } catch {}
    }
    return res.ok;
  } catch {
    return false;
  } finally {
    clearTimeout(timer);
  }
}

// ZERO-DOUBLE-DOWNLOAD INTERCEPTOR:
// Synchronously pause Chrome's download the instant it starts, hand off to BDM,
// then cancel+erase in Chrome (or cleanly resume in Chrome if BDM isn't running).
chrome.downloads.onCreated.addListener((item) => {
  if (!interceptionEnabled) return;
  if (!item || handledDownloadIds.has(item.id)) return;

  const targetUrl = item.finalUrl || item.url || "";
  // Never intercept blob:/data:/chrome: URLs (they exist only inside browser memory)
  if (!/^https?:\/\//i.test(targetUrl)) return;
  // Already finished instantaneously (e.g. cached tiny file)
  if (item.state === "complete" || item.state === "interrupted") return;

  handledDownloadIds.add(item.id);
  setTimeout(() => handledDownloadIds.delete(item.id), 15000);

  // 1. Freeze browser download IMMEDIATELY before any async call
  chrome.downloads.pause(item.id, async () => {
    const _ignoreErr = chrome.runtime.lastError;
    try {
      const { enabled = true } = await chrome.storage.local.get("enabled");
      interceptionEnabled = enabled !== false;
      if (!interceptionEnabled) {
        chrome.downloads.resume(item.id, () => { const _e = chrome.runtime.lastError; });
        return;
      }

      const alive = await pingBDM();
      if (!alive) {
        // BDM is closed -> seamlessly resume in browser so user never loses download
        chrome.downloads.resume(item.id, () => { const _e = chrome.runtime.lastError; });
        return;
      }

      const fileName = item.filename ? item.filename.split(/[\\/]/).pop() : "";
      const handedOff = await sendToBDM({
        url: targetUrl,
        fileName,
        referrer: item.referrer || ""
      });

      if (handedOff) {
        // Cancel and erase from browser history so it NEVER downloads in two places
        chrome.downloads.cancel(item.id, () => {
          const _e1 = chrome.runtime.lastError;
          chrome.downloads.erase({ id: item.id }, () => { const _e2 = chrome.runtime.lastError; });
        });
      } else {
        chrome.downloads.resume(item.id, () => { const _e = chrome.runtime.lastError; });
      }
    } catch {
      chrome.downloads.resume(item.id, () => { const _e = chrome.runtime.lastError; });
    }
  });
});

chrome.webRequest.onHeadersReceived.addListener(
  (details) => {
    if (details.tabId < 0) return;
    const url = details.url;
    const ct = (details.responseHeaders || []).find(h => h.name.toLowerCase() === "content-type")?.value || "";
    const isMediaUrl = /\.(mp4|webm|m3u8|mpd|mp3|m4a)(\?|$)/i.test(url) ||
                       /^(video|audio)\//i.test(ct) ||
                       ct.includes("mpegurl") || ct.includes("dash+xml");
    if (isMediaUrl) {
      const list = detectedMedia.get(details.tabId) || [];
      if (!list.includes(url)) {
        list.unshift(url);
        detectedMedia.set(details.tabId, list.slice(0, 15));
        chrome.action.setBadgeText({ tabId: details.tabId, text: String(list.length) });
        chrome.action.setBadgeBackgroundColor({ tabId: details.tabId, color: "#2563eb" });
        chrome.tabs.sendMessage(details.tabId, { type: "MEDIA_UPDATED", items: list }).catch(() => {});
      }
    }
  },
  { urls: ["<all_urls>"] },
  ["responseHeaders"]
);

chrome.tabs.onRemoved.addListener((tabId) => detectedMedia.delete(tabId));

chrome.runtime.onMessage.addListener((msg, sender, sendResponse) => {
  if (msg.type === "GET_MEDIA") {
    const tabId = msg.tabId ?? sender.tab?.id;
    sendResponse({ items: detectedMedia.get(tabId) || [] });
    return true;
  }
  if (msg.type === "SEND_DOWNLOAD") {
    sendToBDM(msg.payload)
      .then(ok => sendResponse({ ok }))
      .catch(() => sendResponse({ ok: false }));
    return true;
  }
});
