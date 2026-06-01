import { describe, expect, it } from "vitest";
import {
  groupReferences,
  referenceLabel,
  referencesTitle,
  TrulicReference,
  TrulicReferencesResponse,
  USAGE_GROUP_ORDER,
  usageLabel,
} from "../src/references";
import {
  buildExtractFunctionArgs,
  buildExtractTypeArgs,
  buildMoveArgs,
  moveTargetModuleName,
  newModuleUriNextTo,
  validateModuleName,
  validateUpperIdentifier,
} from "../src/refactorCommands";

function ref(over: Partial<TrulicReference> = {}): TrulicReference {
  return {
    Uri: "file:///project/Orders.trulic",
    Line: 11,
    Character: 4,
    Length: 5,
    Usage: "TypePosition",
    ...over,
  };
}

function response(over: Partial<TrulicReferencesResponse> = {}): TrulicReferencesResponse {
  return {
    Name: "Money",
    Kind: "Type",
    Module: "Refs.Lib",
    Container: "",
    Definition: ref({ Usage: "Definition", Line: 2 }),
    References: [
      ref({ Usage: "TypePosition", Line: 5 }),
      ref({ Usage: "TypePosition", Line: 9 }),
      ref({ Usage: "Import", Line: 2 }),
      ref({ Usage: "InVerify", Line: 20 }),
    ],
    ...over,
  };
}

describe("groupReferences", () => {
  it("groups references by usage kind with the definition first", () => {
    const groups = groupReferences(response());

    expect(groups[0].usage).toBe("Definition");
    expect(groups[0].references).toHaveLength(1);

    const usages = groups.map((g) => g.usage);
    expect(usages).toEqual(["Definition", "TypePosition", "InVerify", "Import"]);
  });

  it("counts every reference exactly once across groups", () => {
    const result = response();
    const groups = groupReferences(result);

    const total = groups.reduce((n, g) => n + g.references.length, 0);
    // definition + 4 references
    expect(total).toBe(1 + result.References.length);
  });

  it("omits empty groups", () => {
    const groups = groupReferences(response({ References: [], Definition: null }));
    expect(groups).toHaveLength(0);
  });

  it("handles definition-less symbols (fulfills IDs)", () => {
    const groups = groupReferences(
      response({
        Name: "SPEC-001",
        Kind: "FulfillsId",
        Module: "",
        Definition: null,
        References: [ref({ Usage: "Fulfills", Line: 4 }), ref({ Usage: "Fulfills", Line: 13 })],
      }),
    );

    expect(groups).toHaveLength(1);
    expect(groups[0].usage).toBe("Fulfills");
    expect(groups[0].references).toHaveLength(2);
  });

  it("keeps unknown usage kinds visible (forward compatibility)", () => {
    const groups = groupReferences(
      response({ References: [ref({ Usage: "SomeFutureKind" })], Definition: null }),
    );

    expect(groups).toHaveLength(1);
    expect(groups[0].usage).toBe("SomeFutureKind");
  });

  it("orders groups by the canonical display order", () => {
    const shuffled = response({
      References: [
        ref({ Usage: "Fulfills" }),
        ref({ Usage: "TypePosition" }),
        ref({ Usage: "Import" }),
        ref({ Usage: "InPattern" }),
      ],
      Definition: null,
    });

    const groups = groupReferences(shuffled);
    const order = groups.map((g) => g.usage);
    const expectedOrder = USAGE_GROUP_ORDER.filter((u) => order.includes(u));
    expect(order).toEqual(expectedOrder);
  });
});

describe("labels", () => {
  it("has a label for every canonical usage kind", () => {
    for (const usage of USAGE_GROUP_ORDER) {
      expect(usageLabel(usage)).toBeTruthy();
      expect(usageLabel(usage)).not.toBe("");
    }
  });

  it("builds a title naming the symbol, kind, module, and count", () => {
    expect(referencesTitle(response())).toBe("Money (Type, Refs.Lib) — 4 references");
  });

  it("titles container-scoped symbols with their container", () => {
    const title = referencesTitle(
      response({ Name: "Total", Container: "Order", Kind: "Field", References: [ref()] }),
    );
    expect(title).toBe("Order.Total (Field, Refs.Lib) — 1 reference");
  });

  it("labels references with file name and 1-based position", () => {
    expect(referenceLabel(ref({ Line: 11, Character: 4 }))).toBe("Orders.trulic:12:5");
  });
});

describe("refactor command arguments", () => {
  it("validates uppercase identifiers", () => {
    expect(validateUpperIdentifier("ValidName")).toBeUndefined();
    expect(validateUpperIdentifier("lowercase")).toBeTruthy();
    expect(validateUpperIdentifier("Has Space")).toBeTruthy();
    expect(validateUpperIdentifier("")).toBeTruthy();
  });

  it("validates dotted module names per segment", () => {
    expect(validateModuleName("Acme.Orders")).toBeUndefined();
    expect(validateModuleName("Acme.orders")).toBeTruthy();
    expect(validateModuleName("")).toBeTruthy();
  });

  it("extracts module names as move targets but excludes extern modules", () => {
    expect(moveTargetModuleName("module Acme.Orders\n\nshape X {}")).toBe("Acme.Orders");
    expect(moveTargetModuleName('extern module Acme.Native impl "N.cs"\n')).toBeNull();
    expect(moveTargetModuleName("// just a comment\n")).toBeNull();
    expect(moveTargetModuleName("")).toBeNull();
  });

  it("places a new module file next to the source file", () => {
    expect(newModuleUriNextTo("file:///project/src/Orders.trulic", "Acme.Shipping")).toBe(
      "file:///project/src/Shipping.trulic",
    );
  });

  it("builds move args with optional new module uri", () => {
    expect(buildMoveArgs("file:///a.trulic", 2, 0, "Acme.B")).toEqual([
      "file:///a.trulic",
      2,
      0,
      "Acme.B",
    ]);
    expect(buildMoveArgs("file:///a.trulic", 2, 0, "Acme.B", "file:///B.trulic")).toEqual([
      "file:///a.trulic",
      2,
      0,
      "Acme.B",
      "file:///B.trulic",
    ]);
  });

  it("builds extract args in server argument order", () => {
    expect(buildExtractTypeArgs("file:///a.trulic", 3, 2, "Validated")).toEqual([
      "file:///a.trulic",
      3,
      2,
      "Validated",
    ]);
    expect(
      buildExtractFunctionArgs("file:///a.trulic", 5, 9, 5, 30, "Helper"),
    ).toEqual(["file:///a.trulic", 5, 9, 5, 30, "Helper"]);
  });
});
