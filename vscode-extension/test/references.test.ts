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
  promptDecision,
  validateDecisionName,
  buildExtractFunctionArgs,
  buildExtractTypeArgs,
  buildMoveArgs,
  moveTargetModuleName,
  newModuleUriNextTo,
  validateModuleName,
  validateUpperIdentifier,
} from "../src/refactorCommands";

describe("extract to decision record", () => {
  it.each([undefined, "12", "Rate"])("forwards the selected name and original version for %s", async name => {
    const commands: unknown[][] = [];
    await promptDecision("file:///a.trulic", 2, 8, 7, "12", async value => {
      expect(value).toBe("12");
      return name;
    }, async (...args) => commands.push(args));
    expect(commands).toEqual(name ? [["trulic.extractDecision", "file:///a.trulic", 2, 8, 7, name]] : []);
  });

  it("accepts a number or a local name", () => {
    expect(["1", "Rate", "År"].map(validateDecisionName)).toEqual([undefined, undefined, undefined]);
    for (const name of ["", "0", "03", "lower", "Other.Rate", "Some", "None", "Option", "Result", "List", "Map", "Fee__Body", "Fee__Impl"]) expect(validateDecisionName(name)).toBeDefined();
  });
});

function ref(over: Partial<TrulicReference> = {}): TrulicReference {
  return {
    uri: "file:///project/Orders.trulic",
    line: 11,
    character: 4,
    length: 5,
    usage: "TypePosition",
    ...over,
  };
}

function response(over: Partial<TrulicReferencesResponse> = {}): TrulicReferencesResponse {
  return {
    name: "Money",
    kind: "Type",
    module: "Refs.Lib",
    container: "",
    definition: ref({ usage: "Definition", line: 2 }),
    references: [
      ref({ usage: "TypePosition", line: 5 }),
      ref({ usage: "TypePosition", line: 9 }),
      ref({ usage: "Import", line: 2 }),
      ref({ usage: "InVerify", line: 20 }),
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
    expect(total).toBe(1 + result.references.length);
  });

  it("omits empty groups", () => {
    const groups = groupReferences(response({ references: [], definition: null }));
    expect(groups).toHaveLength(0);
  });

  it("handles definition-less symbols (fulfills IDs)", () => {
    const groups = groupReferences(
      response({
        name: "SPEC-001",
        kind: "FulfillsId",
        module: "",
        definition: null,
        references: [ref({ usage: "Fulfills", line: 4 }), ref({ usage: "Fulfills", line: 13 })],
      }),
    );

    expect(groups).toHaveLength(1);
    expect(groups[0].usage).toBe("Fulfills");
    expect(groups[0].references).toHaveLength(2);
  });

  it("keeps unknown usage kinds visible (forward compatibility)", () => {
    const groups = groupReferences(
      response({ references: [ref({ usage: "SomeFutureKind" })], definition: null }),
    );

    expect(groups).toHaveLength(1);
    expect(groups[0].usage).toBe("SomeFutureKind");
  });

  it("orders groups by the canonical display order", () => {
    const shuffled = response({
      references: [
        ref({ usage: "Fulfills" }),
        ref({ usage: "TypePosition" }),
        ref({ usage: "Import" }),
        ref({ usage: "InPattern" }),
      ],
      definition: null,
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

  it("shows a module by its full name without an external label", () => {
    const title = referencesTitle(response({ kind: "Module", name: "Shop.east.Rates", module: "" }));
    expect(title).toBe("Shop.east.Rates (Module) — 4 references");
  });

  it("titles container-scoped symbols with their container", () => {
    const title = referencesTitle(
      response({ name: "Total", container: "Order", kind: "Field", references: [ref()] }),
    );
    expect(title).toBe("Order.Total (Field, Refs.Lib) — 1 reference");
  });

  it("labels references with file name and 1-based position", () => {
    expect(referenceLabel(ref({ line: 11, character: 4 }))).toBe("Orders.trulic:12:5");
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
