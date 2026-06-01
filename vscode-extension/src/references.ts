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
  Uri: string;
  Line: number;
  Character: number;
  Length: number;
  Usage: string;
}

/** Response of trulic/references. */
export interface TrulicReferencesResponse {
  Name: string;
  Kind: string;
  Module: string;
  Container: string;
  Definition: TrulicReference | null;
  References: TrulicReference[];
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

  if (response.Definition) {
    byUsage.set("Definition", [response.Definition]);
  }

  for (const reference of response.References) {
    const list = byUsage.get(reference.Usage) ?? [];
    list.push(reference);
    byUsage.set(reference.Usage, list);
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
  const where = response.Container
    ? `${response.Container}.${response.Name}`
    : response.Name;
  const count = response.References.length;
  const plural = count === 1 ? "reference" : "references";
  return `${where} (${response.Kind}, ${response.Module || "external"}) — ${count} ${plural}`;
}

/** Short display label for one reference: "file.trulic:12:5". */
export function referenceLabel(reference: TrulicReference): string {
  const segments = reference.Uri.split("/");
  const fileName = segments[segments.length - 1] || reference.Uri;
  // Display 1-based positions to match editor gutters
  return `${fileName}:${reference.Line + 1}:${reference.Character + 1}`;
}
