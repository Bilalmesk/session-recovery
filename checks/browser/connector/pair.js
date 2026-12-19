const id = document.querySelector("#identifier");
id.value = chrome.runtime.id;
id.addEventListener("focus", () => id.select());
const statusLine = document.querySelector("#state");
const pair = document.querySelector("#pair");
pair.addEventListener("click", async () => {
  pair.disabled = true;
  statusLine.textContent = "Connecting…";
  try {
    const browser = document.querySelector("#browser").value;
    if (!await chrome.runtime.sendMessage({browser})) throw new Error();
    for (let i = 0; i < 25; ++i) {
      await new Promise(resolve => setTimeout(resolve, 400));
      if (await chrome.action.getBadgeText({}) === "ON") {
        statusLine.textContent = "Connected. Return to Studio to capture.";
        return;
      }
    }
    throw new Error();
  } catch {
    statusLine.textContent = "Check the pairing in Studio and try again [B15].";
  } finally { pair.disabled = false; }
});
