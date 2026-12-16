import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { chromium } from "playwright";

const pageUrl = new URL("../../artifacts/site/index.html", import.meta.url);
const read = path => readFileSync(new URL(path, pageUrl), "utf8").replaceAll("\r\n", "\n");
const example = name => read("../../examples/" + name + ".trulic");
const documentation = read("../../docs/generated/index.html");
const modules = JSON.parse(read("docs/docs.json")).modules;
const docs = name => modules.find(m => m.name === name);
const parcel = docs("Examples.MutationStrengthened").functions.find(f => f.name === "ParcelFee");
function parcelRule(name) {
  const source = example(name);
  return source.slice(source.indexOf("pure ParcelFee")).trimEnd();
}

function sampleModule(name) {
  const rule = parcelRule(name).replace(/^ +/gm, spaces => spaces.repeat(2));
  return "module Shipping.Parcels\n\n" + rule + "\n";
}

async function openPage(t, width, colorScheme) {
  const browser = await chromium.launch();
  const page = await browser.newPage({ viewport: { width, height: 900 }, colorScheme, reducedMotion: "reduce" });
  page.setDefaultTimeout(5000);
  const errors = [];
  page.on("pageerror", error => errors.push(error.message));
  page.on("requestfailed", request => errors.push(request.url()));
  t.after(async () => {
    await browser.close();
    assert.deepEqual(errors, []);
  });
  await page.goto(pageUrl.href);
  await page.evaluate(() => {
    Object.defineProperty(navigator, "clipboard", { value: { writeText(text) { window.copied = text; } } });
    return document.fonts.ready;
  });
  return page;
}

async function copy(page, scope, index = 0, name = "Copy code") {
  await page.evaluate(() => { delete window.copied; });
  await scope.getByRole("button", { name }).nth(index).click();
  return page.evaluate(() => window.copied);
}

async function checkPreview(page, scope, id, transitions = false) {
  const iframe = scope.locator("iframe");
  await iframe.scrollIntoViewIfNeeded();
  const preview = scope.frameLocator("iframe");
  const path = await iframe.getAttribute("src");
  const excerpt = read(path);
  if (transitions) {
    const script = excerpt.match(/<script>([\s\S]+)<\/script>/)?.[1];
    assert.ok(script?.includes("mermaid.initialize(") && documentation.includes(script));
  }
  const { expected, actual } = await page.evaluate(({ documentation, excerpt, id, transitions }) => {
    const parse = html => new DOMParser().parseFromString(html, "text/html");
    const doc = parse(documentation);
    const original = doc.getElementById(id);
    const fragment = parse(excerpt);
    if (transitions) {
      const first = original.querySelector(".mermaid").previousElementSibling;
      while (first.previousElementSibling) first.previousElementSibling.remove();
    }
    const elements = (document, declaration) => [document.querySelector("style").textContent, declaration.innerHTML.trim()];
    return { expected: elements(doc, original), actual: elements(fragment, fragment.querySelector(".decl")) };
  }, { documentation, excerpt, id, transitions });
  assert.deepEqual(actual, expected);
  assert.equal(await preview.locator(".decl").getAttribute("id"), id);
  if (transitions) {
    const graph = preview.locator(".mermaid svg");
    await graph.waitFor({ state: "visible" });
    assert.ok(await graph.evaluate(svg => svg.getBoundingClientRect().width > 100 && !svg.querySelector('[transform*="NaN"]')));
    assert.deepEqual(await graph.locator(".nodeLabel").allTextContents(), ["Draft", "Paid", "Shipped", "Cancelled", ""]);
  } else {
    assert.equal(await preview.locator(".decl").evaluate(el => el.innerHTML.trim()), expected[1]);
  }
  return preview;
}

