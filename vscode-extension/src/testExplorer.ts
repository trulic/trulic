// Pure, vscode-free model for the VS Code Test Explorer (`TestController`) and
// the Verification Status Bar item.

import {
  ALL_STATES,
  diffPayload,
  LiveDecoration,
  LiveDecorationState,
  shortName,
} from "./liveVerification";

export interface ExplorerCaseNode {
  readonly id: string;
  readonly label: string;
  readonly row: LiveDecoration;
}

export interface ExplorerTargetNode {
  readonly id: string;
  readonly targetFunction: string;
  readonly label: string;
  readonly line: number;
  readonly cases: readonly ExplorerCaseNode[];
}

export interface ExplorerFileNode {
  readonly id: string;
  readonly uri: string;
  readonly label: string;
  readonly targets: readonly ExplorerTargetNode[];
}

export type TestOutcome =
  | { readonly kind: "passed"; readonly detail?: string }
  | { readonly kind: "failed"; readonly message: string; readonly expected?: string; readonly actual?: string }
  | { readonly kind: "errored"; readonly message: string }
  | { readonly kind: "started" }
  | { readonly kind: "enqueued" };

export type StatusBarSeverity = "error" | "warning" | "running" | "sampled" | "ok" | "idle";

export interface StatusBarModel {
  readonly text: string;
  readonly tooltip: string;
  readonly severity: StatusBarSeverity;
  readonly counts: Readonly<Record<LiveDecorationState, number>>;
}

export function fileNameFromUri(uri: string): string {
  const clean = uri.split("?")[0].split("#")[0];
  const slash = Math.max(clean.lastIndexOf("/"), clean.lastIndexOf("\\"));
  const base = slash >= 0 ? clean.slice(slash + 1) : clean;
  try {
    return decodeURIComponent(base) || uri;
  } catch {
    return base || uri;
  }
}

/** Readable label for a verify row or forall claim under its owning target. */
export function caseLabel(row: LiveDecoration): string {
  const fn = shortName(row.targetFunction);
  const name = row.entryName;
  if (name.startsWith(`forall_${fn}_`)) {
    return `forall: ${name.slice(`forall_${fn}_`.length)}`;
  }
  if (name.startsWith(`type_${fn}_`)) {
    return name.slice(`type_${fn}_`.length);
  }
  if (name.startsWith(`${fn}_`)) {
    return name.slice(fn.length + 1);
  }
  return name;
}

/** Build the File -> Target -> Case hierarchy for one document's live rows. */
export function groupDecorationsForExplorer(
  uri: string,
  decorations: readonly LiveDecoration[],
): ExplorerFileNode {
  const byTarget = new Map<string, LiveDecoration[]>();
  for (const row of decorations) {
    const list = byTarget.get(row.targetFunction);
    if (list) list.push(row);
    else byTarget.set(row.targetFunction, [row]);
  }

  const targets: ExplorerTargetNode[] = [];
  for (const [targetFunction, rows] of byTarget) {
    const sorted = [...rows].sort((a, b) => a.line - b.line || a.column - b.column || a.entryName.localeCompare(b.entryName));
    targets.push({
      id: `target:${uri}::${targetFunction}`,
      targetFunction,
      label: shortName(targetFunction),
      line: sorted[0]?.line ?? 1,
      cases: sorted.map((row) => ({
        id: `case:${uri}::${row.entryName}`,
        label: caseLabel(row),
        row,
      })),
    });
  }
  targets.sort((a, b) => a.line - b.line || a.label.localeCompare(b.label));

  return {
    id: `file:${uri}`,
    uri,
    label: fileNameFromUri(uri),
    targets,
  };
}

/** Map every LiveDecorationState to a native VS Code TestRun outcome.
 *  Withheld/redacted failures omit expected/actual (via diffPayload) so the
 *  native diff view never discloses redacted values (ADR-0077). */
