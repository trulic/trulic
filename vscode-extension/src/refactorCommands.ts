// -------------------------------------------------------------------------
// Refactor prompt commands — vscode-free logic for the client-side commands
// that gather user input (new names, target modules) and forward to the
// server's workspace/executeCommand handlers.
// -------------------------------------------------------------------------

/** Server executeCommand names (mirror TrulicRefactorCommandHandler). */
export const EXTRACT_DECISION_COMMAND = "trulic.extractDecision";
export const MOVE_COMMAND = "trulic.move";
export const EXTRACT_TYPE_COMMAND = "trulic.extractType";
export const EXTRACT_FUNCTION_COMMAND = "trulic.extractFunction";
// Invoked directly from the server's "Convert to precondition check" code
// action (#209); it needs no client-side input prompt, so unlike the refactors
// above there is no matching *.prompt command — the language client forwards it
// to the server's executeCommand handler.
export const CONVERT_TO_PRECONDITION_COMMAND = "trulic.convertToPrecondition";

/** Client-side prompt command names (referenced by server code actions). */
export const EXTRACT_DECISION_PROMPT_COMMAND = "trulic.extractDecision.prompt";
export const MOVE_PROMPT_COMMAND = "trulic.move.prompt";
export const EXTRACT_TYPE_PROMPT_COMMAND = "trulic.extractType.prompt";
export const EXTRACT_FUNCTION_PROMPT_COMMAND = "trulic.extractFunction.prompt";

export function validateDecisionName(name: string): string | undefined {
  if (/^(?:Some|None|Option|Result|List|Map)$|__(?:Body|Impl)$/.test(name)) {
    return "This name is reserved by Trulic";
  }
  if (/^(?:[1-9][0-9]*|\p{Lu}[\p{L}\p{Nd}\p{Mn}\p{Mc}_]*)$/u.test(name)) return undefined;
  return "Use a name that starts with an uppercase letter or a positive number without leading zeros";
}

export async function promptDecision(
  uri: string, line: number, character: number, version: number | null, next: string,
  prompt: (next: string) => PromiseLike<string | undefined>,
  execute: (command: string, ...args: unknown[]) => PromiseLike<unknown>,
): Promise<void> {
  const name = await prompt(next);
  if (!name) return;
  await execute(EXTRACT_DECISION_COMMAND, uri, line, character, version, name);
}

/** Quick-pick entry that creates a brand-new module as the move target. */
export const NEW_MODULE_PICK = "$(new-file) New module…";

/**
 * Validates a Trulic type / function / module-segment name for input boxes.
 * Returns an error message, or undefined when valid.
 */
export function validateUpperIdentifier(name: string): string | undefined {
  if (!name) return "Name cannot be empty";
  if (!/^[A-Z][A-Za-z0-9_]*$/.test(name)) {
    return "Must start with an uppercase letter and contain only letters, digits, and underscores";
  }
  return undefined;
}

/** Validates a dotted module name (every segment uppercase). */
export function validateModuleName(name: string): string | undefined {
  if (!name) return "Module name cannot be empty";
  for (const segment of name.split(".")) {
    const error = validateUpperIdentifier(segment);
    if (error) return `Segment '${segment}': ${error}`;
  }
  return undefined;
}

/**
 * Extracts the module name from Trulic source for use as a move target, or
 * null when the file declares an extern module — extern modules are
 * host-implemented and the server refuses moves into them (TRULIC5007), so
 * they are excluded from the picker rather than offered and then refused.
 */
export function moveTargetModuleName(source: string): string | null {
  const match = /^\s*(extern\s+)?module\s+([A-Za-z0-9_.]+)/m.exec(source);
  if (!match || match[1]) return null;
  return match[2];
}

/**
 * The file URI for a new module created next to an existing file:
 * the new module's last segment + ".trulic" in the same directory.
 */
export function newModuleUriNextTo(existingUri: string, newModuleName: string): string {
  const lastSlash = existingUri.lastIndexOf("/");
  const directory = lastSlash >= 0 ? existingUri.slice(0, lastSlash + 1) : "";
  const lastSegment = newModuleName.split(".").pop() ?? newModuleName;
  return `${directory}${lastSegment}.trulic`;
}

/** Arguments for the server's trulic.move executeCommand. */
export function buildMoveArgs(
  uri: string,
  line: number,
  character: number,
  targetModule: string,
  newModuleUri?: string,
): unknown[] {
  const args: unknown[] = [uri, line, character, targetModule];
  if (newModuleUri) args.push(newModuleUri);
  return args;
}

/** Arguments for the server's trulic.extractType executeCommand. */
export function buildExtractTypeArgs(
  uri: string,
  line: number,
  character: number,
  newTypeName: string,
): unknown[] {
  return [uri, line, character, newTypeName];
}

/** Arguments for the server's trulic.extractFunction executeCommand. */
export function buildExtractFunctionArgs(
  uri: string,
  startLine: number,
  startCharacter: number,
  endLine: number,
  endCharacter: number,
  newFunctionName: string,
): unknown[] {
  return [uri, startLine, startCharacter, endLine, endCharacter, newFunctionName];
}
