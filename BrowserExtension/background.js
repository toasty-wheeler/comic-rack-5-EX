// ComicRack Downloader: sends the comic on the current page to ComicRack Community Edition.
//
// The toolbar icon is ComicRack's, with a green dot when ComicRack has a site module for the page,
// gray otherwise, a green "✓" when the comic was downloaded before and a red "!" when ComicRack
// isn't running. Clicking it:
//   1. reads the page (HTML, metadata tags, the large images shown) in the tab
//   2. ComicRack's site module turns that into metadata and the list of page images (for
//      GetComics: the archives behind the post's download buttons)
//   3. adds it to the queue; the browser downloads the queue one comic at a time in the
//      background and passes the images (or archives) to ComicRack, which lists the job under
//      Downloads, packs the book in the chosen format with ComicInfo.xml and adds it to the library
// Clicking again on another page queues that one too; the tab can be left or closed meanwhile.

const API = "http://127.0.0.1:17385/api/";
const PARALLEL = 4;
const RETRIES = 3;
const REFERER_RULE_ID = 1;

const COLORS = {
  ready: "#2e9e4f",   // supported site
  idle: "#8a8f98",    // no site module (clicking still saves the page's images)
  busy: "#3478e5",    // downloading
  error: "#c94040"
};

const flashes = new Map();        // tabId -> time until which a message stays in its tooltip
const askedAgain = new Map();     // tab id -> { url, time }: a click within 15 s downloads a second copy
const AGAIN_MS = 15000;

// ---------------------------------------------------------------------------------------------
// Icon: ComicRack's own, gray when there is no site module, with a dot for the state

const baseImages = {};

async function loadBase(name, size) {
  const key = name + size;
  if (!baseImages[key]) {
    const blob = await (await fetch(chrome.runtime.getURL(`icons/${name}${size}.png`))).blob();
    baseImages[key] = await createImageBitmap(blob);
  }
  return baseImages[key];
}

async function drawIcon(size, state) {
  const canvas = new OffscreenCanvas(size, size);
  const g = canvas.getContext("2d");
  const gray = state === "idle" || state === "error";
  g.drawImage(await loadBase(gray ? "idle" : "app", size), 0, 0, size, size);
  if (state === "ready" || state === "busy") {
    const r = size * 0.2, x = size - r - 0.5, y = size - r - 0.5;
    g.beginPath();
    g.arc(x, y, r + Math.max(1, size / 16), 0, Math.PI * 2);
    g.fillStyle = "#ffffff";
    g.fill();
    g.beginPath();
    g.arc(x, y, r, 0, Math.PI * 2);
    g.fillStyle = COLORS[state];
    g.fill();
  }
  return g.getImageData(0, 0, size, size);
}

const iconCache = {};

async function iconFor(state) {
  if (!iconCache[state]) {
    iconCache[state] = { 16: await drawIcon(16, state), 32: await drawIcon(32, state) };
  }
  return iconCache[state];
}

// A tab's icon and tooltip; without a badge of its own the tab shows the queue's (global) badge
async function setState(tabId, state, title, badge = "", badgeColor = COLORS.busy) {
  try {
    const queued = queueText();
    await chrome.action.setIcon({ tabId, imageData: await iconFor(state) });
    await chrome.action.setTitle({ tabId, title: queued ? `${title}

${queued}` : title });
    await chrome.action.setBadgeText({ tabId, text: badge || null });
    if (badge) {
      await chrome.action.setBadgeBackgroundColor({ tabId, color: badgeColor });
    }
  } catch (e) {
    // Tab was closed
  }
}

// ---------------------------------------------------------------------------------------------
// ComicRack API

async function api(path, options = {}) {
  const response = await fetch(API + path, options);
  let body = {};
  try {
    body = await response.json();
  } catch (e) {
    // empty reply
  }
  if (!response.ok) {
    const error = new Error(body.error || `ComicRack answered ${response.status}`);
    error.status = response.status;
    throw error;
  }
  return body;
}

function postJson(path, data) {
  return api(path, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(data)
  });
}

// ---------------------------------------------------------------------------------------------
// Icon color for the current page

function isWebPage(url) {
  return /^https?:\/\//i.test(url || "");
}