for (const [width, scheme] of [[390, "dark"], [1280, "light"]]) {
  test("Review a shipping change at " + width + "px", async t => {
    const page = await openPage(t, width, scheme);
    const theme = () => page.evaluate(() => getComputedStyle(document.documentElement).colorScheme);
    assert.equal(await theme(), scheme);
    const other = scheme === "light" ? "dark" : "light";
    await page.getByLabel("Color theme").selectOption(other);
    assert.equal(await theme(), other);
    await page.getByLabel("Color theme").selectOption("system");
    assert.equal(await theme(), scheme);

    if (width === 390) await page.getByRole("button", { name: "Navigation" }).click();
    await page.getByRole("link", { name: "Walkthrough", exact: true }).click();
    const walk = page.locator("#walkthrough");
    assert.equal(await copy(page, walk), sampleModule("MutationUnderConstrained"));
    const [mutation] = docs("Examples.MutationStrengthened").outcomeOwners[0].evidence.variants;
    assert.equal(mutation.edit, "> -> >=");
    assert.equal(mutation.verdict, "DistinguishedByRowFailure");
    for (const [action, step] of [
      ["See test results", "tests"], ["See coverage", "coverage"], ["See the mutation", "mutation"],
      ["Back", "coverage"], ["See the mutation", "mutation"], ["See the 20 kg fix", "fix"],
    ]) {
      await walk.getByRole("button", { name: action }).click();
      assert.equal(await walk.getByRole("tabpanel").getAttribute("id"), step);
      const output = await walk.getByRole("tabpanel").locator("pre").textContent();
      if (step === "tests" || step === "fix") {
        const expected = [1, 2];
        if (step === "fix") expected.push(3);
        const lines = expected.map(i => `  PASS domain/Sample.trulic(${i + 4},9) ParcelFee_Bulk_and_standard_rates_Case${i}`);
        if (step === "fix") lines.push("Build passed.");
        assert.deepEqual(output.replaceAll("\\", "/").split("\n"), lines);
      } else if (step === "coverage") {
        assert.equal(output, '<line number="9" hits="2" branch="true" condition-coverage="100% (2/2)" />');
      } else if (step === "mutation") {
        assert.match(output, /^TRULIC3017\nIndistinguishable mutation variant of 'Shipping.Parcels.ParcelFee'/);
        assert.ok(output.includes("weightKg = 20") && output.includes("(20) == 5"));
        assert.equal(await walk.locator("#mutation strong").innerText(), "Build failed.");
      }
      assert.equal(await page.evaluate(() => document.documentElement.scrollWidth), width);
    }
    const fixed = parcelRule("MutationStrengthened");
    assert.equal(await copy(page, walk), sampleModule("MutationStrengthened"));
    await walk.getByRole("link", { name: "See the generated HTML" }).click();
    const reader = page.locator("#living");
    const id = "d-Examples.MutationStrengthened.ParcelFee";
    const preview = await checkPreview(page, reader, id);
    const row = preview.getByRole("link", { name: /row 2$/ });
    await row.click();
    assert.equal(await preview.locator(":target").evaluate(el => el.parentElement.innerText), "20 == 5");
    assert.equal(await reader.getByRole("link", { name: "Open full HTML" }).getAttribute("href"), "docs/index.html#" + id);
    await reader.getByRole("tab", { name: "Source" }).click();
    assert.equal(await copy(page, reader), fixed);
    await reader.getByRole("tab", { name: "JSON" }).click();
    assert.deepEqual(JSON.parse(await copy(page, reader)), parcel);
    await walk.getByRole("button", { name: "Start over" }).click();
    assert.equal(await copy(page, walk), sampleModule("MutationUnderConstrained"));
    assert.equal(await reader.getByRole("tabpanel").getAttribute("id"), "json-preview");
  });

  test("Examples and evidence at " + width + "px", async t => {
    const page = await openPage(t, width, scheme);
    const gallery = page.locator("#examples");
    const panel = gallery.getByRole("tabpanel");
    const cases = [
      ["Shipping", "MutationStrengthened", parcel],
      ["Order states", "Orders", docs("Commerce.Orders").entities.find(e => e.name === "Order")],
      ["Payments", "WeightedSettlement", docs("Examples.WeightedSettlement").functions.find(f => f.name === "Allocate")],
      ["Eligibility", "Core", docs("Examples.Core").functions.find(f => f.name === "ShippingFee")],
      ["Validation", "Orders", docs("Commerce.Orders").types.find(t => t.name === "Money")],
    ];
    assert.equal(await gallery.getByRole("tab").count(), cases.length);
    for (const [name, file, declaration] of cases) {
      await gallery.getByRole("tab", { name }).click();
      assert.equal(await panel.count(), 1);
      const excerpt = await copy(page, panel);
      const lines = excerpt.split("\n").map(line => line && name === "Order states" ? "  " + line : line);
      const source = example(file).split("\n");
      const start = source.indexOf(lines[0]);
      assert.notEqual(start, -1);
      assert.deepEqual(lines, source.slice(start, start + lines.length));
      const moduleName = await panel.getAttribute("data-module");
      const sourceLink = panel.getByRole("link", { name: "Full module" });
      assert.equal(read(await sourceLink.getAttribute("href")), example(file));
      const docsLink = panel.getByRole("link", { name: "Open generated HTML" });
      const anchor = "d-" + moduleName + "." + declaration.name;
      assert.equal(await docsLink.getAttribute("href"), "docs/index.html#" + anchor);
      assert.equal(await panel.locator(".docs .toolbar").getAttribute("href"), "docs/index.html#" + anchor);
      await checkPreview(page, panel, anchor, name === "Order states");
      assert.equal(await page.evaluate(() => document.documentElement.scrollWidth), width);
    }
    await gallery.getByRole("tab", { name: "Validation" }).press("ArrowRight");
    assert.equal(await panel.getAttribute("id"), "shipping");
    await checkPreview(page, page.locator("#integration"), "d-Commerce.Orders.AmountDue");
  });
}

