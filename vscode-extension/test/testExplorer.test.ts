import { describe, expect, it } from "vitest";
import { ALL_STATES, LiveDecoration, LiveDecorationState } from "../src/liveVerification";
import {
  caseLabel,
  fileNameFromUri,
  groupDecorationsForExplorer,
  mapStateToTestOutcome,
  summarizeStatusBar,
} from "../src/testExplorer";

function row(over: Partial<LiveDecoration> = {}): LiveDecoration {
  return {
    entryName: "Fee_basic",
    targetFunction: "Shop.Fees.Fee",
    line: 5,
    column: 3,
    state: "Verified",
    ...over,
  };
}

describe("groupDecorationsForExplorer", () => {
  it("groups rows by target function and strips redundant prefixes in case labels", () => {
    const tree = groupDecorationsForExplorer("file:///ws/Fees.trulic", [
      row({ entryName: "forall_Fee_nonneg", targetFunction: "Shop.Fees.Fee", line: 10 }),
      row({ entryName: "Fee_low", targetFunction: "Shop.Fees.Fee", line: 6 }),
      row({ entryName: "type_Rate_bounds", targetFunction: "check:Shop.Fees.Rate", line: 2 }),
    ]);

    expect(tree.id).toBe("file:file:///ws/Fees.trulic");
    expect(tree.label).toBe("Fees.trulic");
    expect(tree.targets.map((t) => [t.label, t.cases.map((c) => c.label)])).toEqual([
      ["Rate", ["bounds"]],
      ["Fee", ["low", "forall: nonneg"]],
    ]);
  });

  it("formats caseLabel and fileNameFromUri safely", () => {
    expect(fileNameFromUri("file:///a/b/My%20Rules.trulic")).toBe("My Rules.trulic");
    expect(caseLabel(row({ entryName: "Other", targetFunction: "M.F" }))).toBe("Other");
  });
});

describe("mapStateToTestOutcome", () => {
  it("maps every single LiveDecorationState exhaustively", () => {
    const expectedKinds: Record<LiveDecorationState, string> = {
      Unknown: "enqueued",
      Running: "started",
      Verified: "passed",
      Sampled: "passed",
      Failed: "failed",
      Unverified: "errored",
      Refused: "errored",
    };

    expect(Object.keys(expectedKinds).sort()).toEqual([...ALL_STATES].sort());

    for (const state of ALL_STATES) {
      const outcome = mapStateToTestOutcome(row({ state, shortMessage: `msg-${state}` }));
      expect(outcome.kind).toBe(expectedKinds[state]);
    }
  });

  it("passes expected/actual diff for disclosable failures and withholds redacted ones", () => {
    const shown = mapStateToTestOutcome(row({
      state: "Failed",
      shortMessage: "mismatch",
      expected: "12",
      actual: "5",
      trace: ["values:", "  n = 21"],
    }));
    expect(shown).toEqual({
      kind: "failed",
      message: "mismatch\nvalues:\n  n = 21",
      expected: "12",
      actual: "5",
    });

    const redacted = mapStateToTestOutcome(row({
      state: "Failed",
      shortMessage: "secret mismatch",
      expected: "[redacted]",
      actual: "[redacted]",
    }));
    expect(redacted).toEqual({
      kind: "failed",
      message: "secret mismatch\nexpected: [redacted]\nactual: [redacted]",
      expected: undefined,
      actual: undefined,
    });
  });
});

describe("summarizeStatusBar", () => {
  const uri = "file:///ws/A.trulic";

  it("reports exact priority order across Running, Failed, Unverified/Refused, Sampled, Verified, and Idle", () => {
    expect(summarizeStatusBar(new Map()).severity).toBe("idle");

    const verified = summarizeStatusBar(new Map([[uri, [row({ state: "Verified" }), row({ state: "Verified" })]]]), uri);
    expect(verified.severity).toBe("ok");
    expect(verified.text).toBe("$(check) Trulic: 2 verified");
    expect(verified.counts.Verified).toBe(2);

    const sampled = summarizeStatusBar(new Map([[uri, [row({ state: "Verified" }), row({ state: "Sampled" })]]]), uri);
    expect(sampled.severity).toBe("sampled");
    expect(sampled.text).toBe("$(beaker) Trulic: 1 verified · 1 sampled");
    expect(sampled.counts.Sampled).toBe(1);

    const warn = summarizeStatusBar(new Map([[uri, [row({ state: "Unverified" }), row({ state: "Refused" })]]]), uri);
    expect(warn.severity).toBe("warning");
    expect(warn.text).toBe("$(warning) Trulic: 1 unverified · 1 refused");

    const failed = summarizeStatusBar(new Map([[uri, [row({ state: "Verified" }), row({ state: "Failed" })]]]), uri);
    expect(failed.severity).toBe("error");
    expect(failed.text).toBe("$(error) Trulic: 1 failed");

    const running = summarizeStatusBar(new Map([[uri, [row({ state: "Failed" }), row({ state: "Running" })]]]), uri);
    expect(running.severity).toBe("running");
    expect(running.text).toBe("$(sync~spin) Trulic: verifying (1)");
  });

  it("aggregates across workspace when active editor has no rows", () => {
    const map = new Map<string, LiveDecoration[]>([
      ["file:///ws/A.trulic", [row({ state: "Verified" })]],
      ["file:///ws/B.trulic", [row({ state: "Sampled" })]],
    ]);
    const model = summarizeStatusBar(map, "file:///ws/Other.trulic");
    expect(model.text).toBe("$(beaker) Trulic: 1 verified · 1 sampled");
    expect(model.tooltip).toContain("workspace");
  });
});
