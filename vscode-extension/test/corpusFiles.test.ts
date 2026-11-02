import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { afterEach, expect, it } from "vitest";
import { corpusFiles } from "./corpusFiles";

const directories: string[] = [];

afterEach(() => {
  for (const directory of directories.splice(0)) {
    rmSync(directory, { recursive: true, force: true });
  }
});

it.each([".trulic", ".txt"])("selects only corpus files with %s suffix", (extension) => {
  const directory = mkdtempSync(join(tmpdir(), "trulic-corpus-"));
  directories.push(directory);
  mkdirSync(join(directory, extension));
  mkdirSync(join(directory, `nested${extension}`));
  writeFileSync(join(directory, `nested${extension}`, `hidden${extension}`), "");
  writeFileSync(join(directory, `Z${extension}`), "");
  writeFileSync(join(directory, `A${extension}`), "");
  writeFileSync(join(directory, "unrelated.json"), "");

  expect(corpusFiles(directory, extension)).toEqual([`A${extension}`, `Z${extension}`]);
});
