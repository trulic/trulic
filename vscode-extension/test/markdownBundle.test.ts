import { execFileSync } from "node:child_process";
import { readFileSync } from "node:fs";
import { createRequire } from "node:module";
import MarkdownIt from "markdown-it";
import { expect, it } from "vitest";
import { createMarkdownPlugin } from "../src/markdown";

it("loads the grammar and WASM from the extension build layout", async () => {
  execFileSync(process.execPath, ["scripts/build.mjs"], { cwd: process.cwd() });
  expect([...readFileSync("out/onig.wasm").subarray(0, 4)]).toEqual([0, 97, 115, 109]);
  const require = createRequire(import.meta.url);
  expect(readFileSync("out/markdown-notices.txt", "utf8")).toBe([
    "vscode-oniguruma/LICENSE.txt",
    "vscode-oniguruma/NOTICES.txt",
    "vscode-textmate/LICENSE.md",
  ].map(file => readFileSync(require.resolve(file), "utf8")).join("\n\n"));
  const plugin = await createMarkdownPlugin(process.cwd());
  try {
    const md = plugin.extendMarkdownIt(new MarkdownIt());
    expect(md.render("```trulic emit\nmodule Demo\n```\n")).toBe(
      '<pre><code class="language-trulic"><span class="hljs-keyword">module</span> <span class="hljs-type">Demo</span>\n</code></pre>\n',
    );
  } finally {
    plugin.dispose();
  }
}, 30_000);
