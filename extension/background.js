const BRIDGE = "http://127.0.0.1:47892";
const detectedMedia = new Map();
const handledDownloadIds = new Set();
const recentSentUrls = new Map(); // url -> timestamp

const DEFAULT_FILTER = {
  enabled: true,
  captureExtensions: "zip,rar,7z,tar,gz,exe,msi,iso,dmg,apk,mp4,mkv,avi,mov,webm,mp3,flac,wav,m4a,pdf,doc,docx,xls,xlsx,ppt,pptx,bin",
  minFileSizeKB: 0,
  excludedDomains: ""
};

let filterState = { ...DEFAULT_FILTER };

function loadFilterState() {
  chrome.storage.local.get(DEFAULT_FILTER, (res) => {
    filterState = {
      enabled: res.enabled !== false,
      captureExtensions: typeof res.captureExtensions === "string" ? res.captureExtensions : DEFAULT_FILTER.captureExtensions,
      minFileSizeKB: Number(res.minFileSizeKB) || 0,
      excludedDomains: typeof res.excludedDomains === "string" ? res.excludedDomains : ""
    };
  });
}

loadFilterState();
chrome.storage.onChanged.addListener((changes, area) => {
  if (area !== "local") return;
  if (changes.enabled) filterState.enabled = changes.enabled.newValue !== false;
  if (changes.captureExtensions) filterState.captureExtensions = String(changes.captureExtensions.newValue ?? "");
  if (changes.minFileSizeKB) filterState.minFileSizeKB = Number(changes.minFileSizeKB.newValue) || 0;
  if (changes.excludedDomains) filterState.excludedDomains = String(changes.excludedDomains.newValue ?? "");
});

// Register Browser Right-Click Context Menus
function registerContextMenus() {
  try {
    chrome.contextMenus.removeAll(() => {
      const _ignore = chrome.runtime.lastError;
      chrome.contextMenus.create({
        id: "bdm-download-link",
        title: "Download with BDM",
        contexts: ["link", "video", "audio", "image"]
      });
      chrome.contextMenus.create({
        id: "bdm-download-all",
        title: "Download all links with BDM",
        contexts: ["page"]
      });
    });
  } catch {}
}

chrome.runtime.onInstalled.addListener(() => {
  loadFilterState();
  registerContextMenus();
});
chrome.runtime.onStartup.addListener(() => {
  loadFilterState();
  registerContextMenus();
});

