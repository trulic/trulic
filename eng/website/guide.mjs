import assert from "node:assert/strict";
import { marked, Renderer } from "marked";
import { existsSync } from "node:fs";
import { join, posix } from "node:path";
import GithubSlugger from "github-slugger";
import { read, escape, root } from "./docs.mjs";
import { checkGuideModule, checkOfflineGuide, checkedDownload, localBuild, version } from "./verify.mjs";

function topicList(overview) {
  const entries = Array.from(overview.matchAll(/^- `trulic guide (\w+)`: (.+)$/gm), ([, slug, question]) =>
    [slug, question[0].toUpperCase() + question.slice(1)]);
  assert.ok(entries.length, "Missing language guide topics");
  return new Map(entries);
}

const languageTopics = topicList(read("docs/guide/language/README.md"));
export const topics = [
  ["", "How does a shipping threshold work?"],
  ...languageTopics,
].map(([slug, description]) => {
  const file = "docs/guide/language/" + (slug || "README") + ".md";
  checkOfflineGuide(slug, file);
  const label = slug ? read(file).match(/^# (.+?): /)[1] : "Your first rule";
  const command = slug ? "trulic guide " + slug : "trulic guide";
  return { slug, label, file, description, command,
    directory: "guide/" + (slug || "first-rule") + "/" };
});

// The stable site uses the guides from its release tag with the current renderer.
const projectGuides = [
  ["configuration", "Project settings", "Choose which checks run on each build.", "docs/guide/configuration.md"],
  ["complexity", "Cyclomatic complexity", "Count the paths through a rule and set a limit.", "docs/guide/complexity.md"],
  ["json", "JSON documentation", "Read the build result and find the examples for a requirement.", "docs/guide/json.md"],
].filter(([, , , file]) => existsSync(join(root, file)));

const articles = [
  ["setup", "Project setup", "Install the CLI and set up a .NET project, editor and CI build.",
    "docs/guide/getting-started/README.md"],
  ["modeling", "Domain modeling", "Build a domain from types, functions, decisions and events.",
    "docs/guide/modeling.md"],
  ["integration", "Integration", "Validate requests, restore data and call rules from .NET.", "docs/guide/integration/README.md"],
  ["tooling", "Tooling", "Inspect callers, repeat a failure, compare builds or upgrade.", "docs/guide/tooling/README.md"],
  ...projectGuides,
].map(([slug, label, description, file]) => ({ slug, directory: "guide/" + slug + "/", file, label, description }));

const nightly = version.includes("-nightly.");

function guideRenderer() {
  const slugger = new GithubSlugger();
  const renderer = new Renderer();
  renderer.heading = token => {
    const id = slugger.slug(token.text.replaceAll("`", ""));
    return `<h${token.depth} id="${id}">${renderer.parser.parseInline(token.tokens)}</h${token.depth}>`;
  };
  renderer.table = table;
  return renderer;
}

async function articlePage(article, downloads, render, source) {
  const routes = new Map([
    ...[...articles, ...topics].map(page => [page.file, page.directory]),
    ["docs/guide/README.md", "guide/"],
  ]);
  if (!nightly) {
    routes.set("docs/guide/getting-started/first-rule.md", "get-started/");
    routes.set("docs/guide/worked-examples/README.md", "examples/");
  }
  const tokens = marked.lexer(read(article.file));
  const renderer = guideRenderer();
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
      text = downloads.get(article.directory + file);
      label = `<a href="${file}" download>${file} ↓</a>`;
    } else if (token.lang?.startsWith("trulic")) {
      label = "Partial example";
    }
    return `<div class="card fragment"><div class="toolbar">${label || "Example"}</div><pre><code>${escape(text)}</code></pre></div>`;
  };
  const content = marked.parser(tokens, { renderer });
  return {
    ...article, title: article.label + " · Trulic guides",
    body: render("article.template.html", { content }),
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
  const setup = nightly
    ? '<p>Follow the <a href="../setup/index.html#install-a-nightly">nightly setup instructions</a>. Open the new domain project.</p>'
    : localBuild
    ? '<p>Use the <a href="../setup/index.html#build-from-source">local package instructions</a> to create a domain project with this development build.</p>'
    : `<p>Start in an empty directory with the .NET 11 SDK. Skip the first command if you have this CLI version.</p>
      <div data-copy="Copy setup commands">
        <div class="toolbar">Terminal</div>
        <pre><code>dotnet tool install --global Trulic.Cli --version ${escape(version)}
trulic init Shop.Domain
cd Shop.Domain</code></pre>
      </div>`;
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
      ${setup}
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

  const renderer = guideRenderer();
  renderer.code = token => {
    if (token.lang === "trulic emit") {
      const name = moduleName(token.text);
      return moduleCard(name, downloads.get(topic.directory + name + ".trulic"), results.get(name));
    }
    const label = { "trulic ignore": "Partial example", csharp: "C# caller", text: "Diagnostic" }[token.lang];
    assert.ok(label, "Unknown guide example: " + token.lang);
    return `<div class="card fragment"><div class="toolbar">${label}</div><pre><code>${escape(token.text)}</code></pre></div>`;
  };
  renderer.codespan = token => {
    const code = Renderer.prototype.codespan.call(renderer, token);
    if (token.text === "docs/guide/README.md") return `<a href="${base}guide/index.html">${code}</a>`;
    const link = topics.find(t => token.text === t.command) ?? articles.find(a => token.text === a.file);
    if (!link) return code;
    return `<a href="${base}${link.directory}index.html">${code}</a>`;
  };
  return { heading: escape(heading), content: marked.parser(tokens, { renderer }) };
}

