import { copyFile, mkdir, readFile, writeFile } from "node:fs/promises";
import { createRequire } from "node:module";
import * as esbuild from "esbuild";

const require = createRequire(import.meta.url);
await mkdir("out", { recursive: true });
await copyFile(require.resolve("vscode-oniguruma/release/onig.wasm"), "out/onig.wasm");
const notices = await Promise.all([
  "vscode-oniguruma/LICENSE.txt",
  "vscode-oniguruma/NOTICES.txt",
  "vscode-textmate/LICENSE.md",
].map((file) => readFile(require.resolve(file), "utf8")));
await writeFile("out/markdown-notices.txt", notices.join("\n\n"));
const options = {
  entryPoints: ["src/extension.ts"],
  bundle: true,
  outfile: "out/extension.js",
  external: ["vscode"],
  format: "cjs",
  platform: "node",
  sourcemap: true,
  minify: process.argv.includes("--minify"),
};
if (process.argv.includes("--watch")) {
  const context = await esbuild.context(options);
  await context.watch();
} else {
  await esbuild.build(options);
}
