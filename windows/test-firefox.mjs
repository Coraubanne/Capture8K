import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { mkdtemp, readFile, rm, writeFile } from "node:fs/promises";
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
  <header></header><footer></footer>`);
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
  const uuid = "e4d4a9fb-2add-4dab-b741-a673428845e1";
  ({ sessionId: session } = await request("/session", {
    capabilities: { alwaysMatch: { browserName: "firefox", "moz:firefoxOptions": {
      args: ["-headless", "--width=1280", "--height=920"],
      prefs: { "extensions.webextensions.uuids": JSON.stringify({ "capture8k@coraubanne": uuid }) },
    } } },
  }));
  const command = (suffix, body) => request(`/session/${session}${suffix}`, body);
  await command("/timeouts", { script: 35_000 });
  await command("/moz/addon/install", { path: join(root, "Firefox"), temporary: true });

  await command("/url", { url: route });
  const content = await command("/window");
  await command("/execute/sync", { script: "window.scrollTo(0, 245)", args: [] });
  const before = await command("/execute/sync", { script: "return [innerWidth, innerHeight, scrollY]", args: [] });
  assert.equal(before[2], 245);
  const { handle: probe } = await command("/window/new", { type: "tab" });
  await command("/window", { handle: probe });
  await command("/url", { url: `moz-extension://${uuid}/popup.html` });

  for (const [formatId, longEdge] of [["4k", 3840], ["8k", 7680]]) {
    await command("/window", { handle: probe });
    const result = await command("/execute/async", { script: `
      const [formatId, route, done] = arguments;
      browser.tabs.query({ currentWindow: true }).then(async tabs => {
        await browser.tabs.update(tabs.find(tab => tab.url === route).id, { active: true });
        const capture = await browser.runtime.sendMessage({ type: "capture8k-start", formatId });
        const { capture8kState } = await browser.storage.session.get("capture8kState");
        done({ capture, certificate: capture8kState?.certificate });
      }).catch(error => done({ error: error.message }));
    `, args: [formatId, route] });
    const { capture, certificate } = result;
    assert.equal(capture?.ok, true, JSON.stringify(result));
    assert.equal(certificate.native, true);
    assert.equal(certificate.upscale, false);
    assert.equal(Math.max(capture.width, capture.height), longEdge);
    assert.ok(capture.elapsedMs <= 30_000, `Capture took ${capture.elapsedMs} ms`);
    const png = await readFile(capture.path);
    assert.equal(png.readUInt32BE(16), capture.width);
    assert.equal(png.readUInt32BE(20), capture.height);
    await command("/window", { handle: content });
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
