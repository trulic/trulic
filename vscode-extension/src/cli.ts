import { readFile, stat } from "node:fs/promises";
import * as path from "node:path";

// The SDK forwards %* to the packaged executable. Start it directly so review text
// stays in the argument vector and never passes through cmd.exe.
const sdkLauncher = /^@echo off\r?\n"%~dp0(\.store\\(?:\w[\w.+-]*\\)+trulic\.exe)" %\*(?:\r?\n)?$/i;

async function launcherTarget(launcher: string): Promise<string> {
  const match = sdkLauncher.exec(await readFile(launcher, "utf8"));
  if (!match) throw new Error(`Expected a .NET tool launcher at '${launcher}'.`);
  return path.resolve(path.dirname(launcher), match[1]);
}

function isFile(candidate: string): Promise<boolean> {
  return stat(candidate).then(file => file.isFile(), () => false);
}

export async function cliExecutable(command: string): Promise<string> {
  if (process.platform !== "win32") return command;
  const name = command.toLowerCase();
  if (name !== "trulic" && name !== "trulic.cmd")
    return name.endsWith(".cmd") ? launcherTarget(command) : command;

  for (const entry of (process.env.PATH ?? "").split(path.delimiter)) {
    const dir = entry.replace(/^"(.*)"$/, "$1");
    if (!path.isAbsolute(dir)) continue;
    const exe = path.join(dir, "trulic.exe");
    if (name === "trulic" && await isFile(exe)) return exe;
    const launcher = path.join(dir, "trulic.cmd");
    if (await isFile(launcher)) return launcherTarget(launcher);
  }
  return command;
}
