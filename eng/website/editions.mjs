import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { escape, read } from "./docs.mjs";

const line = version => version.split(".").slice(0, 2).join(".");

export function developmentGuide(version, ref, pages, downloads) {
  const setup = pages.find(page => page.directory === "guide/setup/");
  assert.ok(setup?.body.includes('id="install-a-nightly"'), "Missing nightly setup instructions");
  const highlights = JSON.parse(read("website/next.json"))[line(version)] ?? [];
  for (const { topic, section } of highlights) {
    const page = pages.find(p => p.directory === `guide/${topic}/`);
    assert.ok(page?.body.includes(`id="${section}"`), `Missing development guide target: ${topic}#${section}`);
  }
  return { version, ref, pages, downloads: [...downloads], highlights };
}

export function publishedNightly(path, stable) {
  if (!path) return;
  const guide = JSON.parse(readFileSync(path, "utf8"));
  assert.match(guide.version, /^\d+\.\d+\.0-nightly\.\d+\.\d+$/);
  assert.match(guide.ref, /^[a-f0-9]{40}$/);
  assert.match(guide.download, /^https:\/\/github\.com\/[\w.-]+\/[\w.-]+\/actions\/runs\/\d+\/artifacts\/\d+$/);
  const [major, minor] = line(guide.version).split(".").map(Number);
  const [releasedMajor, releasedMinor] = line(stable).split(".").map(Number);
  if (major < releasedMajor || (major === releasedMajor && minor <= releasedMinor)) return;
  if (!guide.pages.length) return;
  assert.ok(guide.pages.some(p => p.directory === "guide/"));
  for (const page of guide.pages) assert.match(page.directory, /^guide\/(?:[\w-]+\/)?$/);
  for (const [file] of guide.downloads) assert.match(file, /^guide\/[\w-]+\/[\w.]+\.trulic$/);
  return guide;
}

export function invitation(guide, prefix, fill) {
  if (!guide?.highlights.length) {
    const setup = guide ? prefix + "guide/setup/index.html" : "https://github.com/trulic/trulic/blob/main/docs/guide/getting-started/README.md";
    return {
      previewLabel: "Previews and nightlies",
      highlights: `<p class="caption"><a href="${setup}#previews-and-nightlies">Try a preview or nightly build</a> to test experimental changes. Features can change or disappear before release.</p>`,
    };
  }
  const cards = guide.highlights.map(({ topic, section, title, description }) =>
    `<a class="card" href="${prefix}guide/${escape(topic)}/index.html#${escape(section)}">
    <strong>${escape(title)}</strong>
    <span>${escape(description)}</span>
  </a>`).join("\n  ");
  return {
    previewLabel: "What’s next in v" + line(guide.version),
    highlights: fill("next.template.html", { line: line(guide.version), prefix, cards }),
  };
}

export function versionBar(directory, base, stable, nightly) {
  if (!nightly || !/^(?:next\/)?guide\//.test(directory)) return "";
  const development = directory.startsWith("next/");
  const topic = directory.replace(/^next\//, "");
  const other = development ? stable : nightly;
  const match = other.pages.some(p => p.directory === topic);
  const target = base + (development ? "" : "next/") + (match ? topic : "guide/") + "index.html";
  const label = development ? "Stable" : "Development";
  const link = `<a href="${target}">${label}${match ? "" : " guides"} v${development ? stable.version : line(nightly.version)}</a>`;
  const tabs = development
    ? `${link}<span aria-current="true">Development</span>`
    : `<span aria-current="true">Stable v${stable.version}</span>${link}`;
  const notice = development
    ? `<span>Trulic v${nightly.version}</span>
      <a class="link" href="${nightly.download}">Download nightly ↓</a>
      <a class="link" href="${base}next/guide/setup/index.html#install-a-nightly">Install</a>`
    : "";
  return `<div class="versions${development ? " development" : ""}">
    <div class="wrap">
      <nav aria-label="Guide version">${tabs}</nav>
      ${notice}
    </div>
  </div>`;
}