async function updateTab(tabId, url) {
  if ((flashes.get(tabId) || 0) > Date.now()) {
    return;
  }
  if (!isWebPage(url)) {
    await setState(tabId, "idle", "ComicRack Downloader: not a web page");
    return;
  }
  // Asked for every page: whether this comic was downloaded before is per page, not per site
  let result;
  try {
    const check = await api("check?url=" + encodeURIComponent(url));
    result = { supported: !!check.supported, site: check.site, downloaded: check.downloaded || null };
  } catch (e) {
    await setState(tabId, "error", "ComicRack isn't running. Start ComicRack to download comics.", "!", COLORS.error);
    return;
  }
  if (result.downloaded) {
    await setState(tabId, "ready", result.downloaded + "\n\nClick to download it again.", "✓", COLORS.ready);
  } else if (result.supported) {
    await setState(tabId, "ready", `Download this comic with ComicRack (${result.site})` + (running ? ": click to add it to the queue" : ""));
  } else {
    await setState(tabId, "idle", "No ComicRack site module for this page. Click to save the images shown on it anyway.");
  }
}

chrome.tabs.onActivated.addListener(async ({ tabId }) => {
  try {
    const tab = await chrome.tabs.get(tabId);
    updateTab(tabId, tab.url);
  } catch (e) {
    // closed
  }
});

chrome.tabs.onUpdated.addListener((tabId, change, tab) => {
  if (change.url || change.status === "complete") {
    updateTab(tabId, tab.url);
  }
});

// ---------------------------------------------------------------------------------------------
// Reading the page (runs inside the tab)

async function collectPage() {
  const absolute = (u) => {
    try {
      return u ? new URL(u, location.href).href : null;
    } catch (e) {
      return null;
    }
  };
  const meta = (...names) => {
    for (const n of names) {
      const el = document.querySelector(`meta[property="${n}"], meta[name="${n}"], meta[itemprop="${n}"]`);
      const v = el && (el.content || "").trim();
      if (v) {
        return v;
      }
    }
    return "";
  };
  const isPlaceholder = (u) => !u || /^data:image\/(gif|svg)/i.test(u) || /(placeholder|loading|blank|spacer|lazy)\.(gif|png|svg|jpe?g|webp)/i.test(u);

  // Large images in document order; lazy-loaded ones by their real source
  const images = [];
  const seen = new Set();
  for (const img of document.querySelectorAll("img")) {
    const lazy = img.getAttribute("data-src") || img.getAttribute("data-original") || img.getAttribute("data-lazy-src") || img.getAttribute("data-url") || img.getAttribute("data-srcset")?.split(/\s+/)[0];
    let src = img.currentSrc || img.src;
    if (isPlaceholder(src) && lazy) {
      src = lazy;
    }
    src = absolute(src);
    if (!src || seen.has(src)) {
      continue;
    }
    const w = img.naturalWidth || 0, h = img.naturalHeight || 0;
    // Wide, short newspaper strips (900 x 280) count too
    const loadedAndLarge = w >= 300 && h >= 200 && w * h >= 150000;
    const notLoadedYet = w === 0 && !!lazy;
    if (!loadedAndLarge && !notLoadedYet) {
      continue;
    }
    seen.add(src);
    images.push(src);
  }
  // Images some readers only keep as blob: URLs can't be fetched outside the page
  for (let i = 0; i < images.length; i++) {
    if (images[i].startsWith("blob:")) {
      try {
        const blob = await (await fetch(images[i])).blob();
        images[i] = await new Promise((resolve) => {
          const reader = new FileReader();
          reader.onload = () => resolve(reader.result);
          reader.readAsDataURL(blob);
        });
      } catch (e) {
        images[i] = null;
      }
    }
  }

  // Structured data (schema.org ComicIssue / Book / ...) when the site provides it
  let ld = {};
  for (const script of document.querySelectorAll('script[type="application/ld+json"]')) {
    try {
      const data = JSON.parse(script.textContent);
      const items = Array.isArray(data) ? data : data["@graph"] || [data];
      const found = items.find((x) => /Comic|Book|Manga|CreativeWork/i.test([].concat(x["@type"] || []).join(" ")));
      if (found) {
        ld = found;
        break;
      }
    } catch (e) {
      // invalid JSON-LD
    }
  }
  const name = (v) => [].concat(v || []).map((x) => (typeof x === "string" ? x : x && x.name)).filter(Boolean).join(", ");

  return {
    url: location.href,
    title: document.title,
    html: document.documentElement.outerHTML,
    meta: {
      title: name(ld.name) || meta("og:title", "twitter:title"),
      description: (typeof ld.description === "string" ? ld.description : "") || meta("og:description", "description", "twitter:description"),
      author: name(ld.author) || meta("author", "article:author", "book:author"),
      keywords: name(ld.genre) || name(ld.keywords) || meta("keywords"),
      siteName: meta("og:site_name", "application-name"),
      series: name(ld.isPartOf),
      language: ld.inLanguage || document.documentElement.lang || ""
    },
    images: images.filter(Boolean)
  };
}

