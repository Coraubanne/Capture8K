import assert from "node:assert/strict";
import { mkdtemp, readFile, rm, writeFile } from "node:fs/promises";
import { createServer } from "node:http";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { chromium } from "playwright";

const root = join(process.env.LOCALAPPDATA, "Capture8K");
const directory = await mkdtemp(join(tmpdir(), "Capture8K-browser-"));
const settings = join(root, "settings.json");
const extensionPath = join(root, "Chrome");
const backup = await readFile(settings).catch(error => {
  if (error.code !== "ENOENT") throw error;
});
const site = createServer((_, response) => {
  response.writeHead(200, { "Content-Type": "text/html;charset=utf-8" });
  response.end(`<!doctype html><meta charset="utf-8"><title>Capture8K test</title>
  <style>*{box-sizing:border-box}body{margin:0;font:28px Arial;color:#253448;background:#ecc}
  header,footer{position:fixed;left:0;right:0;height:20px;background:#102840}
  header{top:0}footer{bottom:0;background:#0e7561}
  main{min-height:1800px;padding:24px;display:grid;grid-template-columns:repeat(3,1fr);gap:20px}
  section{min-height:120px;padding:20px;background:white;border:2px solid #587488}</style>
  <main>${Array.from({ length: 30 }, (_, i) => `<section>Test ${i + 1}<p>Viewport and browser raster</p></section>`).join("")}</main>
  <header></header><footer></footer>`);
});
await new Promise(resolve => site.listen(0, "127.0.0.1", resolve));
let context;
try {
  await writeFile(settings, JSON.stringify({ resolution: "8k", outputMode: "custom", customDirectory: directory }));
  context = await chromium.launchPersistentContext(join(directory, "profile"), {
    channel: "chromium",
    headless: true,
    viewport: null,
    args: [
      `--disable-extensions-except=${extensionPath}`, `--load-extension=${extensionPath}`,
      "--silent-debugger-extension-api", "--window-size=1280,920"
    ],
  });
  const worker = context.serviceWorkers()[0] ?? await context.waitForEvent("serviceworker");
  const probe = await context.newPage();
  await probe.goto(new URL("popup.html", worker.url()).href);
  const page = await context.newPage();
  await page.goto(`http://127.0.0.1:${site.address().port}/`);
  await page.bringToFront();
  await page.evaluate(() => window.scrollTo(0, 245));
  const current = () => page.evaluate(() => [innerWidth, innerHeight, scrollY, devicePixelRatio]);
  const before = await current();
  assert.equal(before[2], 245);

  for (const [formatId, longEdge] of [["4k", 3840], ["8k", 7680]]) {
    const result = await probe.evaluate(formatId => chrome.runtime.sendMessage({ type: "capture8k-start", formatId }), formatId);
    assert.equal(result.ok, true, JSON.stringify(result));
    assert.equal(result.native, true);
    assert.equal(result.upscale, false);
    assert.equal(Math.max(result.width, result.height), longEdge);
    assert.ok(result.elapsedMs <= 30_000, `Capture took ${result.elapsedMs} ms`);
    const png = await readFile(result.path);
    assert.equal(png.readUInt32BE(16), result.width);
    assert.equal(png.readUInt32BE(20), result.height);
    assert.deepEqual(await current(), before);
    console.log(`Chromium ${formatId}: ${result.width} × ${result.height} in ${result.elapsedMs} ms, viewport preserved`);
  }
} finally {
  await context?.close();
  await new Promise(resolve => site.close(resolve));
  if (backup) await writeFile(settings, backup);
  else await rm(settings, { force: true });
  await rm(directory, { recursive: true, force: true });
}
