// The extension's decoders against what the language server writes. The
// fixture is generated from a running server by the LSP test suite, so a change
// on either side of the wire turns one of the two suites red.
import { readFileSync } from "node:fs";
import { join } from "node:path";
import { describe, expect, it } from "vitest";
import {
  ALL_STATES,
  buildHoverModel,
  decodeLiveDecorations,
  decorationPosition,
  diffPayload,
  LiveDecoration,
  LiveDecorationsParams,
} from "../src/liveVerification";
import {
  decodeReferences,
  groupReferences,
  referenceLabel,
  referenceSelection,
  referencesTitle,
} from "../src/references";

const wire = JSON.parse(
  readFileSync(join(__dirname, "fixtures", "wire", "server-payloads.json"), "utf-8"),
) as {
  sources: Record<string, string>;
  liveDecorations: Record<"verified" | "failed" | "repaired" | "protectedFailed" | "closed", unknown>;
  everyState: unknown;
  references: unknown;
  noSymbol: unknown;
};

const CALC = "file:///ws/Calc.trulic";

function decoded(raw: unknown): LiveDecorationsParams {
  const params = decodeLiveDecorations(raw);
  expect(params).toBeDefined();
  return params!;
}

function byEntry(raw: unknown): Map<string, LiveDecoration> {
  return new Map(decoded(raw).decorations.map((row) => [row.entryName, row]));
}

function verified(entryName: string, targetFunction: string, line: number, column: number): LiveDecoration {
  return {
    entryName, targetFunction, line, column, state: "Verified",
    shortMessage: undefined, expected: undefined, actual: undefined, trace: undefined,
  };
}

describe("trulic/liveDecorations from the server", () => {
  it("decodes every state by its name", () => {
    const states = decoded(wire.everyState).decorations.map((row) => row.state);
    expect(states).toEqual(["Unknown", "Running", "Verified", "Sampled", "Failed", "Unverified", "Refused"]);
    expect([...states].sort()).toEqual([...ALL_STATES].sort());
  });

  it("reads a state this client does not know as Unknown", () => {
    const raw = structuredClone(wire.everyState) as { decorations: Record<string, unknown>[] };
    raw.decorations[0].state = "Pending";
    raw.decorations[1].state = 3;
    raw.decorations[2].state = null;
    const states = decoded(raw).decorations.map((row) => row.state);
    expect(states).toEqual(["Unknown", "Unknown", "Unknown", "Sampled", "Failed", "Unverified", "Refused"]);
  });

  it("turns each null into an absent value", () => {
    expect(decoded(wire.liveDecorations.verified)).toEqual({
      uri: CALC,
      decorations: [verified("Double_doubles", "Calc.Double", 8, 22), verified("Id_secret", "Calc.Id", 14, 21)],
    });
  });

  it("places a row on its verify row", () => {
    const lines = wire.sources[CALC].split("\n");
    const at = (row: LiveDecoration) => {
      const { line, character } = decorationPosition(row);
      return lines[line].slice(character);
    };
    const rows = byEntry(wire.liveDecorations.verified);
    expect(at(rows.get("Double_doubles")!)).toBe("(2) == 4 }");
    expect(at(rows.get("Id_secret")!)).toBe("(987654) == 987654 }");
  });

  it("offers the diff of a failed row and a hover that links to it", () => {
    const rows = byEntry(wire.liveDecorations.failed);
    const failed = rows.get("Double_doubles")!;
    expect(failed.state).toBe("Failed");
    expect(diffPayload(failed)).toEqual({ expected: "5", actual: "4" });
    const hover = buildHoverModel(failed, CALC);
    const args = encodeURIComponent(JSON.stringify(["Double_doubles", `${CALC}::Double_doubles`]));
    expect(hover).toEqual({
      markdown: [
        '**Failed** — Double "doubles" row 1 (n = 2)',
        "```\nexpected: 5\nactual  : 4\n```",
        `[Show expected/actual diff](command:trulic.openVerifyDiff?${args})`,
      ].join("\n\n"),
      commandArgs: args,
      isTrusted: { enabledCommands: ["trulic.openVerifyDiff"] },
    });
    expect(diffPayload(rows.get("Id_secret")!)).toBeUndefined();
  });

  it("drops the diff when the row is repaired", () => {
    for (const row of decoded(wire.liveDecorations.repaired).decorations) {
      expect(row.state).toBe("Verified");
      expect(diffPayload(row)).toBeUndefined();
      expect(buildHoverModel(row, CALC)).toEqual({ markdown: "**Verified**", isTrusted: false });
    }
  });

  it("shows a failed protected row without its values or a diff", () => {
    expect(JSON.stringify(wire.liveDecorations.protectedFailed)).not.toContain("987654");
    const row = byEntry(wire.liveDecorations.protectedFailed).get("Id_secret")!;
    expect(row).toMatchObject({ state: "Failed", expected: "[redacted]", actual: "[redacted]" });
    expect(diffPayload(row)).toBeUndefined();
    expect(buildHoverModel(row, CALC)).toEqual({
      markdown: '**Failed** — Id "secret" row 1 ([redacted])\n\n```\nexpected: [redacted]\nactual  : [redacted]\n```',
      isTrusted: false,
    });
  });

  it("clears the document when it closes", () => {
    expect(decoded(wire.liveDecorations.closed)).toEqual({ uri: CALC, decorations: [] });
  });

  it("refuses the earlier PascalCase shape instead of throwing", () => {
    expect(decodeLiveDecorations({ Uri: CALC, Decorations: [] })).toBeUndefined();
    expect(decodeLiveDecorations(null)).toBeUndefined();
  });
});

describe("trulic/references from the server", () => {
  const selected = (reference: { uri: string; line: number; character: number; length: number }) => {
    const { line, start, end } = referenceSelection(reference);
    return wire.sources[reference.uri].split("\n")[line].slice(start, end);
  };

  it("groups the definition, the import, and each call", () => {
    const response = decodeReferences(wire.references)!;
    expect(referencesTitle(response)).toBe("Double (Function, Calc) — 3 references");
    expect(
      groupReferences(response).map((group) => [group.label, group.references.map(referenceLabel)]),
    ).toEqual([
      ["Definition", ["Calc.trulic:5:6"]],
      ["Value positions", ["Bill.trulic:6:10", "Bill.trulic:6:17"]],
      ["Imports", ["Bill.trulic:3:15"]],
    ]);
  });

  it("selects the name at each 0-based location", () => {
    const response = decodeReferences(wire.references)!;
    const all = [response.definition!, ...response.references];
    expect(all.map((reference) => [reference.line, reference.character])).toEqual([
      [4, 5], [2, 14], [5, 9], [5, 16],
    ]);
    expect(all.map(selected)).toEqual(["Double", "Double", "Double", "Double"]);
  });

  it("reads no symbol as an empty result", () => {
    expect(wire.noSymbol).toBeNull();
    expect(decodeReferences(wire.noSymbol)).toBeNull();
  });

  it("refuses the earlier PascalCase shape instead of throwing", () => {
    expect(decodeReferences({ Name: "Double", Kind: "Function", References: [] })).toBeNull();
  });
});
