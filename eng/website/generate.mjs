import assert from "node:assert/strict";
import { execFileSync } from "node:child_process";
import { cpSync, mkdirSync, rmSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { cases, examplePages, tutorial } from "./examples.mjs";
import { guidePages } from "./guide.mjs";
import { developmentGuide, invitation, publishedNightly, versionBar } from "./editions.mjs";
import { publishedDocs, root, read, escape } from "./docs.mjs";
import { version, localBuild, releaseTag, boundaryRow, checkedDownload, declaration, excerpt, fixed, parcelEvidence, walkthrough } from "./verify.mjs";

const { modules, build, version: artifactVersion } = JSON.parse(read("docs/generated/docs.json"));
assert.equal(build.outcome, "passed");
const find = (items, name) => {
  const match = items.find(item => item.name === name);
  assert.ok(match, "Missing from generated documentation: " + name);
  return match;
};
const parcel = parcelEvidence(find(modules, "Examples.MutationStrengthened"), true);
const orders = find(modules, "Commerce.Orders");
const graph = find(orders.entities, "Order").transitionGraph;
const money = find(orders.types, "Money");
const payment = find(find(modules, "Examples.WeightedSettlement").functions, "Allocate");
const shipping = find(find(modules, "Examples.Core").functions, "ShippingFee");

// Keep the questions beside each excerpt consistent with the checked rules.
assert.deepEqual(graph.startStates, ["Draft"]);
assert.deepEqual(graph.finalStates, ["Shipped", "Cancelled"]);
assert.deepEqual(graph.transitions.map(t => [t.from, t.name, t.to]), [
  ["Draft", "Pay", "Paid"], ["Paid", "Ship", "Shipped"],
  ["Draft", "Cancel", "Cancelled"], ["Paid", "Cancel", "Cancelled"],
]);
assert.equal(graph.transitions[0].checks[0].condition, "amount == Total");
assert.match(graph.transitions[0].checks[0].rejects, /^OrderError\.InvalidPayment /);
assert.ok(graph.never.some(n => n.ever && n.from.includes("Shipped") && n.to === "Draft"));
assert.deepEqual(money.checks.map(c => [c.condition, c.rejects]), [["value >= 0.0", "OrderError.InvalidMoney"]]);
const allocation = payment.verifications[0].assertions[0];
assert.deepEqual(allocation.inputs.map(i => i.value.text), ["10.0", "1.0", "2.0"]);
const shares = Object.fromEntries(allocation.expected.items.map(i => [i.path, i.value.text]));
assert.deepEqual(shares, { First: "3.33", Second: "6.67", ExactFirst: "10.0 / 3.0" });
assert.equal(payment.forallClaims[0].assertions[0].expected.items[0].condition.text, "First + Second == total.Value");
const grid = shipping.rule.rows.map(r => [r.cells[0].text, r.cells[1].text, r.result.text]);
assert.deepEqual(grid, [
  ['"90210"', "_", "15.00"], ['"10001"', ">= 100.00", "0.00"],
  ['"10001"', "_", "8.00"], ["_", "_", "10.00"],
]);

for (const owner of [graph, money, payment, shipping]) {
  assert.deepEqual(owner.verifications.map(v => v.result.kind), ["verified"]);
}
assert.deepEqual(payment.forallClaims.map(c => c.result.kind), ["proven"]);

const eligibility = declaration("Core", "pure ShippingFee(");
const examples = ["MutationUnderConstrained", "MutationStrengthened", "Orders", "WeightedSettlement"];
if (modules.some(module => module.name === "Commerce.Fulfilment")) examples.push("Fulfilment");
const downloadSpecs = [
  ...examples.map(name => {
    const file = name + ".trulic";
    return [file, read("examples/" + file)];
  }),
  // ShippingFee imports two aliases. Include their checks and examples in the standalone module.
  ["Core.trulic", [
    "module Examples.Core",
    excerpt("Shared", "type Money:", "\n\n"),
    excerpt("Shared", "type ZipCode:", "\n\n"),
    eligibility,
  ].join("\n\n") + "\n"],
];
const [{ before, after }, ...checkedDownloads] = await Promise.all([
  walkthrough(),
  ...downloadSpecs.map(async ([file, source]) => [file, await checkedDownload(file, source, cases.filter(c => c.file === file))]),
]);
assert.deepEqual(after.rows, parcel.rows);
const json = JSON.stringify(parcel.fn, null, 2);
const downloads = new Map(checkedDownloads);

const documentation = read("docs/generated/index.html");
const styles = documentation.match(/<style>[\s\S]*?<\/style>/)?.[0];
assert.ok(styles, "Missing documentation stylesheet");
const previews = new Map();

function preview(file, owner, transitions = false, prefix = "") {
  const name = owner.split(".").at(-1);
  const id = "d-" + owner;
  const start = documentation.indexOf(`<div class="decl" id="${id}"`);
  const end = documentation.indexOf("\n</div>", start);
  assert.ok(start >= 0 && end > start, "Missing generated HTML for " + id);
  const declaration = documentation.slice(start, end + "\n</div>".length);
  if (transitions) assert.ok(declaration.includes('<pre class="mermaid">'), "Missing transition diagram");
  const runtime = documentation.indexOf("<script>");
  const controls = documentation.lastIndexOf("\n(function ruleDetails() {");
  const close = documentation.indexOf("\n})();", controls);
  assert.ok(runtime >= 0 && controls > runtime && close > controls, "Missing generated controls");
  const startScript = transitions ? runtime + "<script>".length : controls;
  const script = "<script>" + documentation.slice(startScript, close + 6) + "\n</script>";
  // References outside a declaration need the complete document as their destination.
  let crossLinks = false;
  for (const [, anchor] of declaration.matchAll(/href="#([^"]+)"/g)) {
    assert.ok(documentation.includes(`id="${anchor}"`), "Missing documentation target " + anchor);
    if (!declaration.includes(`id="${anchor}"`)) crossLinks = true;
  }
  const base = crossLinks ? '<base href="docs/index.html" target="_parent">' : "";
  previews.set(file, `<!doctype html>
<html lang="en"><head><meta charset="utf-8"><title>${name} · Generated HTML excerpt</title>
<meta name="robots" content="noindex">
${base}${styles}
</head><body><main>${declaration}</main>${script}</body></html>
`);
  const sandbox = "allow-scripts allow-top-navigation-by-user-activation";
  return `<div class="docs">
              <a class="toolbar" href="${prefix}docs/index.html#${id}"><svg aria-hidden="true"><use href="#book"/></svg>Generated HTML excerpt <svg aria-hidden="true"><use href="#external"/></svg></a>
              <iframe title="${name} from the generated HTML documentation" src="${prefix}${file}" sandbox="${sandbox}" loading="lazy"></iframe>
            </div>`;
}