function parseDomainList(raw) {
  return String(raw || "")
    .split(/[\s,;]+/)
    .map(d => d.trim().toLowerCase().replace(/^https?:\/\//, "").replace(/\/.*$/, ""))
    .filter(Boolean);
}

function parseExtList(raw) {
  return String(raw || "")
    .split(/[\s,;]+/)
    .map(e => e.trim().toLowerCase().replace(/^\./, ""))
    .filter(Boolean);
}

function isDomainExcluded(url, excludedList) {
  if (!url || !excludedList.length) return false;
  try {
    const host = new URL(url).hostname.toLowerCase();
    return excludedList.some(dom => host === dom || host.endsWith("." + dom));
  } catch {
    return false;
  }
}

function extractExtension(item, targetUrl) {
  const candidates = [];
  if (item?.filename) candidates.push(item.filename);
  try {
    candidates.push(new URL(targetUrl).pathname);
  } catch {}
  for (const c of candidates) {
    const base = c.split(/[\\/]/).pop() || "";
    const idx = base.lastIndexOf(".");
    if (idx > 0 && idx < base.length - 1) {
      const ext = base.slice(idx + 1).toLowerCase().replace(/[^a-z0-9]/g, "");
      if (ext && ext.length <= 10) return ext;
    }
  }
  return "";
}

function matchesCaptureFilter(item, targetUrl) {
  const excluded = parseDomainList(filterState.excludedDomains);
  if (isDomainExcluded(targetUrl, excluded) || isDomainExcluded(item?.referrer, excluded)) {
    return false;
  }

  const minKB = Number(filterState.minFileSizeKB) || 0;
  if (minKB > 0 && typeof item?.fileSize === "number" && item.fileSize > 0) {
    if (item.fileSize < minKB * 1024) return false;
  }

  const allowedExts = parseExtList(filterState.captureExtensions);
  if (allowedExts.length > 0) {
    const ext = extractExtension(item, targetUrl);
    if (ext && !allowedExts.includes(ext)) return false;
  }

  return true;
}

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

async function sendBatchToBDM(urls, referrer) {
  const clean = (urls || []).filter(u => typeof u === "string" && /^https?:\/\//i.test(u));
  if (!clean.length) return false;

  let cookieHeader = "";
  try {
    if (referrer && /^https?:\/\//i.test(referrer)) {
      const cookies = await chrome.cookies.getAll({ url: referrer });
      cookieHeader = cookies.map(c => `${c.name}=${c.value}`).join("; ");
    }
  } catch {}

  const ctrl = new AbortController();
  const timer = setTimeout(() => ctrl.abort(), 3000);
  try {
    const res = await fetch(`${BRIDGE}/api/batch`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      signal: ctrl.signal,
      body: JSON.stringify({
        urls: clean,
        referrer: referrer || "",
        cookies: cookieHeader,
        userAgent: navigator.userAgent
      })
    });
    if (res.ok) {
      try {
        chrome.notifications.create({
          type: "basic",
          iconUrl: "icons/icon128.png",
          title: "BDM — Batch Links Sent",
          message: `Sent ${clean.length} link(s) to BDM Batch Download.`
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

chrome.contextMenus.onClicked.addListener(async (info, tab) => {
  if (info.menuItemId === "bdm-download-link") {
    const target = info.linkUrl || info.srcUrl || "";
    if (!/^https?:\/\//i.test(target)) return;
    const ok = await sendToBDM({ url: target, referrer: tab?.url || "" });
    if (!ok) {
      try {
        chrome.notifications.create({
          type: "basic",
          iconUrl: "icons/icon128.png",
          title: "BDM — App Not Running",
          message: "Start BDM (Beg Download Manager) to capture this link."
        });
      } catch {}
    }
  } else if (info.menuItemId === "bdm-download-all" && tab?.id != null) {
    try {
      const resp = await chrome.tabs.sendMessage(tab.id, { type: "COLLECT_PAGE_LINKS" });
      const urls = resp?.urls || [];
      if (!urls.length) {
        chrome.notifications.create({
          type: "basic",
          iconUrl: "icons/icon128.png",
          title: "BDM — No Links Found",
          message: "No downloadable HTTP/HTTPS links were found on this page."
        });
        return;
      }
      const ok = await sendBatchToBDM(urls, tab.url || "");
      if (!ok) {
        chrome.notifications.create({
          type: "basic",
          iconUrl: "icons/icon128.png",
          title: "BDM — App Not Running",
          message: "Start BDM (Beg Download Manager) to receive batch links."
        });
      }
    } catch {
      chrome.notifications.create({
        type: "basic",
        iconUrl: "icons/icon128.png",
        title: "BDM — Page Not Accessible",
        message: "Cannot read links on this page (try reloading the tab)."
      });
    }
  }
});

// ZERO-DOUBLE-DOWNLOAD INTERCEPTOR WITH CAPTURE FILTER:
chrome.downloads.onCreated.addListener((item) => {
  if (!filterState.enabled) return;
  if (!item || handledDownloadIds.has(item.id)) return;

  const targetUrl = item.finalUrl || item.url || "";
  if (!/^https?:\/\//i.test(targetUrl)) return;
  if (item.state === "complete" || item.state === "interrupted") return;

  // Apply Capture Filter synchronously before pausing browser download
  if (!matchesCaptureFilter(item, targetUrl)) return;

  handledDownloadIds.add(item.id);
  setTimeout(() => handledDownloadIds.delete(item.id), 15000);

  chrome.downloads.pause(item.id, async () => {
    const _ignoreErr = chrome.runtime.lastError;
    try {
      const stored = await chrome.storage.local.get(DEFAULT_FILTER);
      filterState = {
        enabled: stored.enabled !== false,
        captureExtensions: typeof stored.captureExtensions === "string" ? stored.captureExtensions : DEFAULT_FILTER.captureExtensions,
        minFileSizeKB: Number(stored.minFileSizeKB) || 0,
        excludedDomains: typeof stored.excludedDomains === "string" ? stored.excludedDomains : ""
      };

      if (!filterState.enabled || !matchesCaptureFilter(item, targetUrl)) {
        chrome.downloads.resume(item.id, () => { const _e = chrome.runtime.lastError; });
        return;
      }

      const alive = await pingBDM();
      if (!alive) {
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
