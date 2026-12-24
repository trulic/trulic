// Pure, vscode-free logic for the live-verification UI (ADR-0004).
//
// Everything here is testable without the VS Code API. The review round found
// four bugs in this surface (hover over-trust, diff payload in the URI, two
// states sharing a colour, diff unreachable) — all in code no automated check
// touched. extension.ts now imports these and only does the thin vscode glue.

export type LiveDecorationState =
  | "Unknown"
  | "Running"
  | "Verified"
  | "Sampled"
  | "Failed"
  | "Unverified"
  | "Refused";

export interface LiveDecoration {
  entryName: string;
  targetFunction: string;
  line: number;
  column: number;
  state: LiveDecorationState;
  shortMessage?: string;
  expected?: string;
  actual?: string;
  /** #344 value-level execution trace lines for a failed row (binding
   *  values + branch path), shown in the hover. */
  trace?: string[];
}

export interface LiveDecorationsParams {
  uri: string;
  decorations: LiveDecoration[];
}

const text = (value: unknown): string | undefined =>
  typeof value === "string" ? value : undefined;

/** The payload of `trulic/liveDecorations` as the server writes it: camelCase
 *  names, the state by name, and `null` for an absent value, which becomes
 *  `undefined` here. An empty string stays a value. A row of another shape is left out, and a state this
 *  client does not know reads as `Unknown`. Undefined for a payload that is
 *  not one document's rows. */
export function decodeLiveDecorations(raw: unknown): LiveDecorationsParams | undefined {
  const payload = raw as { uri?: unknown; decorations?: unknown } | null;
  if (typeof payload?.uri !== "string" || !Array.isArray(payload.decorations)) {
    return undefined;
  }
  const decorations: LiveDecoration[] = [];
  for (const item of payload.decorations as Record<string, unknown>[]) {
    const entryName = text(item?.entryName);
    const targetFunction = text(item?.targetFunction);
    if (
      entryName === undefined ||
      targetFunction === undefined ||
      typeof item.line !== "number" ||
      typeof item.column !== "number"
    ) {
      continue;
    }
    const state = text(item.state);
    const trace = Array.isArray(item.trace) && item.trace.every((line) => typeof line === "string")
      ? (item.trace as string[])
      : undefined;
    decorations.push({
      entryName,
      targetFunction,
      line: item.line,
      column: item.column,
      state: state !== undefined && (ALL_STATES as readonly string[]).includes(state)
        ? (state as LiveDecorationState)
        : "Unknown",
      shortMessage: text(item.shortMessage),
      expected: text(item.expected),
      actual: text(item.actual),
      trace,
    });
  }
  return { uri: payload.uri, decorations };
}

export const LIVE_DECORATIONS_METHOD = "trulic/liveDecorations";
export const VERIFY_DIFF_SCHEME = "trulic-verify";
export const OPEN_VERIFY_DIFF_COMMAND = "trulic.openVerifyDiff";

/** Inline-dot colour + gutter-icon name per state. The seven states must map to
 *  seven visually distinct colours (Sampled ≠ Verified, Unverified ≠ Refused). */
export interface StateStyle {
  readonly color: string;
  readonly icon: string;
}

export const STATE_STYLES: Readonly<Record<LiveDecorationState, StateStyle>> = {
  // The 500 steps of docs/brand/README.md, which hold on light and dark themes.
  Unknown: { color: "rgba(165,162,177,0.6)", icon: "unknown" },
  Running: { color: "rgba(171,99,249,0.85)", icon: "running" },
  Verified: { color: "#07A76E", icon: "verified" },
  // Sampled forall evidence (Sky 500) is distinct from a proven/verified claim.
  Sampled: { color: "#2298DF", icon: "sampled" },
  Failed: { color: "#F3436C", icon: "failed" },
  // Unverified (couldn't be discharged) vs Refused (encoder declined) are
  // distinct four-state outcomes and must read as distinct colours.
  Unverified: { color: "#DE6904", icon: "unverified" },
  Refused: { color: "#B58700", icon: "refused" },
};