// ---------------------------------------------------------------------------------------------
// Referer

// Image hosts often check the Referer; requests from this extension get the page's
async function setReferer(referer) {
  await chrome.declarativeNetRequest.updateSessionRules({
    removeRuleIds: [REFERER_RULE_ID],
    addRules: [{
      id: REFERER_RULE_ID,
      priority: 1,
      action: {
        type: "modifyHeaders",
        requestHeaders: [{ header: "Referer", operation: "set", value: referer }]
      },
      condition: {
        tabIds: [chrome.tabs.TAB_ID_NONE],
        initiatorDomains: [chrome.runtime.id],
        resourceTypes: ["xmlhttprequest", "other"]
      }
    }]
  });
}

async function clearReferer() {
  await chrome.declarativeNetRequest.updateSessionRules({ removeRuleIds: [REFERER_RULE_ID] });
}

// ---------------------------------------------------------------------------------------------
// Queue
//
// Every click reads the page right away and adds it to the queue, so you can go on to the next
// chapter (or close the tab) and click again. The queue is downloaded one comic at a time in the
// background, and kept in session storage so it survives the browser suspending this worker.

const queue = [];          // { id, url, title, prepared, tabId }
let running = false;
let current = null;        // { title, percent }
let keepAlive = null;
let restored = false;

async function saveQueue() {
  try {
    await chrome.storage.session.set({ queue });
  } catch (e) {
    // Too large or not available: the queue still runs while the worker is alive
  }
}

async function restoreQueue() {
  if (restored) {
    return;
  }
  restored = true;
  try {
    const stored = (await chrome.storage.session.get("queue")).queue || [];
    for (const item of stored) {
      if (!queue.some((q) => q.id === item.id)) {
        queue.push(item);
      }
    }
  } catch (e) {
    // no stored queue
  }
  if (queue.length > 0) {
    pump();
  }
}

function queueText() {
  if (!running && queue.length === 0) {
    return "";
  }
  const waiting = Math.max(0, queue.length - 1);
  const now = current ? `Downloading "${current.title}" (${current.percent}%)` : "Downloading";
  return now + (waiting > 0 ? `, ${waiting} more in the queue` : "");
}

// The toolbar badge shows the queue on every tab: the percentage, or how many comics are queued
async function showQueue() {
  try {
    let text = "";
    if (queue.length > 1) {
      text = String(queue.length);
    } else if (running && current) {
      text = current.percent + "%";
    }
    await chrome.action.setBadgeText({ text });
    if (text) {
      await chrome.action.setBadgeBackgroundColor({ color: COLORS.busy });
    }
    // Tab titles include the queue
    const tabs = await chrome.tabs.query({ active: true });
    for (const tab of tabs) {
      updateTab(tab.id, tab.url);
    }
  } catch (e) {
    // closed
  }
}

function startKeepAlive() {
  // Extension calls keep the background worker from being suspended mid-download
  if (!keepAlive) {
    keepAlive = setInterval(() => chrome.runtime.getPlatformInfo(() => {}), 20000);
  }
}

function stopKeepAlive() {
  if (keepAlive) {
    clearInterval(keepAlive);
    keepAlive = null;
  }
}