test("Manual setup starts with the same two examples as the walkthrough", async t => {
  const page = await openPage(t, 390, "dark");
  const setup = page.locator("#start");
  await setup.getByText("Show setup steps").click();
  assert.equal(await copy(page, setup, 1), sampleModule("MutationUnderConstrained"));
  await setup.getByText("Show agent prompt").click();
  assert.equal(await copy(page, setup, 0, "Copy prompt"), await setup.locator(".prompt").innerText());
  assert.equal(await page.evaluate(() => document.documentElement.scrollWidth), 390);
});

test("The release links lead to the verified modules and documentation", async t => {
  const page = await openPage(t, 390, "dark");
  assert.equal(read("docs/index.html"), documentation);
  const tag = read("version.txt").trim();
  assert.equal(await page.locator(".release span").innerText(), tag);
  assert.equal(await page.getByText("Verified with Trulic " + tag, { exact: true }).count(), 1);
  if (process.env.GITHUB_RUN_ID) {
    const run = await page.getByRole("link", { name: "View verification run" }).getAttribute("href");
    assert.equal(run, `https://github.com/${process.env.GITHUB_REPOSITORY}/actions/runs/${process.env.GITHUB_RUN_ID}`);
  }
  if (process.env.GITHUB_REF_TYPE === "tag") {
    assert.equal(tag, process.env.GITHUB_REF_NAME);
    for (const setup of await page.locator("#start details").all()) {
      assert.ok((await setup.textContent()).includes("git clone --branch " + tag + " "));
    }
    for (const link of await page.locator('a[href*="/blob/"]').all()) {
      assert.ok((await link.getAttribute("href")).includes("/blob/" + tag + "/"));
    }
  }
  await page.getByRole("link", { name: "View source", exact: true }).click();
  assert.equal(page.url(), new URL("examples/index.html", pageUrl).href);
  assert.equal(await page.evaluate(() => document.documentElement.scrollWidth), 390);
  const links = await page.locator("a[download]").all();
  assert.equal(links.length, 6);
  for (const link of links) {
    const path = await link.getAttribute("href");
    const file = new URL(path, page.url());
    const expected = path.endsWith(".json") ? read("../../docs/generated/docs.json") : read("../../examples/" + path);
    assert.equal(readFileSync(file, "utf8").replaceAll("\r\n", "\n"), expected);
  }
  await page.getByRole("link", { name: "Living documentation" }).click();
  assert.equal(await page.title(), "Documentation");
  assert.equal(await page.locator('[id="d-Examples.MutationStrengthened.ParcelFee"]').count(), 1);
});
