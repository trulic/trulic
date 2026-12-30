import assert from "node:assert/strict";
import { marked, Renderer } from "marked";
import { existsSync } from "node:fs";
import { join, posix } from "node:path";
import GithubSlugger from "github-slugger";
import { read, escape, root } from "./docs.mjs";
import { checkGuideModule, checkedDownload, offlineGuide, version } from "./verify.mjs";

function topicList(overview) {
  const entries = Array.from(overview.matchAll(/^- `trulic guide (\w+)`: (.+)$/gm), ([, slug, question]) =>
    [slug, question[0].toUpperCase() + question.slice(1)]);
  assert.ok(entries.length, "Missing language guide topics");
  return new Map(entries);
}

const offline = topicList(offlineGuide);
export const topics = [
  ["", "How does a shipping threshold work?"],
  ...topicList(read("docs/guide/language/README.md")),
].map(([slug, description]) => {
  const file = "docs/guide/language/" + (slug || "README") + ".md";
  const label = slug ? read(file).match(/^# (.+?): /)[1] : "Your first rule";
  const command = slug ? "trulic guide " + slug : "trulic guide";
  return { slug, label, file, description, command, onlineOnly: !!slug && !offline.has(slug),
    directory: "guide/" + (slug || "first-rule") + "/" };
});

// Older project guides link to the language topics in a flat directory.
const split = existsSync(join(root, "docs/guide/modeling.md"));
const articles = [
  ["setup", "Project setup", "Install the CLI and set up a .NET project, editor and CI build.",
    split ? "docs/guide/getting-started/README.md" : "docs/getting-started.md"],
  ["modeling", split ? "Domain modeling" : "Usage guide", "Build a domain from types, functions, decisions and events.",
    split ? "docs/guide/modeling.md" : "docs/usage-guide.md"],
  ...(split ? [
    ["integration", "Integration", "Validate requests, restore data and call rules from .NET.", "docs/guide/integration/README.md"],
    ["tooling", "Tooling", "Inspect callers, repeat a failure, compare builds or upgrade.", "docs/guide/tooling/README.md"],
  ] : []),
].map(([slug, label, description, file]) => ({ directory: "guide/" + slug + "/", file, label, description }));

async function articlePage(article, downloads, renderTemplate, source) {
  const routes = new Map([
    ...[...articles, ...topics].map(page => [page.file, page.directory]),
    ["docs/guide/getting-started/first-rule.md", "get-started/"],
    ["docs/guide/worked-examples/README.md", "examples/"],
  ]);
  if (split) routes.set("docs/guide/README.md", "guide/");
  else for (const topic of topics) routes.set("docs/guide/" + posix.basename(topic.file), topic.directory);
  const tokens = marked.lexer(read(article.file));
  const slugger = new GithubSlugger();
  const renderer = new Renderer();
  renderer.heading = token => {
    const id = slugger.slug(token.text.replaceAll("`", ""));
    return `<h${token.depth} id="${id}">${renderer.parser.parseInline(token.tokens)}</h${token.depth}>`;
  };
  renderer.link = token => {
    let href = token.href;
    if (!/^(?:#|\w+:|\/)/.test(href)) {
      const [path, hash] = href.split("#");
      const file = posix.join(posix.dirname(article.file), path);
      const local = routes.get(file);
      href = (local ? "../../" + local + "index.html" : source + "/" + file) + (hash ? "#" + hash : "");
    }
    return Renderer.prototype.link.call(renderer, { ...token, href });
  };
  renderer.table = table;
  for (const token of tokens.filter(t => t.type === "code" && t.lang === "trulic emit")) {
    const file = moduleName(token.text) + ".trulic";
    const checked = await checkedDownload(file, token.text + "\n", []);
    downloads.set(article.directory + file, checked.source);
  }
  renderer.code = token => {
    let label = token.lang;
    let text = token.text;
    if (token.lang === "trulic emit") {
      const file = moduleName(text) + ".trulic";
      text = downloads.get(article.directory + file).trimEnd();
      label = `<a href="${file}" download>${file} ↓</a>`;
    } else if (token.lang?.startsWith("trulic")) {
      label = "Partial example";
    }
    return `<div class="card fragment"><div class="toolbar">${label || "Example"}</div><pre><code>${escape(text)}</code></pre></div>`;
  };
  const content = marked.parser(tokens, { renderer });
  return {
    ...article, title: article.label + " · Trulic guides",
    render: metadata => renderTemplate("article.template.html", metadata, { content }),
  };
}

function table(token) {
  return `<div class="table-wrap" tabindex="0">${Renderer.prototype.table.call(this, token)}</div>`;
}

function moduleName(text) {
  const match = text.match(/^module (\w+(?:\.\w+)*)\n/);
  assert.ok(match, "Expected a complete guide module");
  return match[1];
}

function moduleCard(name, text, results) {
  const file = name + ".trulic";
  return `<div class="card lesson-example">
    <div class="source" data-copy="Copy module">
      <div class="toolbar"><a href="${file}" download aria-label="Download ${file}">${file} ↓</a></div>
      <pre><code>${escape(text)}</code></pre>
    </div>
    <div class="results-list">
      <p class="eyebrow">Build passed · Trulic v${escape(version)}</p>
      ${marked.parse(results.replace(/^## /gm, "### "))}
    </div>
    <details>
      <summary>Run this module</summary>
      <p>Start in an empty directory with the .NET 11 SDK. Skip the first command if you have this CLI version.</p>
      <div data-copy="Copy setup commands">
        <div class="toolbar">Terminal</div>
        <pre><code>dotnet tool install --global Trulic.Cli --version ${escape(version)}
trulic init Shop.Domain
cd Shop.Domain</code></pre>
      </div>
      <p>Replace the contents of <code>domain/Sample.trulic</code> with <a href="${file}" download>${file}</a>. Run <code>trulic compile</code>.</p>
      <p>Compare <code>docs/generated/${name}.md</code> with the results above. For the next example, replace the contents of <code>domain/Sample.trulic</code> again.</p>
    </details>
  </div>`;
}

async function lesson(topic, downloads, base) {
  const tokens = marked.lexer(read(topic.file));
  const title = tokens.shift();
  assert.equal(title.depth, 1);
  const heading = topic.slug ? topic.description : title.text;
  const results = new Map();
  for (const token of tokens.filter(t => t.type === "code" && t.lang === "trulic emit")) {
    const name = moduleName(token.text);
    const source = token.text + "\n";
    assert.ok(!results.has(name), "Duplicate guide module: " + name);
    results.set(name, await checkGuideModule(name, source));
    downloads.set(topic.directory + name + ".trulic", source);
  }
  assert.ok(results.size, "No runnable example for " + topic.label);

  const renderer = new Renderer();
  renderer.code = token => {
    if (token.lang === "trulic emit") {
      const name = moduleName(token.text);
      return moduleCard(name, token.text, results.get(name));
    }
    const label = { "trulic ignore": "Partial example", csharp: "C# caller", text: "Diagnostic" }[token.lang];
    assert.ok(label, "Unknown guide example: " + token.lang);
    return `<div class="card fragment"><div class="toolbar">${label}</div><pre><code>${escape(token.text)}</code></pre></div>`;
  };
  renderer.codespan = token => {
    const code = Renderer.prototype.codespan.call(renderer, token);
    const link = topics.find(t => token.text === t.command);
    if (!link) return code;
    return `<a href="${base}${link.directory}index.html">${link.onlineOnly ? escape(link.label) : code}</a>`;
  };
  renderer.table = table;
  return { heading: escape(heading), content: marked.parser(tokens, { renderer }) };
}

export async function guidePages(downloads, renderTemplate, source) {
  const groups = [
    ["Project guides", articles],
    ["Language guide", topics],
  ].map(([label, items]) => `<section>
    <h2>${label}</h2>
    <div class="topic-list">${items.map(t => `<a href="../${t.directory}index.html">
      <strong>${escape(t.label)}${t.onlineOnly ? " · Web only" : ""}</strong><span>${escape(t.description)}</span><svg aria-hidden="true"><use href="#arrow"/></svg>
    </a>`).join("")}</div>
  </section>`).join("\n");
  const pages = [{
    directory: "guide/",
    title: "Guides · Trulic",
    description: "Learn Trulic with working examples of decisions, state changes, verification and calls from C#.",
    render: metadata => renderTemplate("topics.template.html", metadata, { groups, offlineCount: offline.size }),
  }];
  for (const article of articles) pages.push(await articlePage(article, downloads, renderTemplate, source));
  for (const [index, topic] of topics.entries()) {
    const base = "../../";
    const { heading, content } = await lesson(topic, downloads, base);
    const next = topics[index + 1];
    const fields = {
      heading, content, topic: topic.label,
      availability: topic.onlineOnly ? "Web only for Trulic v" + escape(version) : `Read offline with <code>${topic.command}</code>`,
      topics: topics.map(t => `<a href="${base}${t.directory}index.html"${t === topic ? ' aria-current="page"' : ""}>${t.label}</a>`).join("\n"),
      continue: next
        ? `<a href="${base}${next.directory}index.html"><strong>Next · ${next.label} →</strong><span>${next.description}</span></a>`
        : '<a href="../../examples/index.html"><strong>Try a worked example →</strong></a>',
    };
    pages.push({
      directory: topic.directory,
      title: `${topic.label} · Trulic language guide`,
      description: topic.description,
      render: metadata => renderTemplate("guide.template.html", metadata, fields),
    });
  }
  return pages;
}
