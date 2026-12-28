// -------------------------------------------------------------------------
// Trulic References — vscode-free logic for the "Trulic References" tree
// view, backed by the custom trulic/references LSP request. The view groups
// results by usage kind (definition, type position, in verify, ...), which
// the standard Shift+F12 peek cannot do.
// -------------------------------------------------------------------------

/** Custom LSP request method (mirrors TrulicReferencesMethod.Name on the server). */
export const TRULIC_REFERENCES_METHOD = "trulic/references";

/** Client command that runs a grouped references query for the current cursor. */
export const FIND_REFERENCES_COMMAND = "trulic.findAllReferences";

/** One reference on the wire. Positions are 0-based (LSP convention). */
export interface TrulicReference {
  uri: string;
  line: number;
  character: number;
  length: number;
  usage: string;
}

/** Response of trulic/references. */
export interface TrulicReferencesResponse {
  name: string;
  kind: string;
  module: string;
  container: string;
  definition: TrulicReference | null;
  references: TrulicReference[];
}

function decodeReference(raw: unknown): TrulicReference | undefined {
  const item = raw as Record<string, unknown> | null;
  return typeof item?.uri === "string" &&
    typeof item.line === "number" &&
    typeof item.character === "number" &&
    typeof item.length === "number" &&
    typeof item.usage === "string"
    ? { uri: item.uri, line: item.line, character: item.character, length: item.length, usage: item.usage }
    : undefined;
}

/** The response of `trulic/references` as the server writes it, in camelCase.
 *  Null when the server found no symbol or sent another shape; a reference of
 *  another shape is left out. */
export function decodeReferences(raw: unknown): TrulicReferencesResponse | null {
  const response = raw as Record<string, unknown> | null;
  if (
    typeof response?.name !== "string" ||
    typeof response.kind !== "string" ||
    !Array.isArray(response.references)
  ) {
    return null;
  }
  return {
    name: response.name,
    kind: response.kind,
    module: typeof response.module === "string" ? response.module : "",
    container: typeof response.container === "string" ? response.container : "",
    definition: decodeReference(response.definition) ?? null,
    references: response.references
      .map(decodeReference)
      .filter((reference): reference is TrulicReference => reference !== undefined),
  };
}

/** Human-readable group labels per usage kind, in display order. */
export const USAGE_GROUP_ORDER: readonly string[] = [
  "Definition",
  "TypePosition",
  "ValuePosition",
  "InPattern",
  "InWith",
  "InVerify",
  "Import",
  "DecisionTarget",
  "DecisionCitation",
  "DecisionQualifier",
  "TagUse",
  "Fulfills",
];

const USAGE_LABELS: Record<string, string> = {
  Definition: "Definition",
  TypePosition: "Type positions",
  ValuePosition: "Value positions",
  InPattern: "In patterns",
  InWith: "In with-expressions",
  InVerify: "In verify blocks",
  Import: "Imports",
  DecisionTarget: "Decision targets",
  DecisionCitation: "Decision citations",
  DecisionQualifier: "Decision qualifiers",
  TagUse: "Tag applications",
  Fulfills: "Fulfilled by",
};

export function usageLabel(usage: string): string {
  return USAGE_LABELS[usage] ?? usage;
}

/** A group node in the tree: one usage kind and its references. */
export interface ReferenceGroup {
  usage: string;
  label: string;
  references: TrulicReference[];
}

/**
 * Groups a references response by usage kind in display order. The definition
 * (when present) becomes its own single-entry group at the top.
 */
export function groupReferences(response: TrulicReferencesResponse): ReferenceGroup[] {
  const byUsage = new Map<string, TrulicReference[]>();

  if (response.definition) {
    byUsage.set("Definition", [response.definition]);
  }

  for (const reference of response.references) {
    const list = byUsage.get(reference.usage) ?? [];
    list.push(reference);
    byUsage.set(reference.usage, list);
  }

  const groups: ReferenceGroup[] = [];
  for (const usage of USAGE_GROUP_ORDER) {
    const references = byUsage.get(usage);
    if (references && references.length > 0) {
      groups.push({ usage, label: usageLabel(usage), references });
    }
  }

  // Any usage kind the client doesn't know yet still shows up (forward compat)
  for (const [usage, references] of byUsage) {
    if (!USAGE_GROUP_ORDER.includes(usage)) {
      groups.push({ usage, label: usageLabel(usage), references });
    }
  }

  return groups;
}

/** Tree view title for a query result, e.g. "Money (Type, Refs.Lib) — 6 references". */
export function referencesTitle(response: TrulicReferencesResponse): string {
  const where = response.container
    ? `${response.container}.${response.name}`
    : response.name;
  const count = response.references.length;
  const plural = count === 1 ? "reference" : "references";
  const origin = response.kind === "Module" ? "" : `, ${response.module || "external"}`;
  return `${where} (${response.kind}${origin}) — ${count} ${plural}`;
}

/** The 0-based range that opening a reference selects: the name it points at. */
export function referenceSelection(reference: TrulicReference): {
  line: number;
  start: number;
  end: number;
} {
  return {
    line: reference.line,
    start: reference.character,
    end: reference.character + reference.length,
  };
}

/** Short display label for one reference: "file.trulic:12:5". */
export function referenceLabel(reference: TrulicReference): string {
  const segments = reference.uri.split("/");
  const fileName = segments[segments.length - 1] || reference.uri;
  // Display 1-based positions to match editor gutters
  return `${fileName}:${reference.line + 1}:${reference.character + 1}`;
}
