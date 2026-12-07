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
  <header></header><footer></footer>
  <svg width="32" height="12" style="position:fixed;left:40px;top:24px" aria-hidden="true">
    <rect width="32" height="12" fill="white"/>
    ${Array.from({ length: 32 }, (_, i) => `<rect x="${i}" width=".5" height="12" fill="black"/>`).join("")}
  </svg>`);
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
    if (formatId === "8k") {
      // The SVG has half-CSS-pixel stripes. The 8K raster should resolve
      // repeated black and white stripes that the 1x viewport blends into gray.
      const contrast = await probe.evaluate(async ({ base64, width, viewportWidth }) => {
        const blob = new Blob([Uint8Array.fromBase64(base64)], { type: "image/png" });
        const image = await createImageBitmap(blob);
        const scale = width / viewportWidth;
        const canvas = new OffscreenCanvas(Math.floor(30 * scale), 1);
        const context = canvas.getContext("2d");
        context.drawImage(image, -Math.ceil(41 * scale), -Math.floor(30 * scale));
        const line = context.getImageData(0, 0, canvas.width, 1).data;
        let last = 0;
        let transitions = 0;
        for (let i = 0; i < line.length; i += 4) {
          const color = line[i] < 60 ? -1 : line[i] > 195 ? 1 : 0;
          if (color && color !== last) {
            transitions++;
            last = color;
          }
        }
        image.close();
        return transitions;
      }, { base64: png.toString("base64"), width: result.width, viewportWidth: before[0] });
      assert.ok(contrast >= 40, `8K raster resolved only ${contrast} stripe transitions`);
    }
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