export const ALL_STATES: readonly LiveDecorationState[] = Object.keys(
  STATE_STYLES,
) as LiveDecorationState[];

/** The 0-based editor position of a row. The server sends 1-based lines and
 *  columns, unlike the 0-based LSP positions of `trulic/references`. */
export function decorationPosition(row: LiveDecoration): { line: number; character: number } {
  return { line: Math.max(0, row.line - 1), character: Math.max(0, row.column - 1) };
}

/** The 0-based hover span of a row: starts at the row's inline dot so `before`
 *  stays anchored to the row, and extends to the end of the line so hovering
 *  anywhere on the assertion reveals its status, trace, and diff link. */
export function decorationRange(
  row: LiveDecoration,
  lineLength?: number,
): { startLine: number; startCharacter: number; endLine: number; endCharacter: number } {
  const { line, character } = decorationPosition(row);
  const endCharacter = lineLength !== undefined ? Math.max(character, lineLength) : character;
  return { startLine: line, startCharacter: character, endLine: line, endCharacter };
}

/** Stable, collision-free key for a row's expected/actual payload. Keyed by
 *  (uri, entry) so a re-render of the same row overwrites rather than leaks. */
export function diffPayloadId(uri: string, entryName: string): string {
  return `${uri}::${entryName}`;
}

/** The two sides of a failed row's diff. Undefined unless the server sent both
 *  values and they differ: a withheld value arrives as the same redaction
 *  marker on both sides, and a missing side has nothing to compare. */
export function diffPayload(
  row: LiveDecoration,
): { expected: string; actual: string } | undefined {
  return row.state === "Failed" &&
    row.expected !== undefined &&
    row.actual !== undefined &&
    row.expected !== row.actual
    ? { expected: row.expected, actual: row.actual }
    : undefined;
}

/** The most characters of one value that a hover shows; the diff shows it whole. */
export const HOVER_VALUE_LIMIT = 200;

/** The `expected:` and `actual:` lines of a failed row's hover, each value as
 *  the server sent it, so a withheld value shows as its redaction marker. */
export function failureValueLines(row: LiveDecoration): string[] {
  const lines: string[] = [];
  for (const [label, value] of [["expected", row.expected], ["actual  ", row.actual]] as const) {
    if (value === undefined) continue;
    const characters = Array.from(value);
    const shown = characters.length > HOVER_VALUE_LIMIT
      ? `${characters.slice(0, HOVER_VALUE_LIMIT).join("")}…`
      : value;
    lines.push(...`${label}: ${shown}`.split("\n"));
  }
  return lines;
}

/** True when a row should offer the side-by-side failure diff. */
export function hasDiff(row: LiveDecoration): boolean {
  return diffPayload(row) !== undefined;
}

/** The hover markdown for a row, plus (when it has a diff) the command-link
 *  args and the trust descriptor. Trust is scoped to the diff command ONLY —
 *  the body interpolates source-derived State/ShortMessage, so a fully-trusted
 *  hover could execute an arbitrary `command:` link embedded in that text. */
export interface HoverModel {
  readonly markdown: string;
  /** JSON-encoded [entryName, payloadId] for the command URI, or undefined. */
  readonly commandArgs?: string;
  /** What MarkdownString.isTrusted should be set to. */
  readonly isTrusted: boolean | { enabledCommands: string[] };
}

/** A backtick fence guaranteed longer than any backtick run in `lines`, so the
 *  fenced content can never terminate the block early (CommonMark: a closing
 *  fence must be at least as long as the opening, regardless of ≤3 leading
 *  spaces). Minimum three backticks. */
