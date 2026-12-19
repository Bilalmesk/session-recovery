// Only the toolbar action initiates a connection. No history, storage or network permissions.
async function exportTabs() {
  const windows = await chrome.windows.getAll({populate:true, windowTypes:["normal"]});
  const groups = [];
  let remaining = 150, budget = 30000;
  for (const win of windows) {
    if (win.incognito || win.type !== "normal" || groups.length >= 20) continue;
    const group = [];
    for (const tab of win.tabs ?? []) {
      if (tab.incognito || !tab.url || tab.pendingUrl || !URL.canParse(tab.url)) continue;
      const url = new URL(tab.url);
      if (!["http:", "https:"].includes(url.protocol) || url.username || url.password) continue;
      url.hash = "";
      url.search = "";
      if (!remaining || url.href.length > 4096 || url.href.length > budget) continue;
      group.push(url.href);
      budget -= url.href.length;
      remaining--;
    }
    if (group.length) groups.push(group);
  }
  return groups;
}

async function badge(text, title) {
  await chrome.action.setTitle({title});
  await chrome.action.setBadgeText({text});
}

async function connectStudio(choice) {
  if (await chrome.action.getBadgeText({}) === "ON") return;
  const port = chrome.runtime.connectNative("com.bilalmesk.session_recovery_studio");
  const stop = async () => {
    chrome.action.onClicked.removeListener(stop);
    port.disconnect();
    await badge("", "Connect live tabs to Session Recovery");
  };
  port.onDisconnect.addListener(async () => {
    const error = chrome.runtime.lastError;
    chrome.action.onClicked.removeListener(stop);
    await badge(error ? "ERR" : "", error ? "Check pairing in Studio" : "Connect live tabs to Session Recovery");
  });
  port.onMessage.addListener(async message => {
    try {
      if (message === "connected") {
        await badge("ON", "Live tabs connected · Click to disconnect");
        chrome.action.onClicked.addListener(stop);
      } else if (message === "capture") {
        port.postMessage(await exportTabs());
      }
    } catch { await stop(); }
  });
  const brave = await navigator.brave?.isBrave?.();
  const browser = brave ? "brave.exe" : navigator.userAgent.includes("Edg/") ? "msedge.exe" : "chrome.exe";
  port.postMessage(["brave.exe","chrome.exe","msedge.exe","chromium.exe"].includes(choice) ? choice : browser);
}
chrome.action.onClicked.addListener(async tab => {
  if (!tab.incognito) {
    try { await connectStudio(); }
    catch { await badge("ERR","Check pairing in Studio"); }
  }
});

chrome.runtime.onMessage.addListener((message, sender, respond) => {
  if (sender.id !== chrome.runtime.id || sender.url !== chrome.runtime.getURL("pair.html")) return;
  async function pair() {
    try {
      await connectStudio(message.browser);
      respond(true);
    } catch { respond(false); }
  }
  void pair();
  return true;
});
