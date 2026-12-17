import { execFileSync } from "node:child_process";
import { publishedDocs, read, root } from "./verify.mjs";

const ref = execFileSync("git", ["rev-parse", "HEAD"], { cwd: root, encoding: "utf8" }).trim();
const repo = process.env.GITHUB_REPOSITORY || "trulic/trulic";
const source = `https://github.com/${repo}/blob/${ref}`;
const html = publishedDocs(read("docs/generated/index.html"), source);
process.stdout.write(html.replace('<a href="docs.json">', `<a href="${source}/docs/generated/docs.json">`));