preview("parcel.html", "Examples.MutationStrengthened.ParcelFee");

const slug = process.env.GITHUB_REPOSITORY || "trulic/trulic";
const repo = "https://github.com/" + slug;
const tag = "v" + version;
const ref = releaseTag ?? execFileSync("git", ["rev-parse", "HEAD"], { cwd: root, encoding: "utf8" }).trim();
const run = process.env.GITHUB_RUN_ID;
const [major, minor] = artifactVersion.split(".").map(Number);
const fields = {
  disclosure: major > 0 || minor >= 71
    ? `<p><strong>Source listings and links are opt-in.</strong> The default guide still shows formulas, checks and examples. We opted in for this demo. To include eligible declarations in your HTML, run <code>trulic compile --docs-source embedded</code>.</p>
          <p>Use <code>@Secret</code> or a tag with <code>redacts</code> on a function to hide its implementation. On a parameter or result, the tag protects values. Public examples and prose can still reveal a rule. <a class="link" href="${escape(repo + "/blob/" + ref)}/docs/language-reference.md#96-generated-documentation-governance-406">Read the disclosure rules</a>.</p>`
    : `<p><strong>Trulic ${escape(tag)} can include source listings and links by default.</strong> Review the guide before you share it. In the <a class="link" href="#previews">v0.5 development build</a>, source listings and links are opt-in. Formulas, checks and examples remain visible.</p>`,
  install: localBuild ? 'Use the <a class="link" href="guide/setup/index.html#build-from-source">local package instructions</a> for this development build.' : "Install the Trulic CLI from NuGet.",
  packageVersion: localBuild ? "" : escape(version),
  version: tag, cli: escape(version), tree: escape(repo + "/tree/" + ref), source: escape(repo + "/blob/" + ref),
  raw: escape(`https://raw.githubusercontent.com/${slug}/${ref}`),
  runLink: run ? `<a href="${escape(repo + "/actions/runs/" + run)}">View verification run</a>` : "",
  sample: escape(before.code), correctedSample: escape(after.code), fixed: escape(fixed), json: escape(json),
  checks: escape(before.passes), coverage: escape(before.measured),
  diagnostic: escape(before.diagnostic.code), message: escape(before.diagnostic.message),
  failure: escape(before.verdict), success: escape(after.verdict), corrected: escape(after.passes),
  boundaryRow: escape(boundaryRow),
  integrationDocs: preview("amount-due.html", "Commerce.Orders.AmountDue"),
};