async function enqueue(tab, force = false) {
  if (!isWebPage(tab.url)) {
    notify("Nothing to download", "This isn't a web page.");
    return;
  }
  if (queue.some((q) => q.url === tab.url)) {
    await flash(tab.id, "This page is already in ComicRack's queue");
    return;
  }
  const asked = askedAgain.get(tab.id);
  askedAgain.delete(tab.id);
  if (asked && asked.url === tab.url && Date.now() - asked.time < AGAIN_MS) {
    force = true;
  }
  let check;
  try {
    check = await api("check?url=" + encodeURIComponent(tab.url));
  } catch (e) {
    await setState(tab.id, "error", "ComicRack isn't running. Start ComicRack and try again.", "!", COLORS.error);
    notify("ComicRack isn't running", "Start ComicRack and click again.");
    return;
  }
  if (check.downloaded && !force) {
    await alreadyDownloaded(tab, check.downloaded);
    return;
  }
  await setState(tab.id, "busy", "Reading the page…");
  let page;
  try {
    [{ result: page }] = await chrome.scripting.executeScript({ target: { tabId: tab.id }, func: collectPage });
  } catch (e) {
    notify("Can't read this page", e.message);
    updateTab(tab.id, tab.url);
    return;
  }
  let prepared;
  try {
    page.queued = running || queue.length > 0;
    page.force = force;
    prepared = await postJson("prepare", page);
  } catch (e) {
    notify("ComicRack can't download this page", e.message);
    updateTab(tab.id, tab.url);
    return;
  }
  if (prepared.mode === "duplicate") {
    // Same title saved before under another address
    await alreadyDownloaded(tab, prepared.message);
    updateTab(tab.id, tab.url);
    return;
  }
  if (prepared.mode === "queued") {
    // Series page: ComicRack downloads the chapters itself
    notify("Series sent to ComicRack", `"${prepared.title}": the chapters are being downloaded by ComicRack.`);
    updateTab(tab.id, tab.url);
    return;
  }
  queue.push({ id: prepared.jobId, url: tab.url, title: prepared.title, prepared, tabId: tab.id });
  await saveQueue();
  if (queue.length > 1) {
    await flash(tab.id, `Added "${prepared.title}" to the queue (${queue.length - 1} ahead of it)`);
    await showQueue();
  } else {
    updateTab(tab.id, tab.url);
  }
  pump();
}

// A short message in the tab's tooltip
async function flash(tabId, text) {
  flashes.set(tabId, 0);
  await setState(tabId, "busy", text, "+1", COLORS.ready);
  flashes.set(tabId, Date.now() + 4000);
  setTimeout(async () => {
    flashes.delete(tabId);
    try {
      const tab = await chrome.tabs.get(tabId);
      updateTab(tabId, tab.url);
    } catch (e) {
      // closed
    }
  }, 4000);
}

async function pump() {
  if (running) {
    return;
  }
  running = true;
  startKeepAlive();
  try {
    while (queue.length > 0) {
      const item = queue[0];
      current = { title: item.title, percent: 0 };
      await showQueue();
      await runItem(item);
      queue.shift();
      current = null;
      await saveQueue();
    }
  } finally {
    running = false;
    current = null;
    stopKeepAlive();
    await clearReferer().catch(() => {});
    await showQueue();
  }
}

function progress(percent) {
  if (current && current.percent !== percent) {
    current.percent = percent;
    showQueue();
  }
}

async function runItem(item) {
  const prepared = item.prepared;
  const jobId = prepared.jobId;
  try {
    try {
      await setReferer(item.url);
    } catch (e) {
      console.warn("Referer rule not available:", e);
    }
    const result = prepared.mode === "files" ? await downloadFiles(item) : await downloadPages(item);
    notify("Saved to ComicRack", `"${result.title}"` + (result.detail ? ` (${result.detail})` : ""));
  } catch (e) {
    if (e.status !== 409 && e.status !== 410) {
      await postJson(`fail?job=${jobId}`, { message: e.message }).catch(() => {});
    }
    notify(e.status === 409 ? "Canceled in ComicRack" : "ComicRack download failed", `"${item.title}": ${e.message}`);
  }
}

// ---------------------------------------------------------------------------------------------
// Downloading page images

