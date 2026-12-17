import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { fileURLToPath } from "node:url";
import { stripVTControlCharacters } from "node:util";

export const root = fileURLToPath(new URL("../../", import.meta.url));
export const read = path => readFileSync(join(root, path), "utf8").replaceAll("\r\n", "\n");
const cli = process.env.TRULIC_CLI || "trulic";

// The website and the standalone page travel without the source tree.
export function publishedDocs(html, source) {
  return html.replaceAll('<a href="../../', () => '<a href="' + source + '/');
}

function run(cwd, args, expected = 0) {
  const result = spawnSync(cli, args, { cwd, encoding: "utf8", env: { ...process.env, NO_COLOR: "1" } });
  if (result.error) throw result.error;
  assert.equal(result.status, expected, result.stdout + result.stderr);
  return stripVTControlCharacters(result.stdout).replaceAll("\r\n", "\n").trimEnd();
}

export const version = run(root, ["--version"]);
assert.match(version, /^\d+\.\d+\.\d+[-.\w]*$/);
if (process.env.GITHUB_REF_TYPE === "tag") {
  assert.equal("v" + version, process.env.GITHUB_REF_NAME, "The installed CLI must match the release tag");
}

export function excerpt(file, start, end) {
  const source = read("examples/" + file + ".trulic");
  const first = source.indexOf(start);
  const last = source.indexOf(end, first + start.length);
  assert.ok(first >= 0 && last > first, "Cannot find " + start + " in " + file);
  return source.slice(first, last).trimEnd();
}

const rule = file => excerpt(file, "pure ParcelFee(", "\n}") + "\n}";
const initial = rule("MutationUnderConstrained");
export const fixed = rule("MutationStrengthened");
const starter = code => "module Shipping.Parcels\n\n" + code.replace(/^ +/gm, spaces => spaces.repeat(2)) + "\n";

export function parcelEvidence(module, strengthened) {
  const fn = module.functions.find(f => f.name === "ParcelFee");
  const { verifications, rule } = fn;
  assert.deepEqual(verifications.map(v => v.result.kind), ["verified"]);
  assert.deepEqual([rule.condition.text, rule.then.text, rule.else.text], ["weightKg > 20", "12", "5"]);
  const rows = verifications[0].assertions.map(a => {
    assert.equal(a.expected.op, "==");
    const [branch] = a.taken;
    const actual = branch.ordinal === rule.thenOutcome.ordinal ? rule.then : rule.else;
    assert.deepEqual(a.taken, [actual === rule.then ? rule.thenOutcome : rule.elseOutcome]);
    assert.equal(actual.text, a.expected.value.text);
    return { kg: a.inputs[0].value.text, expected: a.expected.value.text, actual: actual.text };
  }).sort((a, b) => Number(a.kg) - Number(b.kg));
  const cases = rows.map(r => [r.kg, r.expected]);
  assert.deepEqual(cases, strengthened ? [["10", "5"], ["20", "5"], ["30", "12"]] : [["10", "5"], ["30", "12"]]);
  const { evidence, outcomes } = module.outcomeOwners.find(owner => owner.target === module.name + ".ParcelFee");
  assert.equal(outcomes, 2);
  assert.equal(evidence.coverage.byExample, outcomes);
  assert.equal(evidence.variants.length, 1);
  const [variant] = evidence.variants;
  assert.equal(variant.edit, "> -> >=");
  assert.equal(variant.executedRows, rows.length);
  assert.equal(variant.verdict, strengthened ? "DistinguishedByRowFailure" : "Indistinguishable");
  assert.equal(evidence.mutation.survivors, strengthened ? 0 : 1);
  return { fn, rows, variant };
}

export function walkthrough() {
  const scratch = mkdtempSync(join(tmpdir(), "trulic-site-"));
  try {
    run(scratch, ["init", "Shipping.Domain"]);
    const project = join(scratch, "Shipping.Domain");
    const config = join(project, "trulic.json");
    const settings = JSON.parse(readFileSync(config, "utf8"));
    settings.docs = { formats: ["markdown", "json"] };
    writeFileSync(config, JSON.stringify(settings));

    function compile(code, strengthened) {
      writeFileSync(join(project, "domain/Sample.trulic"), code);
      const output = run(project, ["compile", "--verbose", "--report", "cobertura=coverage.xml"], strengthened ? 0 : 1);
      const { modules, build } = JSON.parse(readFileSync(join(project, "docs/generated/docs.json"), "utf8"));
      assert.equal(build.outcome, strengthened ? "passed" : "failed");
      assert.deepEqual((build.diagnostics ?? []).map(d => [d.severity, d.code, d.file]),
        strengthened ? [] : [["error", "TRULIC3017", "domain/Sample.trulic"]]);
      const result = parcelEvidence(modules[0], strengthened);
      const report = readFileSync(join(project, "coverage.xml"), "utf8");
      const coverage = report.match(/<coverage [^>]+>/)[0];
      const covered = Number(coverage.match(/branches-covered="(\d+)"/)[1]);
      const total = Number(coverage.match(/branches-valid="(\d+)"/)[1]);
      assert.deepEqual([covered, total], [2, 2]);
      const passes = output.split("\n").filter(line => /^\s*PASS\s/.test(line));
      assert.equal(passes.length, result.rows.length, output);
      const measured = report.match(/<line [^>]+condition-coverage="100% \(2\/2\)"[^>]*>/)?.[0];
      assert.ok(measured, "Missing branch coverage in the Cobertura report");
      const verdict = output.split("\n").at(-1);
      assert.equal(verdict, strengthened ? "Build passed." : "Build failed.");
      return { ...result, code, passes: passes.join("\n"), measured, verdict, diagnostic: build.diagnostics?.[0] };
    }

    const before = compile(starter(initial), false);
    assert.deepEqual(before.variant.comparedInput, [{ name: "weightKg", display: "20" }]);
    assert.equal(before.variant.row, "(20) == 5");
    assert.equal(fixed.replace("    " + before.variant.row + "\n", ""), initial);
    const after = compile(starter(fixed), true);
    console.log("ParcelFee: both branches covered, TRULIC3017 suggests %s, all %d rows pass after the fix.",
      before.variant.row, after.rows.length);
    return { before, after };
  } finally {
    rmSync(scratch, { recursive: true, force: true });
  }
}
