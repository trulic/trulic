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
  | "Failed"
  | "Unverified"
  | "Refused";

export interface LiveDecoration {
  EntryName: string;
  TargetFunction: string;
  Line: number;
  Column: number;
  State: LiveDecorationState;
  ShortMessage?: string;
  Expected?: string;
  Actual?: string;
  /** #344 value-level execution trace lines for a failed row (binding
   *  values + branch path), shown in the hover. */
  Trace?: string[];
}

export interface LiveDecorationsParams {
  Uri: string;
  Decorations: LiveDecoration[];
}

export const LIVE_DECORATIONS_METHOD = "trulic/liveDecorations";
export const VERIFY_DIFF_SCHEME = "trulic-verify";
export const OPEN_VERIFY_DIFF_COMMAND = "trulic.openVerifyDiff";

/** Inline-dot colour + gutter-icon name per state. The six states must map to
 *  six visually distinct colours (Unverified ≠ Refused was a review bug). */
export interface StateStyle {
  readonly color: string;
  readonly icon: string;
}

export const STATE_STYLES: Readonly<Record<LiveDecorationState, StateStyle>> = {
  // The 500 steps of docs/brand/README.md, which hold on light and dark themes.
  Unknown: { color: "rgba(165,162,177,0.6)", icon: "unknown" },
  Running: { color: "rgba(171,99,249,0.85)", icon: "running" },
  Verified: { color: "#07A76E", icon: "verified" },
  Failed: { color: "#F3436C", icon: "failed" },
  // Unverified (couldn't be discharged) vs Refused (encoder declined) are
  // distinct four-state outcomes and must read as distinct colours.
  Unverified: { color: "#DE6904", icon: "unverified" },
  Refused: { color: "#B58700", icon: "refused" },
};

export const ALL_STATES: readonly LiveDecorationState[] = Object.keys(
  STATE_STYLES,
) as LiveDecorationState[];

/** Stable, collision-free key for a row's expected/actual payload. Keyed by
 *  (uri, entry) so a re-render of the same row overwrites rather than leaks. */
export function diffPayloadId(uri: string, entryName: string): string {
  return `${uri}::${entryName}`;
}

/** True when a row should offer the side-by-side failure diff. */
export function hasDiff(row: LiveDecoration): boolean {
  return (
    row.State === "Failed" &&
    (row.Expected !== undefined || row.Actual !== undefined)
  );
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
  const head = row.ShortMessage
    ? `**${row.State}** — ${row.ShortMessage}`
    : `**${row.State}**`;

  // #344: the value-level execution trace renders as a fenced code block, so
  // binding values display monospaced and can never be parsed as a command
  // link (keeping the trust scoping below honest). The fence is chosen longer
  // than any backtick run in the trace, so trace content can never close the
  // block early and smuggle markdown / a command: link into a trusted hover.
  const fence =
    row.Trace && row.Trace.length > 0 ? codeFenceFor(row.Trace) : "";
  const trace = fence
    ? `\n\n${fence}\n${row.Trace!.join("\n")}\n${fence}`
    : "";

  if (!hasDiff(row)) {
    return { markdown: head + trace, isTrusted: false };
  }

  const id = diffPayloadId(uri, row.EntryName);
  const commandArgs = encodeURIComponent(
    JSON.stringify([row.EntryName, id]),
  );
  const link = `\n\n[Show expected/actual diff](command:${OPEN_VERIFY_DIFF_COMMAND}?${commandArgs})`;
  return {
    markdown: head + trace + link,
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
      if (row.TargetFunction === targetFunction) rows.push(row);
    }
  }
  return rows;
}

/** The output-channel summary for an obligation group. */
export function obligationSummary(rows: readonly LiveDecoration[]): string {
  return rows
    .map(
      (r) =>
        `${r.State.padEnd(11)} ${r.EntryName}${r.ShortMessage ? ` — ${r.ShortMessage}` : ""}`,
    )
    .join("\n");
}
