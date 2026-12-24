import { describe, expect, it } from "vitest";
import {
  decodeExploreResponse,
  exploreNotification,
  formatExploreOutput,
  TrulicExploreResponse,
} from "../src/explore";

function sampleResponse(over: Partial<TrulicExploreResponse> = {}): TrulicExploreResponse {
  return {
    target: "Shop.Fees.Fee",
    functionName: "Fee",
    summary: "Local evaluator · Exhausted, 16 checked, 0 excluded, 0 lost",
    stop: "Exhausted",
    checked: 16,
    excluded: 0,
    lost: 0,
    withheld: false,
    elapsedMs: 12.4,
    buildFindings: [],
    ...over,
  };
}

describe("decodeExploreResponse", () => {
  it("decodes a valid server payload and strips null optionals", () => {
    const decoded = decodeExploreResponse({
      target: "Shop.Fees.Fee",
      functionName: "Fee",
      summary: "Local evaluator · Budget, 24 checked, 0 excluded, 0 lost",
      stop: "Budget",
      checked: 24,
      excluded: 0,
      lost: 0,
      withheld: false,
      defect: "ArithmeticOverflow",
      sampleInput: "(n: 9223372036854775807)",
      reason: null,
      elapsedMs: 4.2,
      buildFindings: ["Draft `(21) == ___`"],
    });
    expect(decoded).toEqual({
      target: "Shop.Fees.Fee",
      functionName: "Fee",
      summary: "Local evaluator · Budget, 24 checked, 0 excluded, 0 lost",
      stop: "Budget",
      checked: 24,
      excluded: 0,
      lost: 0,
      withheld: false,
      defect: "ArithmeticOverflow",
      sampleInput: "(n: 9223372036854775807)",
      reason: undefined,
      elapsedMs: 4.2,
      buildFindings: ["Draft `(21) == ___`"],
    });
  });

  it("never keeps defect or sampleInput when withheld is true", () => {
    const decoded = decodeExploreResponse({
      ...sampleResponse(),
      withheld: true,
      defect: "secret",
      sampleInput: "(987654)",
      reason: "secret-reason",
    });
    expect(decoded?.withheld).toBe(true);
    expect(decoded?.defect).toBeUndefined();
    expect(decoded?.sampleInput).toBeUndefined();
    expect(decoded?.reason).toBeUndefined();
  });

  it("returns null for null or invalid shapes", () => {
    expect(decodeExploreResponse(null)).toBeNull();
    expect(decodeExploreResponse({ Target: "PascalCase" })).toBeNull();
  });
});

describe("formatExploreOutput and exploreNotification", () => {
  it("formats a clean run as info", () => {
    const res = sampleResponse();
    expect(formatExploreOutput(res)).toContain("Shop.Fees.Fee (12.4 ms)");
    expect(exploreNotification(res)).toEqual({
      level: "info",
      message: "Fee: 16 inputs checked, no defect found (12 ms).",
    });
  });

  it("formats a possible defect as warning with input and build findings", () => {
    const res = sampleResponse({
      defect: "ArithmeticOverflow",
      sampleInput: "(n: 9223372036854775807)",
      buildFindings: ["Build exploration · rule · checked"],
    });
    const out = formatExploreOutput(res);
    expect(out).toContain("Possible defect: ArithmeticOverflow");
    expect(out).toContain("Input: (n: 9223372036854775807)");
    expect(out).toContain("Build exploration · rule · checked");
    expect(exploreNotification(res)).toEqual({
      level: "warning",
      message: "Fee: possible ArithmeticOverflow on (n: 9223372036854775807) — confirm with `trulic compile`.",
    });
  });

  it("formats a withheld run without revealing details", () => {
    const res = sampleResponse({ withheld: true, checked: 8 });
    expect(exploreNotification(res)).toEqual({
      level: "info",
      message: "Fee: exploration evidence withheld (8 checked).",
    });
  });
});
