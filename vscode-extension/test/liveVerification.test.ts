import { describe, expect, it } from "vitest";
import {
  ALL_STATES,
  buildDiffUris,
  buildHoverModel,
  codeFenceFor,
  decorationRange,
  diffPayloadId,
  failureValueLines,
  hasDiff,
  HOVER_VALUE_LIMIT,
  LiveDecoration,
  LiveDecorationState,
  obligationSummary,
  OPEN_VERIFY_DIFF_COMMAND,
  resolveDiffContent,
  rowsForTarget,
  shortName,
  STATE_STYLES,
} from "../src/liveVerification";

function row(over: Partial<LiveDecoration> = {}): LiveDecoration {
  return {
    entryName: "F_basic",
    targetFunction: "M.F",
    line: 1,
    column: 1,
    state: "Verified",
    ...over,
  };
}

describe("state styles", () => {
  it("assigns a distinct colour to every one of the seven states", () => {
    const colours = ALL_STATES.map((s) => STATE_STYLES[s].color);
    expect(new Set(colours).size).toBe(ALL_STATES.length);
  });

  it("keeps Unverified and Refused visually distinct (the review bug)", () => {
    expect(STATE_STYLES.Unverified.color).not.toBe(STATE_STYLES.Refused.color);
  });

  it("keeps Sampled visually distinct from Verified", () => {
    expect(STATE_STYLES.Sampled.color).not.toBe(STATE_STYLES.Verified.color);
    expect(STATE_STYLES.Sampled.icon).toBe("sampled");
  });

  it("has a style for every declared state", () => {
    const expected: LiveDecorationState[] = [
      "Unknown", "Running", "Verified", "Sampled", "Failed", "Unverified", "Refused",
    ];
    expect([...ALL_STATES].sort()).toEqual(expected.sort());
  });
});

describe("decorationRange", () => {
  it("anchors at the row column and widens hover to the end of the line", () => {
    expect(decorationRange(row({ line: 8, column: 22 }), 33)).toEqual({
      startLine: 7,
      startCharacter: 21,
      endLine: 7,
      endCharacter: 33,
    });
  });

  it("never narrows endCharacter before startCharacter", () => {
    expect(decorationRange(row({ line: 2, column: 10 }), 4)).toEqual({
      startLine: 1,
      startCharacter: 9,
      endLine: 1,
      endCharacter: 9,
    });
  });
});

describe("hasDiff", () => {
  it("is true only for a Failed row with two different values", () => {
    expect(hasDiff(row({ state: "Failed", expected: "1", actual: "2" }))).toBe(true);
    expect(hasDiff(row({ state: "Failed", expected: "", actual: "2" }))).toBe(true);
    expect(hasDiff(row({ state: "Failed", actual: "2" }))).toBe(false);
    expect(hasDiff(row({ state: "Failed", expected: "1" }))).toBe(false);
    expect(hasDiff(row({ state: "Failed", expected: "2", actual: "2" }))).toBe(false);
    expect(hasDiff(row({ state: "Failed" }))).toBe(false);
    expect(hasDiff(row({ state: "Verified", expected: "1", actual: "2" }))).toBe(false);
  });
});

describe("failureValueLines", () => {
  it("shows each value of a failed row as the server sent it", () => {
    expect(failureValueLines(row({ state: "Failed", expected: "5", actual: "4" }))).toEqual([
      "expected: 5",
      "actual  : 4",
    ]);
    expect(failureValueLines(row({ state: "Failed", expected: "[redacted]", actual: "4" }))).toEqual([
      "expected: [redacted]",
      "actual  : 4",
    ]);
    expect(failureValueLines(row({ state: "Failed", expected: "" }))).toEqual(["expected: "]);
    expect(failureValueLines(row({ state: "Failed" }))).toEqual([]);
  });

  it("cuts a long value and keeps each of its lines", () => {
    const long = "x".repeat(HOVER_VALUE_LIMIT + 1);
    expect(failureValueLines(row({ state: "Failed", actual: long }))).toEqual([
      `actual  : ${"x".repeat(HOVER_VALUE_LIMIT)}…`,
    ]);
    expect(failureValueLines(row({ state: "Failed", expected: "a\nb" }))).toEqual(["expected: a", "b"]);
    const emoji = `${"x".repeat(HOVER_VALUE_LIMIT - 1)}😀y`;
    expect(failureValueLines(row({ state: "Failed", actual: emoji }))).toEqual([
      `actual  : ${"x".repeat(HOVER_VALUE_LIMIT - 1)}😀…`,
    ]);
  });

  it("keeps a value with backticks inside its fence", () => {
    const m = buildHoverModel(
      row({ state: "Failed", expected: "```\n[x](command:evil)", actual: "1" }),
      "file:///a.trulic",
    );
    expect(m.markdown.split("\n\n")[1]).toBe("````\nexpected: ```\n[x](command:evil)\nactual  : 1\n````");
  });
});