function fill(template, values) {
  return read("website/" + template).replace(/{{(\w+)}}/g, (_, key) => {
    assert.ok(Object.hasOwn(values, key), "Unknown website field: " + key);
    return values[key];
  });
}

const stableSections = [
  ["get-started/", "Get started"],
  ["guide/", "Guides"],
  ["examples/", "Examples"],
  ["docs/", "Living docs"],
];
const nightlySections = [
  ["next/guide/setup/index.html#install-a-nightly", "Get started"],
  ["next/guide/", "Guides"],
  ["examples/", "Stable examples"],
  ["docs/", "Stable docs"],
];

const guideDownloads = new Map();
const guides = await guidePages(guideDownloads, (template, values) => fill(template, { ...values, version: tag }), fields.source);
const development = localBuild ? developmentGuide(version, ref, guides, guideDownloads) : undefined;
const nightly = publishedNightly(process.env.TRULIC_NIGHTLY_GUIDES, version);
const highlights = invitation(nightly ?? development, nightly ? "next/" : "", fill);

function renderPage({ directory, tags }, content) {
  const base = "../".repeat(directory.split("/").length - 1);
  const next = directory.startsWith("next/");
  const guideBase = next ? base + "next/" : base;
  const sections = next ? nightlySections : stableSections;
  const navigation = sections.map(([path, label]) => {
    const current = path === directory ? ' aria-current="page"' : directory.startsWith(path) ? ' aria-current="location"' : "";
    const href = path.endsWith("/") ? path + "index.html" : path;
    return `<a href="${base}${href}"${current}>${label}</a>`;
  }).join("\n        ");
  const header = fill("header.template.html", {
    navigation, home: base ? base + "index.html" : "#top", skipTarget: base ? "content" : "walkthrough",
  });
  const values = { ...fields, base, guideBase, metadata: tags, header,
    source: next ? escape(repo + "/blob/" + nightly.ref) : fields.source,
    versions: versionBar(directory, base, { version, pages: guides }, nightly),
  };
  const body = content(values);
  return base ? fill("page.template.html", { ...values, body }) : body;
}

function renderTemplate(template, context, extra = {}) {
  return renderPage(context, values => fill(template, { ...values, ...extra }));
}

