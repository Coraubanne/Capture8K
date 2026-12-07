import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { randomUUID } from "node:crypto";
import { mkdir, mkdtemp, readFile, readdir, rm, writeFile } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { createInterface } from "node:readline";
import { setTimeout as sleep } from "node:timers/promises";
import { deflateSync, crc32 } from "node:zlib";

const root = join(process.env.LOCALAPPDATA, "Capture8K");
const version = await readFile(join(root, "version"), "utf8");
const directory = await mkdtemp(join(tmpdir(), "Capture8K-test-"));
const settings = join(root, "settings.json");
const backup = await readFile(settings).catch(error => {
  if (error.code !== "ENOENT") throw error;
});
const adobe = join(directory, "Adobe", "UXP", "PluginsStorage", "PPRO", "26.0.0", "External",
  "fr.clipflow.premiere.bridge", "PluginData");
const firstProject = join(directory, "Premier projet.prproj");
const otherProject = join(directory, "Autre projet.prproj");
const fixture = await readFile(new URL("../tests/fixtures/native-8k.png", import.meta.url));
const width = fixture.readUInt32BE(16);
const height = fixture.readUInt32BE(20);

function flatPng(width, height) {
  function chunk(type, data) {
    const bytes = Buffer.concat([Buffer.from(type), data]);
    const result = Buffer.alloc(bytes.length + 8);
    result.writeUInt32BE(data.length);
    bytes.copy(result, 4);
    result.writeUInt32BE(crc32(bytes), result.length - 4);
    return result;
  }
  const header = Buffer.alloc(13);
  header.writeUInt32BE(width);
  header.writeUInt32BE(height, 4);
  header.set([8, 2], 8);
  return Buffer.concat([fixture.subarray(0, 8), chunk("IHDR", header),
    chunk("IDAT", deflateSync(Buffer.alloc(height * (width * 3 + 1)))), chunk("IEND", Buffer.alloc(0))]);
}

await writeFile(settings, JSON.stringify({ resolution: "8k", outputMode: "custom", customDirectory: directory }));
const child = spawn(join(root, "Host", version, "Capture8K.exe"), ["chrome-extension://test/"], {
  windowsHide: true,
  env: { ...process.env, APPDATA: directory }
});
createInterface({ input: child.stderr }).on("line", line => console.error(line));
let pending = Buffer.alloc(0);
const messages = [];
child.stdout.on("data", bytes => {
  pending = Buffer.concat([pending, bytes]);
  while (pending.length >= 4) {
    const count = pending.readUInt32LE();
    if (pending.length < count + 4) break;
    messages.push(JSON.parse(pending.subarray(4, count + 4).toString()));
    pending = pending.subarray(count + 4);
  }
});
function send(message) {
  const data = Buffer.from(JSON.stringify(message));
  const header = Buffer.alloc(4);
  header.writeUInt32LE(data.length);
  child.stdin.write(Buffer.concat([header, data]));
}
async function waitFor(predicate) {
  for (let attempt = 0; attempt < 1200 && child.exitCode === null; attempt++) {
    const found = messages.findIndex(predicate);
    if (found >= 0) return messages.splice(found, 1)[0];
    await sleep(25);
  }
  assert.fail(`Missing host message (exit ${child.exitCode}): ${JSON.stringify(messages)}`);
}

async function capture(id, name, render, expectedWidth = width, expectedHeight = height, reference = fixture) {
  send({ type: "save-begin", jobId: id, filename: name, expectedWidth, expectedHeight,
    certificate: { native: true, fullVisibleViewport: true, upscale: false, targetLongEdge: Math.max(expectedWidth, expectedHeight) } });
  const ready = await waitFor(message => message.type === "save-ready" && message.jobId === id);
  assert.equal(ready.ok, true, ready.error);
  for (const [kind, bytes] of [["reference", reference], ["baseline", reference], ["render", render]]) {
    const encoded = bytes.toString("base64");
    for (let offset = 0; offset < encoded.length; offset += 640 * 1024) {
      send({ type: "save-chunk", jobId: id, kind, data: encoded.slice(offset, offset + 640 * 1024) });
    }
  }
  send({ type: "save-end", jobId: id });
  return waitFor(message => message.type === "save-complete" && message.jobId === id);
}

try {
  send({ type: "ping", captureId: "test-8k" });
  const status = await waitFor(message => message.type === "settings");
  assert.equal(status.platform, "windows");
  assert.equal(status.captureId, "test-8k");
  assert.equal(status.outputDirectory, directory);
  send({ type: "check-bridge-update" });
  const update = await waitFor(message => message.type === "bridge-update-status");
  assert.equal(update.result.ok, false);
  assert.match(update.result.error, /inactive/);

  const saved = await capture(randomUUID(), "Capture Firefox 8k.png", fixture);
  assert.equal(saved.ok, true, saved.error);
  assert.equal(saved.renderMeanDifference, 0);
  assert.deepEqual(await readFile(saved.path), fixture);

  const marker = flatPng(3840, 2160);
  send({ type: "ping", captureId: "test-4k" });
  await waitFor(message => message.captureId === "test-4k");
  const fourK = await capture(randomUUID(), "4k.png", marker, 3840, 2160, marker);
  assert.equal(fourK.ok, true, fourK.error);
  assert.deepEqual(await readFile(fourK.path), marker);

  send({ type: "ping", captureId: "test-mismatch" });
  await waitFor(message => message.captureId === "test-mismatch");
  const mismatch = await capture(randomUUID(), "mismatch.png", flatPng(width, height));
  assert.equal(mismatch.ok, false);
  assert.match(mismatch.error, /rendu haute définition/);
  assert.deepEqual((await readdir(directory)).filter(path => path.endsWith(".png")).sort(), ["4k.png", "Capture Firefox 8k.png"]);

  send({ type: "set-completion-sound", enabled: false });
  assert.equal((await waitFor(message => message.type === "completion-sound-status")).enabled, false);
  send({ type: "set-settings", outputMode: "premiere" });
  assert.equal((await waitFor(message => message.type === "settings-changed")).outputMode, "premiere");
  await mkdir(adobe, { recursive: true });
  await writeFile(firstProject, "");
  await writeFile(otherProject, "");
  const state = join(adobe, "active-project.json");
  await writeFile(state, JSON.stringify({ projectPath: firstProject, updatedAt: Date.now() }));
  send({ type: "ping", captureId: "project-a" });
  const premiere = await waitFor(message => message.captureId === "project-a");
  assert.equal(premiere.captureError, null);
  await writeFile(state, JSON.stringify({ projectPath: otherProject, updatedAt: Date.now() }));
  const id = randomUUID();
  const queued = await capture(id, "premiere.png", fixture);
  assert.equal(queued.ok, true, queued.error);
  assert.equal(queued.premiereImportQueued, true, queued.premiereImportWarning);
  const importRequest = JSON.parse(await readFile(join(adobe, "Imports", `capture8k_${id}.json`), "utf8"));
  assert.equal(importRequest.projectPath, firstProject);
  assert.equal(importRequest.mediaPath, queued.path);
  console.log("Windows native host: 4K, 8K, fidelity rejection, update gating and pinned Premiere project verified.");
} finally {
  child.stdin.end();
  if (child.exitCode === null) await new Promise(resolve => child.once("exit", resolve));
  if (backup) await writeFile(settings, backup);
  else await rm(settings, { force: true });
  await rm(directory, { recursive: true, force: true });
}