export function codeFenceFor(lines: readonly string[]): string {
  let longest = 0;
  for (const line of lines) {
    for (const run of line.matchAll(/`+/g)) {
      longest = Math.max(longest, run[0].length);
    }
  }
  return "`".repeat(Math.max(3, longest + 1));
}

export function buildHoverModel(
  row: LiveDecoration,
  uri: string,
): HoverModel {
  const head = row.shortMessage
    ? `**${row.state}** — ${row.shortMessage}`
    : `**${row.state}**`;

  // #344: a failed row's values and the value-level execution trace render as
  // fenced code blocks, so they display monospaced and can never be parsed as a
  // command link (keeping the trust scoping below honest). The fence is longer
  // than any backtick run in its lines, so the content can never close the
  // block early and smuggle markdown / a command: link into a trusted hover.
  const fenced = (lines: readonly string[]): string => {
    if (lines.length === 0) return "";
    const fence = codeFenceFor(lines);
    return `\n\n${fence}\n${lines.join("\n")}\n${fence}`;
  };
  const values = fenced(row.state === "Failed" ? failureValueLines(row) : []);
  const trace = fenced(row.trace ?? []);

  if (!hasDiff(row)) {
    return { markdown: head + values + trace, isTrusted: false };
  }

  const id = diffPayloadId(uri, row.entryName);
  const commandArgs = encodeURIComponent(
    JSON.stringify([row.entryName, id]),
  );
  const link = `\n\n[Show expected/actual diff](command:${OPEN_VERIFY_DIFF_COMMAND}?${commandArgs})`;
  return {
    markdown: head + values + trace + link,
    commandArgs,
    isTrusted: { enabledCommands: [OPEN_VERIFY_DIFF_COMMAND] },
  };
}

/** Build the two virtual-document URIs for the failure diff. The payload is
 *  NOT embedded — only the id rides the query, so large mismatches can't blow
 *  the URI length limit. Returns string URIs (vscode.Uri.parse in the glue). */
export function buildDiffUris(
  entryName: string,
  id: string,
): { expected: string; actual: string } {
  const query = new URLSearchParams({ id }).toString();
  const enc = encodeURIComponent(entryName);
  return {
    expected: `${VERIFY_DIFF_SCHEME}:/${enc}/expected?${query}`,
    actual: `${VERIFY_DIFF_SCHEME}:/${enc}/actual?${query}`,
  };
}

/** Resolve a virtual-document request to the right side of a stored payload.
 *  `path` is the URI path (".../expected" | ".../actual"); `query` its query. */
export function resolveDiffContent(
  path: string,
  query: string,
  payloads: ReadonlyMap<string, { expected: string; actual: string }>,
): string {
  const id = new URLSearchParams(query).get("id") ?? "";
  const payload = payloads.get(id);
  if (payload === undefined) return "";
  if (path.endsWith("/expected")) return payload.expected;
  if (path.endsWith("/actual")) return payload.actual;
  return "";
}

/** The short (unqualified) name of a module-qualified target FQN. */
export function shortName(targetFunction: string): string {
  return targetFunction.includes(".")
    ? targetFunction.slice(targetFunction.lastIndexOf(".") + 1)
    : targetFunction;
}

/** Rows matching a CodeLens target, matched on the EXACT module-qualified FQN.
 *  A suffix/endsWith match would mix obligations from different modules whose
 *  FQNs share a tail (e.g. Other.M.F vs M.F) — that was the original bug. */
export function rowsForTarget(
  decorationsByUri: ReadonlyMap<string, LiveDecoration[]>,
  targetFunction: string,
): LiveDecoration[] {
  const rows: LiveDecoration[] = [];
  for (const list of decorationsByUri.values()) {
    for (const row of list) {
      if (row.targetFunction === targetFunction) rows.push(row);
    }
  }
  return rows;
}

/** The output-channel summary for an obligation group. */
export function obligationSummary(rows: readonly LiveDecoration[]): string {
  return rows
    .map(
      (r) =>
        `${r.state.padEnd(11)} ${r.entryName}${r.shortMessage ? ` — ${r.shortMessage}` : ""}`,
    )
    .join("\n");
}