const worked = examplePages(downloads, preview, renderTemplate);
guideDownloads.set("get-started/MutationUnderConstrained.trulic", before.code);
guideDownloads.set("get-started/MutationStrengthened.trulic", after.code);
for (const [file, contents] of nightly?.downloads ?? []) guideDownloads.set("next/" + file, contents);
const origin = "https://trulic.io/";
const pages = [
  ...guides,
  ...(nightly?.pages ?? []).map(page => ({
    ...page, directory: "next/" + page.directory, title: page.title + " · Nightly v" + nightly.version,
  })),
  ...worked.pages,
  {
    directory: "",
    title: "Trulic — Verify business rules for .NET",
    description: "Write business rules in Trulic. Check state transitions, prove claims and find gaps in your tests. Generate C# and documentation from the same rules.",
    socialTitle: "Trulic — Business rules you can trust.",
    socialDescription: "An open-source specification language for .NET that finds gaps in your tests, proves claims and generates C# and documentation.",
    render: metadata => renderTemplate("index.template.html", metadata, { ...highlights, exampleCards: worked.cards }),
  },
  {
    directory: "get-started/",
    title: "Check your first shipping rule · Trulic",
    description: "Install Trulic, check a parcel fee and fix a missed case at exactly 20 kg. Compare the output before and after the fix.",
    render: metadata => renderTemplate("start.template.html", metadata, { tutorial: tutorial(fields) }),
  },
  {
    directory: "examples/",
    title: `Example modules · Trulic ${tag}`,
    description: "Download Trulic examples for parcel fees, order states, payment allocation and shipping eligibility. See how one boundary case catches a missed rule change.",
    render: metadata => renderTemplate("examples.template.html", metadata, { examples: worked.links }),
  },
  {
    directory: "docs/",
    title: "Living documentation for Trulic examples",
    description: "Explore the rules, state diagrams and verification results that Trulic generates from the example modules.",
    render: ({ tags }) => publishedDocs(documentation, fields.source).replace(/<title>[^<]*<\/title>/, () => tags),
  },
];

function metadata({ directory, title, description, socialTitle = title, socialDescription = description }) {
  const url = origin + directory;
  const data = {
    "@context": "https://schema.org",
    "@type": directory ? "WebPage" : "WebSite",
    name: directory ? title : "Trulic",
    url, description,
  };
  return `<title>${escape(title)}</title>${directory.startsWith("next/") ? '\n  <meta name="robots" content="noindex">' : ""}
  <meta name="description" content="${escape(description)}">
  <link rel="canonical" href="${url}">
  <meta property="og:type" content="website">
  <meta property="og:site_name" content="Trulic">
  <meta property="og:url" content="${url}">
  <meta property="og:title" content="${escape(socialTitle)}">
  <meta property="og:description" content="${escape(socialDescription)}">
  <meta property="og:image" content="${origin}assets/social.png">
  <meta property="og:image:type" content="image/png">
  <meta property="og:image:width" content="1200">
  <meta property="og:image:height" content="630">
  <meta property="og:image:alt" content="Trulic — Business rules you can trust. A purple and green gate stands on a floating island.">
  <meta name="twitter:card" content="summary_large_image">
  <script type="application/ld+json">${JSON.stringify(data).replaceAll("<", "\\u003c")}</script>`;
}

// The workspace skips bin, so the downloads cannot become source files on the next build.
const site = join(root, "bin/site");
rmSync(site, { recursive: true, force: true });
mkdirSync(join(site, "examples"), { recursive: true });
for (const path of ["assets", "style.css", "pages.css", "page.js", "home.js"]) {
  cpSync(join(root, "website", path), join(site, path), { recursive: true });
}
cpSync(join(root, "docs/generated/docs.json"), join(site, "docs/docs.json"));
for (const page of pages) {
  const tags = metadata(page);
  const context = { directory: page.directory, tags };
  const html = page.render ? page.render(context) : renderPage(context, () => page.body);
  const head = html.slice(0, html.indexOf("</head>"));
  assert.ok(head.includes(tags), "Missing metadata for /" + page.directory);
  mkdirSync(join(site, page.directory), { recursive: true });
  writeFileSync(join(site, page.directory, "index.html"), html);
}
writeFileSync(join(site, "robots.txt"), `User-agent: *
Allow: /
Sitemap: ${origin}sitemap.xml
`);
writeFileSync(join(site, "sitemap.xml"), `<?xml version="1.0" encoding="UTF-8"?>
<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">
${pages.filter(page => !page.directory.startsWith("next/")).map(page => `  <url><loc>${origin}${page.directory}</loc></url>`).join("\n")}
</urlset>
`);
for (const [file, { source }] of downloads) writeFileSync(join(site, "examples", file), source);
for (const [file, source] of guideDownloads) writeFileSync(join(site, file), source);
for (const [file, contents] of previews) writeFileSync(join(site, file), contents);
writeFileSync(join(site, "version.txt"), tag + "\n");
if (development) writeFileSync(join(root, "bin/nightly-guides.json"), JSON.stringify(development));
console.log("Generated %s with Trulic %s", site, tag);
