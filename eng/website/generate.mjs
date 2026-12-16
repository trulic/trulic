import assert from "node:assert/strict";
import { execFileSync } from "node:child_process";
import { cpSync, mkdirSync, rmSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { root, read, version, excerpt, initial, fixed, sample, parcelEvidence, walkthrough } from "./verify.mjs";

const { modules, build } = JSON.parse(read("docs/generated/docs.json"));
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

// The diagram and policy summaries describe these specific decisions.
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

const { before, after } = walkthrough();
assert.deepEqual(after.rows, parcel.rows);
const { rule } = parcel.fn;
const json = JSON.stringify(parcel.fn, null, 2);

// Keep the compiler's markup and stylesheet isolated from the landing page.
const documentation = read("docs/generated/index.html");
const styles = documentation.match(/<style>[\s\S]*?<\/style>/)?.[0];
const declaration = documentation.match(/<div class="decl" id="d-Examples\.MutationStrengthened\.ParcelFee"[^>]*>[\s\S]*?\n<\/div>/)?.[0];
assert.ok(styles && declaration, "Missing ParcelFee HTML or stylesheet in the generated documentation");
const preview = `<!doctype html>
<html lang="en"><head><meta charset="utf-8"><title>ParcelFee · Generated HTML excerpt</title>
${styles}
</head><body><main>${declaration}</main></body></html>
`;

function escape(value) {
  return String(value).replaceAll("&", "&amp;").replaceAll("<", "&lt;").replaceAll(">", "&gt;").replaceAll('"', "&quot;");
}
function badge(claims, expected = "verified") {
  assert.deepEqual(claims.map(c => c.result.kind), [expected]);
  const status = claims[0].result.kind;
  return `<span class="${status}">${status[0].toUpperCase() + status.slice(1)}</span>`;
}
const row = (...cells) => "<tr>" + cells.map(c => "<td>" + c + "</td>").join("") + "</tr>";
const weight = kg => kg + " kg";
const price = amount => Number(amount) === 0 ? "Free" : "$" + Number(amount);
const threshold = before.variant.comparedInput[0].display;
const diff = before.variant.edit.split(" -> ").map((op, index) => {
  const fee = index === 0 ? rule.else.text : rule.then.text;
  return `<code>${threshold} ${escape(op)} ${threshold} → ${price(fee)}</code>`;
});
const checks = before.rows.map(({ kg, expected, actual }) =>
  row(weight(kg), price(expected), price(actual), badge(before.fn.verifications)));
const values = money.verifications[0].assertions.map(a => {
  const result = a.expected.value.text;
  return row(escape(a.inputs[0].value.text), escape(a.expected.kind === "rejects" ? "Rejects " + result.split(".").at(-1) : result));
});
const repo = "https://github.com/" + (process.env.GITHUB_REPOSITORY || "trulic/trulic");
const tag = "v" + version;
const release = process.env.GITHUB_REF_TYPE === "tag";
const ref = release ? tag : execFileSync("git", ["rev-parse", "HEAD"], { cwd: root, encoding: "utf8" }).trim();
const clone = release ? `git clone --branch ${tag} ${repo}.git` : `git clone ${repo}.git\ngit -C trulic checkout ${ref}`;
const run = process.env.GITHUB_RUN_ID;
const fields = {
  version: tag, tree: escape(repo + "/tree/" + ref), clone: escape(clone), source: escape(repo + "/blob/" + ref),
  runLink: run ? `<a href="${escape(repo + "/actions/runs/" + run)}">View verification run</a>` : "",
  initial: escape(initial), fixed: escape(fixed), sample: escape(sample), json: escape(json),
  order: escape(excerpt("Orders", "  transitions on Status", '    verify "lifecycle"').replace(/^  /gm, "")),
  payment: escape(excerpt("WeightedSettlement", '  verify "conservation"', "\n}") + "\n}"),
  eligibility: escape(excerpt("Core", "pure ShippingFee(", "\n}") + "\n}"),
  validation: escape(excerpt("Orders", "type Money:", "\ntype Rate:")),
  checks: checks.join(""), difference: diff.join(""),
  coverage: before.covered + " of " + before.total, percent: 100 * before.covered / before.total,
  diagnostic: before.diagnostic, suggestion: escape(before.variant.row), count: after.rows.length,
  shippingBadge: badge(parcel.fn.verifications), orderBadge: badge(graph.verifications),
  paymentBadge: badge(payment.verifications), proofBadge: badge(payment.forallClaims, "proven"),
  eligibilityBadge: badge(shipping.verifications), validationBadge: badge(money.verifications),
  fees: parcel.rows.map(r => row(weight(r.kg), price(r.actual))).join(""),
  allocation: row("$" + Number(allocation.inputs[0].value.text).toFixed(2), "$" + shares.First, "$" + shares.Second),
  grid: grid.map(([zip, subtotal, fee], index) => row(
    zip === "_" ? "All others" : escape(JSON.parse(zip)),
    subtotal !== "_" ? price(subtotal.slice(3)) + " or more" : index === 2 ? "Below $100" : "Any",
    price(fee))).join(""),
  values: values.join(""),
};

function render(template) {
  return read("website/" + template).replace(/{{(\w+)}}/g, (_, key) => {
    assert.ok(Object.hasOwn(fields, key), "Unknown website field: " + key);
    return fields[key];
  });
}
const html = render("index.template.html");
const examples = render("examples.template.html");
const site = join(root, "artifacts/site");
rmSync(site, { recursive: true, force: true });
mkdirSync(join(site, "examples"), { recursive: true });
for (const path of ["assets", "style.css", "page.js"]) {
  cpSync(join(root, "website", path), join(site, path), { recursive: true });
}
for (const file of ["index.html", "docs.json"]) {
  cpSync(join(root, "docs/generated", file), join(site, "docs", file));
}
for (const file of ["MutationUnderConstrained", "MutationStrengthened", "Orders", "WeightedSettlement", "Core"]) {
  const path = "examples/" + file + ".trulic";
  cpSync(join(root, path), join(site, path));
}
writeFileSync(join(site, "index.html"), html);
writeFileSync(join(site, "parcel.html"), preview);
writeFileSync(join(site, "examples/index.html"), examples);
writeFileSync(join(site, "version.txt"), tag + "\n");
console.log("Generated %s with Trulic %s", site, tag);