describe("buildHoverModel", () => {
  it("leaves a non-diff hover untrusted (no command can run from it)", () => {
    const m = buildHoverModel(row({ state: "Verified" }), "file:///a.trulic");
    expect(m.isTrusted).toBe(false);
    expect(m.commandArgs).toBeUndefined();
  });

  it("trusts ONLY the diff command for a failed row, never the whole body", () => {
    const m = buildHoverModel(
      row({ state: "Failed", expected: "1", actual: "2" }),
      "file:///a.trulic",
    );
    // Scoped trust object, not `true` — source-derived text can't smuggle a
    // different command: link.
    expect(m.isTrusted).toEqual({ enabledCommands: [OPEN_VERIFY_DIFF_COMMAND] });
    expect(m.isTrusted).not.toBe(true);
  });

  it("never embeds the payload in the command args — only entry + id", () => {
    const big = "X".repeat(100_000);
    const m = buildHoverModel(
      row({ state: "Failed", expected: big, actual: `${big}Y` }),
      "file:///a.trulic",
    );
    expect(m.commandArgs).toBeDefined();
    const decoded = JSON.parse(decodeURIComponent(m.commandArgs!));
    expect(decoded).toEqual(["F_basic", diffPayloadId("file:///a.trulic", "F_basic")]);
    // The huge payload must not be anywhere in the command args.
    expect(m.commandArgs!).not.toContain("XXXX");
    expect(m.commandArgs!.length).toBeLessThan(500);
  });

  it("does not crash on markdown-special characters in the message", () => {
    const m = buildHoverModel(
      row({ state: "Failed", shortMessage: "a]b)c", expected: "1", actual: "2" }),
      "file:///a.trulic",
    );
    expect(m.markdown).toContain("a]b)c");
  });

  it("renders the #344 value trace as a fenced code block in the hover", () => {
    const m = buildHoverModel(
      row({ state: "Failed", trace: ["values:", "  amount = 90", "  total = 100"] }),
      "file:///a.trulic",
    );
    expect(m.markdown).toContain("```");
    expect(m.markdown).toContain("amount = 90");
    // No diff payload here, so the hover stays untrusted.
    expect(m.isTrusted).toBe(false);
  });

  it("includes the trace alongside the diff link for a failed row with both", () => {
    const m = buildHoverModel(
      row({ state: "Failed", expected: "100", actual: "90", trace: ["values:", "  amount = 90"] }),
      "file:///a.trulic",
    );
    expect(m.markdown).toContain("amount = 90");
    expect(m.markdown).toContain(`command:${OPEN_VERIFY_DIFF_COMMAND}`);
    expect(m.isTrusted).toEqual({ enabledCommands: [OPEN_VERIFY_DIFF_COMMAND] });
  });

  it("a trace line containing a code fence cannot break out of the block", () => {
    // A value carrying ``` must not close the fence early and inject markdown
    // into a trusted (diff-bearing) hover.
    const m = buildHoverModel(
      row({
        state: "Failed",
        expected: "1",
        actual: "2",
        trace: ["values:", "  s = ```injected [x](command:evil)"],
      }),
      "file:///a.trulic",
    );
    // The opening fence is longer than the embedded run, so the only enabled
    // command remains the diff command — no smuggled command: link.
    expect(m.markdown).toContain("````");
    expect(m.isTrusted).toEqual({ enabledCommands: [OPEN_VERIFY_DIFF_COMMAND] });
  });
});

