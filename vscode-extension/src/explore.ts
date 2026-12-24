// Pure, vscode-free protocol and presentation helpers for on-demand rule
// exploration (`trulic/explore`).

export const TRULIC_EXPLORE_METHOD = "trulic/explore";
export const EXPLORE_RULE_COMMAND = "trulic.exploreRule";

export interface TrulicExploreResponse {
  readonly target: string;
  readonly functionName: string;
  readonly summary: string;
  readonly stop: string;
  readonly checked: number;
  readonly excluded: number;
  readonly lost: number;
  readonly withheld: boolean;
  readonly defect?: string;
  readonly sampleInput?: string;
  readonly reason?: string;
  readonly elapsedMs: number;
  readonly buildFindings: readonly string[];
}

const optString = (value: unknown): string | undefined =>
  typeof value === "string" ? value : undefined;

/** Decode a `trulic/explore` response from the server. Returns null on null or
 *  an unknown shape without throwing. */
export function decodeExploreResponse(raw: unknown): TrulicExploreResponse | null {
  if (raw === null || raw === undefined || typeof raw !== "object") return null;
  const obj = raw as Record<string, unknown>;
  if (
    typeof obj.target !== "string" ||
    typeof obj.functionName !== "string" ||
    typeof obj.summary !== "string" ||
    typeof obj.stop !== "string" ||
    typeof obj.checked !== "number" ||
    typeof obj.excluded !== "number" ||
    typeof obj.lost !== "number" ||
    typeof obj.withheld !== "boolean" ||
    typeof obj.elapsedMs !== "number"
  ) {
    return null;
  }
  const buildFindings =
    Array.isArray(obj.buildFindings) && obj.buildFindings.every((line) => typeof line === "string")
      ? (obj.buildFindings as string[])
      : [];
  return {
    target: obj.target,
    functionName: obj.functionName,
    summary: obj.summary,
    stop: obj.stop,
    checked: obj.checked,
    excluded: obj.excluded,
    lost: obj.lost,
    withheld: obj.withheld,
    defect: obj.withheld ? undefined : optString(obj.defect),
    sampleInput: obj.withheld ? undefined : optString(obj.sampleInput),
    reason: obj.withheld ? undefined : optString(obj.reason),
    elapsedMs: obj.elapsedMs,
    buildFindings,
  };
}

/** Multi-line report written to the Trulic Output Channel. */
export function formatExploreOutput(response: TrulicExploreResponse): string {
  const lines = [
    `Exploration — ${response.target} (${response.elapsedMs.toFixed(1)} ms):`,
    `  ${response.summary}`,
  ];
  if (!response.withheld && response.defect) {
    lines.push(`  Possible defect: ${response.defect}`);
    if (response.sampleInput) {
      lines.push(`  Input: ${response.sampleInput}`);
    }
  }
  if (response.buildFindings.length > 0) {
    lines.push("  Build exploration:");
    for (const finding of response.buildFindings) {
      lines.push(`    ${finding}`);
    }
  }
  return lines.join("\n");
}

/** Crisp notification toast summarizing the exploration run. */
export function exploreNotification(
  response: TrulicExploreResponse,
): { level: "warning" | "info"; message: string } {
  if (response.withheld) {
    return {
      level: "info",
      message: `${response.functionName}: exploration evidence withheld (${response.checked} checked).`,
    };
  }
  if (response.defect) {
    const at = response.sampleInput ? ` on ${response.sampleInput}` : "";
    return {
      level: "warning",
      message: `${response.functionName}: possible ${response.defect}${at} — confirm with \`trulic compile\`.`,
    };
  }
  return {
    level: "info",
    message: `${response.functionName}: ${response.checked} inputs checked, no defect found (${response.elapsedMs.toFixed(0)} ms).`,
  };
}
