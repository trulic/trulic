import assert from "node:assert/strict";
import { marked } from "marked";
import { escape, read } from "./docs.mjs";
import { topics } from "./guide.mjs";
import { excerpt, declaration, localBuild } from "./verify.mjs";

export const cases = [
  {
    slug: "eligibility", file: "Core.trulic", label: "Decision tables", topic: "decisions",
    snippet: () => declaration("Core", "pure ShippingFee("),
    owner: "Examples.Core.ShippingFee",
    row: 3,
  },
  {
    slug: "orders", file: "Orders.trulic", label: "Order states", topic: "transitions",
    snippet: () => (excerpt("Orders", "  transitions on Status", "\n  }") + "\n  }").replace(/^  /gm, ""),
    owner: "Commerce.Orders.Order", diagram: true,
    row: 2,
  },
  {
    slug: "allocation", file: "WeightedSettlement.trulic", label: "Payment allocation", topic: "verification",
    snippet: () => declaration("WeightedSettlement", "pure Allocate("),
    owner: "Examples.WeightedSettlement.Allocate",
    row: 2,
  },
  {
    slug: "validation", file: "Orders.trulic", label: "Valid values", topic: "types",
    snippet: () => excerpt("Orders", "type Money:", "\nunion OrderStatus") + "\n\n" + declaration("Orders", "pure AmountDue("),
    owner: "Commerce.Orders.Money",
    diagnostic: "TRULIC3020",
  },
  {
    slug: "fulfilment", file: "Fulfilment.trulic", label: "Events", topic: "transitions",
    snippet: () => declaration("Fulfilment", "entity Payment {") + "\n\n" + declaration("Fulfilment", "entity Order {"),
    owner: "Commerce.Fulfilment.Payment", diagram: true,
    row: 1,
  },
].map(c => {
  const tokens = marked.lexer(read(`docs/guide/worked-examples/${c.slug}.md`)).filter(t => t.type !== "space");
  const [title, intro] = tokens;
  const experiment = tokens.findIndex(t => t.type === "heading" && t.depth === 2);
  const edit = tokens.findIndex(t => t.type === "code" && t.lang === "diff");
  const change = tokens[edit].text.match(/^- (.+)\n\+ (.+)$/);
  assert.ok(change && experiment > 1 && edit > experiment, "Expected one changed line in " + c.slug);
  const instructions = marked.parser(tokens.slice(2, experiment))
    .replace("../getting-started/first-rule.md", "../../get-started/index.html#setup")
    .replace(/href="[^"]+\.trulic"/, `href="../${c.file}" download`);
  return {
    ...c, question: title.text, description: intro.text, instructions,
    challenge: tokens[experiment].text, reason: marked.parser(tokens.slice(experiment + 1, edit)),
    original: change[1], changed: change[2], explanation: marked.parser(tokens.slice(edit + 2)).replace("../modeling.md#", "../../guide/modeling/index.html#"),
  };
});

export function examplePages(downloads, preview, renderTemplate) {
  const available = cases.filter(c => downloads.has(c.file));
  const links = available.map(c => `<article class="card">
    <p class="eyebrow">${c.label}</p>
    <h2><a href="${c.slug}/index.html">${c.question} →</a></h2>
    <p>${c.description}</p>
    <a class="link" href="${c.file}" download>Download ${c.file} ↓</a>
  </article>`).join("\n");
  const cards = available.slice(0, 3).map(c => `<a class="card" href="examples/${c.slug}/index.html">
    <span class="eyebrow">${c.label}</span><strong>${c.question} →</strong><span>${c.description}</span>
  </a>`).join("\n");
  const pages = available.map(c => {
    const { source, failures } = downloads.get(c.file);
    const topic = topics.find(t => t.slug === c.topic);
    const fields = {
      ...c, ...failures.get(c.slug), original: escape(c.original), changed: escape(c.changed),
      topicLabel: topic.label, topicDescription: topic.description,
      snippet: escape(c.snippet()), moduleSource: escape(source),
      preview: preview(c.slug + ".html", c.owner, c.diagram, "../../"),
    };
    return {
      directory: `examples/${c.slug}/`, title: c.question + " · Trulic examples", description: c.description,
      render: metadata => renderTemplate("example.template.html", metadata, fields),
    };
  });
  return { pages, links, cards };
}

export function tutorial(fields) {
  const tokens = marked.lexer(read("docs/guide/getting-started/first-rule.md"));
  if (localBuild) {
    const setup = tokens.findIndex(t => t.type === "code" && t.lang === "sh");
    const start = tokens.findIndex(t => t.type === "heading" && t.depth === 2);
    assert.ok(start >= 0 && setup > start);
    tokens.splice(start + 1, setup - start, ...marked.lexer(
      "Use the [local package instructions](../guide/setup/index.html#build-from-source) for this development build. Return here in the `Shipping.Domain` folder with the local CLI on your PATH."));
  }
  const blocks = new Map([
    ["MutationUnderConstrained.trulic", [fields.sample, "initial"]],
    ["MutationStrengthened.trulic", [fields.correctedSample, "corrected"]],
  ]);
  const output = text => `<div class="card"><div class="toolbar">Compiler output · Excerpt</div>
    <pre><code>${text}</code></pre></div>`;
  return tokens.map(token => {
    if (token.type === "code") {
      const prompt = token.lang === "text";
      const code = escape(token.text).replace("install --global Trulic.Cli", "install --global Trulic.Cli --version " + fields.cli);
      return `<div class="card" data-copy="Copy ${prompt ? "agent prompt" : "command"}">
        <div class="toolbar">${prompt ? "Agent prompt" : "Terminal"}</div>
        <pre${prompt ? ' class="prompt"' : ""}><code>${code}</code></pre></div>`;
    }
    const html = marked.parser([token]);
    for (const [file, [source, stage]] of blocks) {
      if (!token.raw.includes("/examples/" + file)) continue;
      const corrected = stage === "corrected";
      return html.replace("../../../examples/", "./") +
        `<div class="card source" data-copy="Copy ${stage} module"${corrected ? " data-corrected" : ""}>
          <div class="toolbar">Sample.trulic</div><pre><code>${source}</code></pre></div>` +
        (corrected ? output(fields.corrected + "\n" + fields.success) : "");
    }
    if (token.raw.includes(fields.diagnostic)) {
      return output([fields.checks, "", fields.diagnostic, fields.message, fields.failure].join("\n")) + html;
    }
    return html.replace(`<code>${fields.boundaryRow}</code>`, `<code id="boundary-row">${fields.boundaryRow}</code>`);
  }).join("\n");
}
