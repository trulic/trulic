import assert from "node:assert/strict";
import { execFile, spawnSync } from "node:child_process";
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { read, root, escape } from "./docs.mjs";
import { promisify, stripVTControlCharacters } from "node:util";

const cli = process.env.TRULIC_CLI || "trulic";
const execFileAsync = promisify(execFile);

function run(cwd, args, expected = 0) {
  const result = spawnSync(cli, args, { cwd, encoding: "utf8", env: { ...process.env, NO_COLOR: "1" } });
  if (result.error) throw result.error;
  assert.equal(result.status, expected, result.stdout + result.stderr);
  return stripVTControlCharacters(result.stdout).replaceAll("\r\n", "\n").trimEnd();
}

async function runAsync(cwd, args, expected = 0) {
  try {
    const { stdout, stderr } = await execFileAsync(cli, args, {
      cwd,
      encoding: "utf8",
      maxBuffer: 16 * 1024 * 1024,
      env: { ...process.env, NO_COLOR: "1" },
    });
    assert.equal(0, expected, stdout + stderr);
    return stripVTControlCharacters(stdout).replaceAll("\r\n", "\n").trimEnd();
  } catch (err) {
    if (err.code === undefined || typeof err.code !== "number") throw err;
    assert.equal(err.code, expected, (err.stdout ?? "") + (err.stderr ?? ""));
    return stripVTControlCharacters(err.stdout ?? "").replaceAll("\r\n", "\n").trimEnd();
  }
}

export const version = run(root, ["--version"]);
export const localBuild = /-(alpha|nightly)\b/.test(version);
export const offlineGuide = run(root, ["guide"]);

