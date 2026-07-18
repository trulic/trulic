// Pure, vscode-free logic for language-server activation failures (#484).
//
// When the `trulic` CLI is not on PATH — the most common first-run state —
// `client.start()` rejects with a spawn ENOENT, and activation used to fail
// with vscode-languageclient's generic error and no hint about how to fix it.
// This module turns such a failure into an actionable message; extension.ts
// does the thin vscode glue (showErrorMessage + the "Open Settings" action).

export const INSTALL_INSTRUCTIONS_URL = "https://github.com/trulic/trulic#installation";

/**
 * True when the error is a "command not found" spawn failure — the CLI named by
 * `trulic.lspPath` is not on PATH. Node reports this as an ENOENT errno.
 */
export function isCommandNotFoundError(err: unknown): boolean {
  const code = (err as { code?: unknown } | null | undefined)?.code;
  return code === "ENOENT";
}

function errorText(err: unknown): string {
  if (err instanceof Error) {
    return err.message;
  }
  return typeof err === "string" ? err : String(err);
}

/**
 * An actionable message explaining why the Trulic language server did not start.
 * A missing CLI gets install/settings guidance naming the configured path; any
 * other failure surfaces its own message rather than being swallowed.
 */
export function activationErrorMessage(err: unknown, lspPath: string): string {
  if (isCommandNotFoundError(err)) {
    return (
      `Trulic language server could not start: '${lspPath}' was not found on your PATH. ` +
      `Install the Trulic CLI with \`dotnet tool install --global Trulic.Cli\`, ` +
      `or set \`trulic.lspPath\` to the full path of the executable.`
    );
  }
  return `Trulic language server failed to start: ${errorText(err)}`;
}
