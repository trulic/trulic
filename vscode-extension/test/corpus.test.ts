// Corpus snapshot: every `examples/*.trulic` file tokenized through the shipped
// grammar, one committed snapshot per example. The unit tests in
// `grammar.test.ts` state the properties a rule must hold; this snapshot
// catches what a property nobody thought to state does to real source, so a
// grammar edit cannot change how a whole file looks without a reviewable diff.
// Regenerate with `npx vitest run -u` — read the diff before you accept it.
import { readdirSync, readFileSync } from "node:fs";
import { join } from "node:path";
import { beforeAll, describe, expect, it } from "vitest";
import * as textmate from "vscode-textmate";
import { REPO_ROOT, loadTrulicGrammar, paintedScope, tokenizeWith } from "./tokenizer";

const EXAMPLES_DIR = join(REPO_ROOT, "examples");
const SNAPSHOT_DIR = join(process.cwd(), "test", "__snapshots__", "corpus");

const exampleFiles = readdirSync(EXAMPLES_DIR)
  .filter((name) => name.endsWith(".trulic"))
  .sort();

let grammar: textmate.IGrammar;

beforeAll(async () => {
  grammar = await loadTrulicGrammar();
});

/**
 * One report line per source line that carries a token: the source text, then
 * every non-whitespace token as `"text"→scope`. The scope is the one a theme
 * paints, so a reader compares colours rather than scope arrays.
 */
function report(source: string): string {
  const sourceLines = source.split(/\r?\n/);
  const lines = tokenizeWith(grammar, source);
  const width = String(lines.length).length;
  const out: string[] = [];
  lines.forEach((tokens, index) => {
    const painted = tokens
      .filter((t) => t.text.trim().length > 0)
      .map((t) => `${JSON.stringify(t.text)}→${paintedScope(t)}`);
    if (painted.length === 0) return;
    const number = String(index + 1).padStart(width, " ");
    out.push(`${number} | ${sourceLines[index]}`);
    out.push(`${" ".repeat(width)} | ${painted.join("  ")}`);
  });
  return out.join("\n") + "\n";
}

describe("example corpus highlighting", () => {
  it("holds one snapshot for every example, and no snapshot without one", () => {
    // The two sides come from two directories: the cases from `examples/`, the
    // snapshot set from disk. A gate that read one directory for both could
    // not see an example leave the corpus — the case count would drop, the
    // orphaned snapshot would stay, and the suite would stay green.
    const snapshots = readdirSync(SNAPSHOT_DIR)
      .filter((name) => name.endsWith(".txt"))
      .sort();
    expect(exampleFiles.length).toBeGreaterThan(0);
    expect(snapshots).toEqual(exampleFiles.map((name) => `${name}.txt`));
  });

  it.each(exampleFiles)("tokenizes %s the same way", async (name) => {
    const source = readFileSync(join(EXAMPLES_DIR, name), "utf-8");
    await expect(report(source)).toMatchFileSnapshot(join(SNAPSHOT_DIR, `${name}.txt`));
  });
});