export function checkOfflineGuide(slug, file) {
  if (version === "0.5.0") return; // Five topics first shipped on the website.
  const output = slug ? run(root, ["guide", slug]) : offlineGuide;
  const content = output.split(`\n\nTrulic ${version}. `)[0];
  const source = read(file).trimEnd().replace(/^```trulic (emit|ignore)$/gm, "```trulic");
  assert.equal(content, source, `${file} differs from the installed Trulic ${version} guide`);
}

assert.match(version, /^\d+\.\d+\.\d+[-.\w]*$/);
export const releaseTag = process.env.GITHUB_REF_TYPE === "tag"
  ? process.env.GITHUB_REF_NAME
  : process.env.TRULIC_SITE_TAG;
if (releaseTag !== undefined) {
  assert.equal("v" + version, releaseTag, "The installed CLI must match the release tag");
}

export function excerpt(file, start, end) {
  const source = read("examples/" + file + ".trulic");
  const first = source.indexOf(start);
  const last = source.indexOf(end, first + start.length);
  assert.ok(first >= 0 && last > first, "Cannot find " + start + " in " + file);
  return source.slice(first, last).trimEnd();
}

export const declaration = (file, start) => excerpt(file, start, "\n}") + "\n}";
const rule = file => declaration(file, "pure ParcelFee(");
const initial = rule("MutationUnderConstrained");
export const fixed = rule("MutationStrengthened");
export const boundaryRow = "(20) == 5";
const starter = code => "module Shipping.Parcels\n\n" + code.replace(/^ +/gm, spaces => spaces.repeat(2)) + "\n";

// Each download must work without the repository's other modules or mutation baseline.
export async function checkedDownload(file, source, exercises) {
  const project = mkdtempSync(join(tmpdir(), "trulic-download-"));
  try {
    writeFileSync(join(project, "trulic.json"), JSON.stringify({ docs: { formats: ["markdown", "json"] } }));
    const path = join(project, file);
    writeFileSync(path, source);
    // The starter uses four spaces. The repository uses two, so line breaks can change too.
    await runAsync(project, ["compile", "fix"]);
    const weak = file === "MutationUnderConstrained.trulic";
    const output = await runAsync(project, ["compile"], weak ? 1 : 0);
    assert.doesNotMatch(output, /\bWRN TRULIC\d+/, output);
    const { build, modules } = JSON.parse(readFileSync(join(project, "docs/generated/docs.json"), "utf8"));
    assert.equal(build.outcome, weak ? "failed" : "passed", output);
    assert.deepEqual((build.diagnostics ?? []).map(d => d.code), weak ? ["TRULIC3017"] : [], output);
    assert.equal(modules.length, 1, file);
    if (weak || file === "MutationStrengthened.trulic") parcelEvidence(modules[0], !weak);
    console.log("%s: %s", file, build.outcome + (weak ? " as expected (TRULIC3017)" : ""));
    const download = readFileSync(path, "utf8");
    const failures = new Map();
    for (const exercise of exercises) {
      failures.set(exercise.slug, await checkEdit(project, path, download, exercise));
    }
    return { source: download, failures };
  } finally {
    rmSync(project, { recursive: true, force: true });
  }
}

async function checkEdit(project, path, source, { original, changed, owner, row, diagnostic }) {
  assert.equal(source.split(original).length, 2, "Expected one occurrence of " + original);
  writeFileSync(path, source.replace(original, changed));
  const output = await runAsync(project, ["compile"], 1);
  const { build, modules } = JSON.parse(readFileSync(join(project, "docs/generated/docs.json"), "utf8"));
  assert.equal(build.outcome, "failed", output);
  if (diagnostic) {
    assert.deepEqual(build.diagnostics.map(d => [d.severity, d.code]), [["error", diagnostic]], output);
    const [error] = build.diagnostics;
    assert.match(error.message, /discount = 1 .* 0, which fails `value > 0.0`/, output);
    console.log("%s: edit caught by %s", owner, diagnostic);
    return { failedExample: diagnostic, failureOutput: escape(error.message) };
  }
  const failed = modules[0].summary.examples.filter(e => e.result.kind === "failed");
  assert.deepEqual(failed.map(e => [e.reference.target, e.row]), [[owner, row]], output);
  const comparison = output.match(/^ +expected .+\n +actual .+$/m);
  assert.ok(comparison, output);
  console.log("%s: edit caught by row %d", owner, row);
  return {
    failedExample: escape(failed[0].label + " · Row " + row),
    failureOutput: escape(comparison[0].replace(/^ +/gm, "")),
  };
}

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

export async function walkthrough() {
  const scratch = mkdtempSync(join(tmpdir(), "trulic-site-"));
  try {
    await runAsync(scratch, ["init", "Shipping.Domain"]);
    const project = join(scratch, "Shipping.Domain");
    const config = join(project, "trulic.json");
    const settings = JSON.parse(readFileSync(config, "utf8"));
    settings.docs = { formats: ["markdown", "json"] };
    writeFileSync(config, JSON.stringify(settings));

    async function compile(code, strengthened) {
      writeFileSync(join(project, "domain/Sample.trulic"), code);
      const output = await runAsync(project, ["compile", "--verbose", "--report", "cobertura=coverage.xml"], strengthened ? 0 : 1);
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

    const before = await compile(starter(initial), false);
    assert.deepEqual(before.variant.comparedInput, [{ name: "weightKg", display: "20" }]);
    assert.equal(before.variant.row, boundaryRow);
    assert.equal(fixed.replace("    " + boundaryRow + "\n", ""), initial);
    const after = await compile(starter(fixed), true);
    assert.ok(before.diagnostic.message.includes("(20) == ___"), before.diagnostic.message);
    console.log("ParcelFee: both branches covered, TRULIC3017 identifies 20 kg, all %d rows pass after the fix.",
      after.rows.length);
    return { before, after };
  } finally {
    rmSync(scratch, { recursive: true, force: true });
  }
}

export async function checkGuideModule(name, source) {
  const scratch = mkdtempSync(join(tmpdir(), "trulic-guide-"));
  try {
    await runAsync(scratch, ["init", "Shop.Domain"]);
    const project = join(scratch, "Shop.Domain");
    writeFileSync(join(project, "domain/Sample.trulic"), source);
    const output = await runAsync(project, ["compile"]);
    assert.doesNotMatch(output, /\bWRN TRULIC\d+/, output);
    const report = readFileSync(join(project, "docs/generated", name + ".md"), "utf8").replaceAll("\r\n", "\n");
    const results = report.match(/## (?:Guarantees|Scenarios)\n[\s\S]*?(?=\n\*\*Evidence in this build\*\*)/);
    const protectedSummary = report.match(/^\*\*Implementation protected\.\*\*\n\n\*\*Examples:\*\* \d+ verified$/m);
    const summary = results?.[0] ?? protectedSummary?.[0];
    assert.ok(summary, "Missing example results for " + name);
    console.log("%s: passed", name);
    return summary;
  } finally {
    rmSync(scratch, { recursive: true, force: true });
  }
}
