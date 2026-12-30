import { readFileSync } from "node:fs";
import { join } from "node:path";
import { fileURLToPath } from "node:url";

export const root = fileURLToPath(new URL("../../", import.meta.url));
export const read = path => readFileSync(join(root, path), "utf8").replaceAll("\r\n", "\n");

// The website and the standalone page travel without the source tree.
export function publishedDocs(html, source) {
  return html.replaceAll('<a href="../../', () => '<a href="' + source + '/');
}

export function escape(value) {
  return String(value).replaceAll("&", "&amp;").replaceAll("<", "&lt;").replaceAll(">", "&gt;").replaceAll('"', "&quot;");
}