export function mapStateToTestOutcome(row: LiveDecoration): TestOutcome {
  switch (row.state) {
    case "Verified":
      return { kind: "passed" };
    case "Sampled":
      return { kind: "passed", detail: row.shortMessage ?? "sampled (not proven)" };
    case "Failed": {
      const diff = diffPayload(row);
      const parts: string[] = [row.shortMessage ?? "Verification failed"];
      if (!diff && (row.expected !== undefined || row.actual !== undefined)) {
        if (row.expected !== undefined) parts.push(`expected: ${row.expected}`);
        if (row.actual !== undefined) parts.push(`actual: ${row.actual}`);
      }
      if (row.trace && row.trace.length > 0) {
        parts.push(row.trace.join("\n"));
      }
      return {
        kind: "failed",
        message: parts.join("\n"),
        expected: diff?.expected,
        actual: diff?.actual,
      };
    }
    case "Unverified":
      return { kind: "errored", message: row.shortMessage ?? "Unverified" };
    case "Refused":
      return { kind: "errored", message: row.shortMessage ?? "Refused" };
    case "Running":
      return { kind: "started" };
    case "Unknown":
      return { kind: "enqueued" };
  }
}

/** Summarize verification state for the VS Code Status Bar. Uses the active file
 *  when it has live decorations; otherwise aggregates across all tracked files. */
export function summarizeStatusBar(
  decorationsByUri: ReadonlyMap<string, readonly LiveDecoration[]>,
  activeUri?: string,
): StatusBarModel {
  const counts = {} as Record<LiveDecorationState, number>;
  for (const state of ALL_STATES) counts[state] = 0;

  const activeRows = activeUri ? decorationsByUri.get(activeUri) : undefined;
  const scopeLabel = activeRows && activeRows.length > 0 ? fileNameFromUri(activeUri!) : "workspace";
  const rows: readonly LiveDecoration[] = activeRows && activeRows.length > 0
    ? activeRows
    : Array.from(decorationsByUri.values()).reduce<LiveDecoration[]>((acc, list) => {
        acc.push(...list);
        return acc;
      }, []);

  for (const row of rows) {
    counts[row.state] = (counts[row.state] ?? 0) + 1;
  }

  const tooltipLines = [`Trulic Verification (${scopeLabel})`];
  const nonzero: [string, number][] = [
    ["Verified", counts.Verified],
    ["Sampled", counts.Sampled],
    ["Failed", counts.Failed],
    ["Unverified", counts.Unverified],
    ["Refused", counts.Refused],
    ["Running", counts.Running],
    ["Unknown", counts.Unknown],
  ];
  for (const [label, count] of nonzero) {
    if (count > 0) tooltipLines.push(`${label}: ${count}`);
  }
  tooltipLines.push("Click to open the Testing view.");
  const tooltip = tooltipLines.join("\n");

  if (counts.Running > 0) {
    return {
      text: `$(sync~spin) Trulic: verifying (${counts.Running})`,
      tooltip,
      severity: "running",
      counts,
    };
  }
  if (counts.Failed > 0) {
    return {
      text: `$(error) Trulic: ${counts.Failed} failed`,
      tooltip,
      severity: "error",
      counts,
    };
  }
  if (counts.Unverified > 0 || counts.Refused > 0) {
    const parts: string[] = [];
    if (counts.Unverified > 0) parts.push(`${counts.Unverified} unverified`);
    if (counts.Refused > 0) parts.push(`${counts.Refused} refused`);
    return {
      text: `$(warning) Trulic: ${parts.join(" · ")}`,
      tooltip,
      severity: "warning",
      counts,
    };
  }
  if (counts.Sampled > 0) {
    const prefix = counts.Verified > 0 ? `${counts.Verified} verified · ` : "";
    return {
      text: `$(beaker) Trulic: ${prefix}${counts.Sampled} sampled`,
      tooltip,
      severity: "sampled",
      counts,
    };
  }
  if (counts.Verified > 0) {
    return {
      text: `$(check) Trulic: ${counts.Verified} verified`,
      tooltip,
      severity: "ok",
      counts,
    };
  }
  return {
    text: "$(beaker) Trulic",
    tooltip,
    severity: "idle",
    counts,
  };
}
