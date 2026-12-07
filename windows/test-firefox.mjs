import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { cp, mkdtemp, readFile, rm, writeFile } from "node:fs/promises";
import { createServer } from "node:http";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { setTimeout as sleep } from "node:timers/promises";

const root = join(process.env.LOCALAPPDATA, "Capture8K");
const directory = await mkdtemp(join(tmpdir(), "Capture8K-Firefox-"));
const settings = join(root, "settings.json");
const backup = await readFile(settings).catch(error => {
  if (error.code !== "ENOENT") throw error;
});
const site = createServer((_, response) => {
  response.writeHead(200, { "Content-Type": "text/html;charset=utf-8" });
  response.end(`<!doctype html><meta charset="utf-8"><title>Capture8K Gecko test</title>
  <style>body{margin:0;min-height:1800px;background:#d9e3eb;font:28px sans-serif}
  section{margin:24px;padding:24px;background:white;border-left:20px solid #26435e}
  header,footer{position:fixed;left:0;right:0;height:22px;background:#26435e}
  header{top:0}footer{bottom:0;background:#0e7561}</style>
  ${Array.from({ length: 24 }, (_, i) => `<section>Gecko visible viewport · ${i + 1}</section>`).join("")}
  <header></header><footer></footer><button id="capture8k-test" hidden></button>`);
});
await new Promise(resolve => site.listen(0, "127.0.0.1", resolve));
const route = `http://127.0.0.1:${site.address().port}/`;
const child = spawn(process.env.GECKODRIVER ?? "geckodriver", ["--port", "4444"], { stdio: "inherit", windowsHide: true });
let session;
async function request(path, body, method = body === undefined ? "GET" : "POST") {
  const response = await fetch("http://127.0.0.1:4444" + path, {
    method, headers: { "Content-Type": "application/json" }, body: JSON.stringify(body),
    signal: AbortSignal.timeout(45_000),
  });
  const { value } = await response.json();
  assert.ok(response.ok, value?.message ?? JSON.stringify(value));
  return value;
}

try {
  await writeFile(settings, JSON.stringify({ resolution: "8k", outputMode: "custom", customDirectory: directory }));
  for (let attempt = 0; attempt < 50; attempt++) {
    try { await request("/status"); break; }
    catch (error) {
      if (attempt === 49) throw error;
      await sleep(100);
    }
  }
  ({ sessionId: session } = await request("/session", {
    capabilities: { alwaysMatch: { browserName: "firefox", "moz:firefoxOptions": {
      args: ["-headless"],
    } } },
  }));
  const command = (suffix, body) => request(`/session/${session}${suffix}`, body);
  await command("/timeouts", { script: 35_000 });

  // Keep the installed add-on intact. Give the fixture a way to invoke
  // the normal popup command in a temporary copy of the exact bundle.
  const extension = join(directory, "extension");
  await cp(join(root, "Firefox"), extension, { recursive: true });
  const manifestPath = join(extension, "manifest.json");
  const manifest = JSON.parse(await readFile(manifestPath, "utf8"));
  manifest.content_scripts = [{ matches: ["http://127.0.0.1/*"], js: ["smoke-probe.js"] }];
  await writeFile(manifestPath, JSON.stringify(manifest));
  await writeFile(join(extension, "smoke-probe.js"), `
    const trigger = document.querySelector("#capture8k-test");
    trigger?.addEventListener("click", async () => {
      try {
        const formatId = trigger.dataset.format;
        const result = await browser.runtime.sendMessage({ type: "capture8k-start", formatId });
        trigger.dataset.result = JSON.stringify(result);
      } catch (error) {
        trigger.dataset.result = JSON.stringify({ error: error.message });
      }
    });
    if (trigger) trigger.dataset.ready = "true";
  `);
  await command("/moz/addon/install", { path: extension, temporary: true });

  await command("/url", { url: route });
  await command("/execute/sync", { script: "window.scrollTo(0, 245)", args: [] });
  const before = await command("/execute/sync", { script: "return [innerWidth, innerHeight, scrollY]", args: [] });
  assert.equal(before[2], 245);
  for (const [formatId, longEdge] of [["4k", 3840], ["8k", 7680]]) {
    const capture = await command("/execute/async", { script: `
      const [formatId, done] = arguments;
      const trigger = document.querySelector("#capture8k-test");
      const ready = setInterval(() => {
        if (!trigger.dataset.ready) return;
        clearInterval(ready);
        delete trigger.dataset.result;
        trigger.dataset.format = formatId;
        const observer = new MutationObserver(() => {
          if (!trigger.dataset.result) return;
          observer.disconnect();
          done(JSON.parse(trigger.dataset.result));
        });
        observer.observe(trigger, { attributes: true, attributeFilter: ["data-result"] });
        trigger.click();
      }, 50);
    `, args: [formatId] });
    assert.equal(capture?.ok, true, JSON.stringify(capture));
    assert.equal(Math.max(capture.width, capture.height), longEdge);
    assert.ok(capture.elapsedMs <= 30_000, `Capture took ${capture.elapsedMs} ms`);
    const png = await readFile(capture.path);
    assert.equal(png.readUInt32BE(16), capture.width);
    assert.equal(png.readUInt32BE(20), capture.height);
    const after = await command("/execute/sync", { script: "return [innerWidth, innerHeight, scrollY]", args: [] });
    assert.deepEqual(after, before);
    console.log(`Firefox ${formatId}: ${capture.width} × ${capture.height} in ${capture.elapsedMs} ms, viewport preserved`);
  }
} finally {
  if (session) await request(`/session/${session}`, undefined, "DELETE").catch(() => undefined);
  child.kill();
  await new Promise(resolve => site.close(resolve));
  if (backup) await writeFile(settings, backup);
  else await rm(settings, { force: true });
  await rm(directory, { recursive: true, force: true });
}