describe("codeFenceFor", () => {
  it("uses three backticks when the content has no backtick runs", () => {
    expect(codeFenceFor(["values:", "  amount = 90"])).toBe("```");
  });

  it("grows the fence to exceed the longest backtick run in the content", () => {
    expect(codeFenceFor(["a ``` b"])).toBe("````");
    expect(codeFenceFor(["x", "  ````` y"])).toBe("``````");
  });
});

describe("diff URI round-trip", () => {
  it("stores the payload off-URI and resolves both sides by id", () => {
    const id = diffPayloadId("file:///a.trulic", "F_basic");
    const expectedText = "EXPECTED_PAYLOAD_VALUE";
    const actualText = "ACTUAL_PAYLOAD_VALUE";
    const payloads = new Map([[id, { expected: expectedText, actual: actualText }]]);
    const uris = buildDiffUris("F_basic", id);

    // URIs carry only the id, not the payload text.
    expect(uris.expected).not.toContain(expectedText);
    expect(uris.actual).not.toContain(actualText);

    const parse = (u: string) => {
      const url = new URL(u);
      return { path: url.pathname, query: url.search.replace(/^\?/, "") };
    };
    const e = parse(uris.expected);
    const a = parse(uris.actual);
    expect(resolveDiffContent(e.path, e.query, payloads)).toBe(expectedText);
    expect(resolveDiffContent(a.path, a.query, payloads)).toBe(actualText);
  });

  it("returns empty string for an unknown id (evicted/missing payload)", () => {
    const uris = buildDiffUris("F", "missing-id");
    const url = new URL(uris.expected);
    expect(resolveDiffContent(url.pathname, url.search.replace(/^\?/, ""), new Map())).toBe("");
  });

  it("round-trips entry names with URI-special characters", () => {
    const id = diffPayloadId("file:///a.trulic", "F Case#1/2");
    const payloads = new Map([[id, { expected: "exp", actual: "act" }]]);
    const uris = buildDiffUris("F Case#1/2", id);
    const url = new URL(uris.expected);
    expect(resolveDiffContent(url.pathname, url.search.replace(/^\?/, ""), payloads)).toBe("exp");
  });
});

describe("obligation matching", () => {
  const decorationsByUri = new Map<string, LiveDecoration[]>([
    ["file:///a.trulic", [row({ targetFunction: "M.F", entryName: "F_a" }), row({ targetFunction: "check:M.F", entryName: "type_F_a" })]],
    ["file:///b.trulic", [row({ targetFunction: "Other.M.F", entryName: "OF_a" }), row({ targetFunction: "check:Other.M.F", entryName: "type_OF_a" })]],
  ]);

  it.each([
    ["M.F", ["F_a"]],
    ["check:M.F", ["type_F_a"]],
    ["Other.M.F", ["OF_a"]],
    ["check:Other.M.F", ["type_OF_a"]],
  ])("matches the exact owner %s", (target, expected) => {
    expect(rowsForTarget(decorationsByUri, target as string).map((r) => r.entryName)).toEqual(expected);
  });

  it("returns nothing for an unknown target", () => {
    expect(rowsForTarget(decorationsByUri, "Z.Q")).toEqual([]);
  });

  it("shortName strips the module qualifier", () => {
    expect(shortName("Some.Module.F")).toBe("F");
    expect(shortName("check:Some.Module.F")).toBe("F");
    expect(shortName("F")).toBe("F");
  });

  it("obligationSummary lists each row's state and entry", () => {
    const summary = obligationSummary([
      row({ state: "Failed", entryName: "F_a", shortMessage: "boom" }),
      row({ state: "Verified", entryName: "F_b" }),
    ]);
    expect(summary).toContain("Failed");
    expect(summary).toContain("F_a — boom");
    expect(summary).toContain("Verified");
    expect(summary).toContain("F_b");
  });
});