export async function guidePages(downloads, render, source) {
  const groups = new Map([
    ["Learn Trulic", []],
    ["Verify Trulic", []],
    ["Integrate Trulic", []],
    ["Reference", [
      ["Language reference", "Look up syntax, behavior and limits.", "language-reference.md"],
      ["Diagnostics", "Find a diagnostic by code.", "diagnostic-codes.md"],
      ["Source coverage", "Interpret the Cobertura report for Trulic source.", "coverage.md"],
      ["Documentation schema", "Check the structure of docs.json.", "spec/doc-artifact.schema.json"],
    ].map(([label, description, file]) => ({ label, description, href: `${source}/docs/${file}` }))],
  ]);
  for (const page of [...topics, ...articles]) {
    let section = "Learn Trulic";
    if (["verification", "failures", "exploration", "mutation", "coverage", "evidence", "complexity", "tooling"].includes(page.slug))
      section = "Verify Trulic";
    if (["host", "integration", "configuration", "json", "documentation"].includes(page.slug))
      section = "Integrate Trulic";
    groups.get(section).push({ ...page, href: `../${page.directory}index.html` });
  }
  const sections = [...groups].map(([label, items]) => `<section id="${label.split(" ")[0].toLowerCase()}">
    <h2>${label}</h2>
    <div class="topic-list">${items.map(t => `<a href="${t.href}">
      <strong>${escape(t.label)}</strong><span>${escape(t.description)}</span><svg aria-hidden="true"><use href="#arrow"/></svg>
    </a>`).join("")}</div>
  </section>`).join("\n");
  const pages = [{
    directory: "guide/",
    title: "Guides · Trulic",
    description: "Learn Trulic with working examples of decisions, state changes, verification and calls from C#.",
    body: render("topics.template.html", {
      groups: sections, offlineCount: languageTopics.size,
      start: nightly
        ? 'Start with the <a class="link" href="setup/index.html#install-a-nightly">nightly build</a> and <a class="link" href="first-rule/index.html">your first rule</a>.'
        : 'Start with <a class="link" href="../get-started/index.html">your first shipping rule</a> or try a <a class="link" href="../examples/index.html">worked example</a>.',
    }),
  }];
  for (const article of articles) pages.push(await articlePage(article, downloads, render, source));
  for (const [index, topic] of topics.entries()) {
    const base = "../../";
    const { heading, content } = await lesson(topic, downloads, base);
    const next = topics[index + 1];
    const fields = {
      heading, content, topic: topic.label,
      availability: `Offline version of this topic · <code>${topic.command}</code>`,
      topics: topics.map(t => `<a href="${base}${t.directory}index.html"${t === topic ? ' aria-current="page"' : ""}>${t.label}</a>`).join("\n"),
      continue: next
        ? `<a href="${base}${next.directory}index.html"><strong>Next · ${next.label} →</strong><span>${next.description}</span></a>`
        : nightly ? '<a href="../index.html"><strong>All guides →</strong></a>'
          : '<a href="../../examples/index.html"><strong>Try a worked example →</strong></a>',
    };
    pages.push({
      directory: topic.directory, file: topic.file,
      title: `${topic.label} · Trulic language guide`,
      description: topic.description,
      body: render("guide.template.html", fields),
    });
  }
  return pages;
}