async function fetchImage(url) {
  let lastError;
  for (let attempt = 0; attempt <= RETRIES; attempt++) {
    try {
      const response = await fetch(url, { credentials: "include", cache: "force-cache" });
      if (!response.ok) {
        throw new Error(`HTTP ${response.status}`);
      }
      return { data: await response.arrayBuffer(), type: response.headers.get("Content-Type") || "" };
    } catch (e) {
      lastError = e;
      await new Promise((r) => setTimeout(r, 500 * (attempt + 1)));
    }
  }
  throw lastError;
}

// A comic downloaded before is only queued again when the user confirms: by clicking the icon
// again within a few seconds or with the notification's button
async function alreadyDownloaded(tab, message) {
  askedAgain.set(tab.id, { url: tab.url, time: Date.now() });
  await setState(tab.id, "ready", message + "\n\nClick again to download a second copy.", "✓", COLORS.ready);
  chrome.notifications.create("again:" + tab.id, {
    type: "basic",
    iconUrl: "icons/icon128.png",
    title: "Already downloaded",
    message: message.replace(/\n/g, " ") + " Click the icon again to download a second copy.",
    buttons: [{ title: "Download again" }]
  });
}

chrome.notifications.onButtonClicked.addListener(async (id) => {
  if (!id.startsWith("again:")) {
    return;
  }
  chrome.notifications.clear(id);
  try {
    enqueue(await chrome.tabs.get(Number(id.slice(6))), true);
  } catch (e) {
    // tab closed
  }
});

async function downloadPages(item) {
  const { jobId, pages } = item.prepared;
  let done = 0;
  let failed = 0;
  let next = 0;
  let stopped = null;
  const worker = async () => {
    while (next < pages.length && !stopped) {
      const index = next++;
      const p = pages[index];
      try {
        const image = await fetchImage(p.url);
        await api(`page?job=${jobId}&index=${index}`, {
          method: "POST",
          headers: { "Content-Type": image.type || "application/octet-stream", "X-Source-Url": p.url },
          body: image.data
        });
      } catch (e) {
        if (e.status === 409 || e.status === 410) {
          stopped = e;   // canceled or removed in ComicRack
        } else {
          failed++;
          console.warn(`Page ${index + 1} failed:`, p.url, e);
        }
      }
      done++;
      progress(Math.floor((done * 100) / pages.length));
    }
  };
  await Promise.all(Array.from({ length: Math.min(PARALLEL, pages.length) }, worker));
  if (stopped) {
    throw stopped;
  }
  const result = await postJson(`complete?job=${jobId}`, { failed });
  return { title: result.title, detail: `${pages.length - failed} pages` };
}

// ---------------------------------------------------------------------------------------------
// Downloading archives (GetComics): each group's links are tried in order until one gives a file

const CHUNK = 8 * 1024 * 1024;

class LinkError extends Error {}

