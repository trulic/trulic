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
    assert.equal(await copy(page, walk), parcelRule("MutationUnderConstrained"));
    const [mutation] = docs("Examples.MutationStrengthened").outcomeOwners[0].evidence.variants;
    assert.equal(mutation.edit, "> -> >=");
    assert.equal(mutation.verdict, "DistinguishedByRowFailure");
    for (const [action, step] of [
      ["Run examples", "tests"], ["Check coverage", "coverage"], ["Try a mutation", "mutation"],
      ["Back", "coverage"], ["Try a mutation", "mutation"], ["Add the 20 kg case", "fix"],
    ]) {
      await walk.getByRole("button", { name: action }).click();
      assert.equal(await walk.getByRole("tabpanel").getAttribute("id"), step);
      if (step === "tests") {
        assert.deepEqual(await walk.getByRole("cell").allTextContents(), [
          "10 kg", "$5", "$5", "Verified", "30 kg", "$12", "$12", "Verified",
        ]);
      } else if (step === "coverage") {
        assert.deepEqual(await walk.locator(".coverage span").allTextContents(), ["2 of 2 outcomes", "100%"]);
      } else if (step === "mutation") {
        assert.deepEqual(await walk.locator(".diff code").allTextContents(), ["20 > 20 → $5", "20 >= 20 → $12"]);
        assert.equal(await walk.locator(".failure").innerText(), "Build failed · TRULIC3017");
      }
      assert.equal(await page.evaluate(() => document.documentElement.scrollWidth), width);
    }
    const fixed = parcelRule("MutationStrengthened");
    assert.equal(await copy(page, walk), fixed);
    await walk.getByRole("link", { name: "See the generated HTML" }).click();
    const reader = page.locator("#living");
    const preview = reader.frameLocator("iframe");
    const id = "d-Examples.MutationStrengthened.ParcelFee";
    const original = await page.evaluate(({ documentation, id }) => {
      const doc = new DOMParser().parseFromString(documentation, "text/html");
      return { markup: doc.getElementById(id).outerHTML, style: doc.querySelector("style").textContent };
    }, { documentation, id });
    assert.equal(await preview.locator(".decl").evaluate(el => el.outerHTML), original.markup);
    assert.equal(await preview.locator("style").textContent(), original.style);
    const row = preview.getByRole("link", { name: /row 2$/ });
    await row.click();
    assert.equal(await preview.locator(":target").evaluate(el => el.parentElement.innerText), "20 == 5");
    assert.equal(await reader.getByRole("link", { name: "Open full HTML" }).getAttribute("href"), "docs/index.html#" + id);
    await reader.getByRole("tab", { name: "Source" }).click();
    assert.equal(await copy(page, reader), fixed);
    await reader.getByRole("tab", { name: "JSON" }).click();
    assert.deepEqual(JSON.parse(await copy(page, reader)), parcel);
    await walk.getByRole("button", { name: "Start over" }).click();
    assert.equal(await copy(page, walk), parcelRule("MutationUnderConstrained"));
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
      assert.equal(await panel.getByRole("heading", { level: 3 }).innerText(), declaration.name);
      const owner = declaration.transitionGraph ?? declaration;
      const claims = [...owner.verifications ?? [], ...owner.forallClaims ?? []];
      const badges = await panel.locator("h4 span").allTextContents();
      assert.deepEqual(badges.map(s => s.toLowerCase()), claims.map(c => c.result.kind));
      const excerpt = await copy(page, panel);
      const lines = excerpt.split("\n").map(line => line && name === "Order states" ? "  " + line : line);
      const source = example(file).split("\n");
      const start = source.indexOf(lines[0]);
      assert.notEqual(start, -1);
      assert.deepEqual(lines, source.slice(start, start + lines.length));
      const moduleName = await panel.getAttribute("data-module");
      const sourceLink = panel.getByRole("link", { name: "Full module" });
      assert.equal(read(await sourceLink.getAttribute("href")), example(file));
      assert.equal(await panel.locator(".docs .toolbar").innerText(), "Example summary");
      const docsLink = panel.getByRole("link", { name: "Open generated HTML" });
      const anchor = "d-" + moduleName + "." + declaration.name;
      assert.equal(await docsLink.getAttribute("href"), "docs/index.html#" + anchor);
      assert.ok(documentation.includes('id="' + anchor + '"'));
      assert.equal(await page.evaluate(() => document.documentElement.scrollWidth), width);
    }
    await gallery.getByRole("tab", { name: "Validation" }).press("ArrowRight");
    assert.equal(await panel.getByRole("heading", { level: 3 }).innerText(), parcel.name);
  });
}

test("Manual setup starts with the same two examples as the walkthrough", async t => {
  const page = await openPage(t, 390, "dark");
  const setup = page.locator("#start");
  await setup.getByText("Show setup steps").click();
  const rule = parcelRule("MutationUnderConstrained").replace(/^ +/gm, spaces => spaces.repeat(2));
  assert.equal(await copy(page, setup, 1), "module Shipping.Parcels\n\n" + rule + "\n");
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