function fileNameOf(response) {
  const cd = response.headers.get("Content-Disposition") || "";
  const star = cd.match(/filename\*\s*=\s*[^']*''([^;]+)/i);
  const plain = cd.match(/filename\s*=\s*"?([^";]+)"?/i);
  try {
    if (star) {
      return decodeURIComponent(star[1].trim());
    }
  } catch (e) {
    // bad encoding
  }
  if (plain) {
    return plain[1].trim();
  }
  try {
    return decodeURIComponent(new URL(response.url).pathname.split("/").pop() || "");
  } catch (e) {
    return "";
  }
}

function isPage(response) {
  return /text\/html|application\/json/i.test(response.headers.get("Content-Type") || "");
}

// Follows a post's link to the response that carries the file
async function openFile(link) {
  let response = await fetch(link.url, { credentials: "include" });
  if (response.status === 429) {
    throw new LinkError("the host says too many downloads were started; try again later");
  }
  if (!response.ok) {
    throw new LinkError(`the link answered HTTP ${response.status}`);
  }
  const host = new URL(response.url).host.toLowerCase();
  // GetComics' redirect links lead to any of the hosts
  if (host.endsWith("mega.nz") || host.endsWith("mega.co.nz")) {
    throw new LinkError("the link leads to Mega, which ComicRack can't download from");
  }
  if (host.endsWith("pixeldrain.com")) {
    const list = response.url.match(/pixeldrain\.com\/l\/([\w-]+)/i);
    if (list) {
      throw new LinkError("the link is a Pixeldrain folder, which ComicRack can't download");
    }
    const id = response.url.match(/pixeldrain\.com\/(?:u|api\/file)\/([\w-]+)/i);
    if (!id) {
      throw new LinkError("unrecognized Pixeldrain link");
    }
    if (isPage(response)) {
      response = await fetch(`https://pixeldrain.com/api/file/${id[1]}?download`, { credentials: "include" });
    }
    if (!response.ok || isPage(response)) {
      let reason = `HTTP ${response.status}`;
      try {
        const body = await response.json();
        reason = body.message || body.value || reason;
      } catch (e) {
        // not JSON
      }
      throw new LinkError("Pixeldrain refused the download: " + reason);
    }
    return response;
  }
  if (host.endsWith("mediafire.com") && isPage(response)) {
    const html = await response.text();
    const direct = html.match(/href="(https?:\/\/download[^"]*\.mediafire\.com\/[^"]+)"/i);
    if (!direct) {
      throw new LinkError("MediaFire didn't show a download link (the file may be gone)");
    }
    response = await fetch(direct[1], { credentials: "include" });
    if (!response.ok) {
      throw new LinkError(`MediaFire answered HTTP ${response.status}`);
    }
  }
  if (isPage(response)) {
    throw new LinkError("the host showed a web page instead of the file (a browser check or a waiting page). Open the post's download button in a tab once, then click again");
  }
  return response;
}

async function sendChunk(jobId, index, offset, total, name, parts, last) {
  const body = new Blob(parts);
  const query = `job=${jobId}&index=${index}&offset=${offset}&total=${total || 0}&last=${last ? 1 : 0}` + (offset === 0 ? `&name=${encodeURIComponent(name)}` : "");
  await api("file?" + query, { method: "POST", headers: { "Content-Type": "application/octet-stream" }, body });
  return body.size;
}

async function downloadFile(jobId, index, link, fileCount) {
  const response = await openFile(link);
  const total = Number(response.headers.get("Content-Length")) || 0;
  const name = fileNameOf(response);
  const reader = response.body.getReader();
  let offset = 0;
  let parts = [];
  let buffered = 0;
  for (;;) {
    const { done, value } = await reader.read();
    if (value) {
      parts.push(value);
      buffered += value.length;
    }
    if (done || buffered >= CHUNK) {
      offset += await sendChunk(jobId, index, offset, total, name, parts, done);
      parts = [];
      buffered = 0;
      if (total > 0) {
        progress(Math.floor(((index + Math.min(1, offset / total)) * 100) / fileCount));
      }
    }
    if (done) {
      break;
    }
  }
  if (offset === 0) {
    throw new LinkError("the host sent an empty file");
  }
}

async function downloadFiles(item) {
  const { jobId, files } = item.prepared;
  let failed = 0;
  const problems = [];
  for (let i = 0; i < files.length; i++) {
    let ok = false;
    let lastError = null;
    for (const link of files[i].links) {
      try {
        await downloadFile(jobId, i, link, files.length);
        ok = true;
        break;
      } catch (e) {
        if (e.status === 409 || e.status === 410) {
          throw e;   // canceled in ComicRack
        }
        lastError = e;
        console.warn(`${files[i].title} via ${link.service} failed:`, e);
      }
    }
    if (!ok) {
      failed++;
      problems.push(`${files[i].title}: ${lastError ? lastError.message : "no link worked"}`);
    }
    progress(Math.floor(((i + 1) * 100) / files.length));
  }
  if (failed === files.length) {
    throw new Error(problems[0] || "No file could be downloaded");
  }
  const result = await postJson(`complete?job=${jobId}`, { failed });
  const saved = result.count === 1 ? "1 file" : `${result.count} files`;
  return { title: result.title, detail: failed > 0 ? `${saved}; ${failed} failed` : saved };
}

// ---------------------------------------------------------------------------------------------

function notify(title, message) {
  chrome.notifications.create({
    type: "basic",
    iconUrl: "icons/icon128.png",
    title,
    message: message || ""
  });
}

chrome.action.onClicked.addListener(enqueue);
chrome.runtime.onStartup.addListener(restoreQueue);
restoreQueue();
