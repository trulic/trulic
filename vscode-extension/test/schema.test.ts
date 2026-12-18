// Validates schemas/trulic.schema.json against the compiler's diagnostic
// severity-override policy (ConfigSeverityPolicy.IsOverridable). The schema is
// the client-side (VS Code) mirror of that policy, so it must accept the
// overridable codes and reject the locked ones — otherwise the editor
// green-lights a trulic.json the compiler rejects (or vice-versa). Pins a
// representative set spanning both bands: locked band-1 and band-2 codes, the
// four overridable band-2 exceptions (TRULIC2030 / TRULIC2051 / TRULIC2086 /
// TRULIC2102),
// the locked band-3 codes (TRULIC3002, TRULIC3011, TRULIC3020, TRULIC3021, TRULIC3024, TRULIC3025, TRULIC3026, TRULIC3027), the locked TRULIC2077 variant-match code, the
// locked fail-closed TRULIC2085 / TRULIC2087 / TRULIC2097 pattern-matching
// codes, and normal
// overridable codes — so a drift in either direction fails here.
import { readFileSync } from "node:fs";
import { join } from "node:path";
import Ajv, { type ValidateFunction } from "ajv";
import { beforeAll, describe, expect, it } from "vitest";

const SCHEMA_PATH = join(process.cwd(), "schemas", "trulic.schema.json");

let validate: ValidateFunction;

beforeAll(() => {
  const schema = JSON.parse(readFileSync(SCHEMA_PATH, "utf8"));
  // strict:false — the schema uses $comment/examples annotations that ajv's
  // strict mode would otherwise flag; they carry no validation semantics.
  const ajv = new Ajv({ allErrors: true, strict: false });
  validate = ajv.compile(schema);
});

function isValidConfig(config: unknown): boolean {
  return validate(config) as boolean;
}

describe("trulic.json diagnostics severity overrides", () => {
  // Full overridability table, mirroring ConfigSeverityPolicy.IsOverridable:
  //  - band 1 (syntax) and band 2 (semantic) are locked, EXCEPT TRULIC2030
  //    (predicate-match exhaustiveness, #396), TRULIC2051 (examples import),
  //    TRULIC2086 (redundant arm) and TRULIC2102 (value-match exhaustiveness,
  //    #599 — TRULIC2030's literal-arm half, same advisory shape);
  //  - TRULIC3002 (contract obligations), TRULIC3011 (extern purity gate),
  //    TRULIC3020 (unproven alias landing), TRULIC3021 (a proven landing
  //    that threw), TRULIC3024 (Z3 and the run disagree, #1049) and
  //    TRULIC4018 (a referenced project does not analyze, ADR-0050) and
  //    TRULIC4020 (references and the ProjectReference items disagree) are
  //    locked;
  //  - everything else (verification, config, refactoring, formatting) is open.
  const cases: ReadonlyArray<{ code: string; overridable: boolean }> = [
    { code: "TRULIC1001", overridable: false }, // syntax — locked
    { code: "TRULIC2001", overridable: false }, // semantic — locked
    { code: "TRULIC2077", overridable: false }, // variant-match non-exhaustiveness — DECIDABLE, locked
    { code: "TRULIC2085", overridable: false }, // capability-in-guard — fail-closed, locked (#377)
    { code: "TRULIC2087", overridable: false }, // literal-pattern host collision — fail-closed, locked (#377)
    { code: "TRULIC2097", overridable: false }, // guarded arm cannot close a match — totality floor, locked (#587)
    { code: "TRULIC2101", overridable: false }, // literal pattern of the wrong type — decidable, locked (#642)
    { code: "TRULIC2030", overridable: true }, // predicate-match exhaustiveness — escalatable (#396)
    { code: "TRULIC2051", overridable: true }, // examples-tier import boundary
    { code: "TRULIC2086", overridable: true }, // redundant duplicate-variant match arm — escalatable (#377)
    { code: "TRULIC2102", overridable: true }, // value-match exhaustiveness — escalatable (#599)
    { code: "TRULIC0001", overridable: false }, // emitted C# failed to compile — locked (#1276)
    { code: "TRULIC3002", overridable: false }, // contract rejection obligations — build gate
    { code: "TRULIC3004", overridable: false }, // undeclared rejection — locked (#1276)
    { code: "TRULIC3011", overridable: false }, // purity gate — soundness floor
    { code: "TRULIC3012", overridable: false }, // missing extern implementation file — locked (#1276)
    { code: "TRULIC3020", overridable: false }, // unproven alias landing — would throw at run time (#751)
    { code: "TRULIC3021", overridable: false }, // a proven landing threw — soundness alarm (#751)
    { code: "TRULIC3024", overridable: false }, // Z3 and the run disagree — toolchain alarm (#1049)
    { code: "TRULIC3025", overridable: false },
    { code: "TRULIC3026", overridable: false },
    { code: "TRULIC3027", overridable: false },
    { code: "TRULIC3019", overridable: true }, // verification — open
    { code: "TRULIC3001", overridable: true }, // verification — open
    { code: "TRULIC3006", overridable: true }, // verification — open
    { code: "TRULIC4007", overridable: true }, // config — open
    { code: "TRULIC4018", overridable: false }, // a referenced project does not analyze — locked (ADR-0050)
    { code: "TRULIC4020", overridable: false }, // references and ProjectReference items disagree — locked (ADR-0050)
    { code: "TRULIC4024", overridable: false }, // undeclared host C# source in standalone library — locked (ADR-0058)
    { code: "TRULIC4025", overridable: false }, // unrelated declaration inside extern impl file — locked (ADR-0058)
    { code: "TRULIC6001", overridable: true }, // refactoring suggestion — open
    { code: "TRULIC9001", overridable: true }, // formatter — open
  ];

  for (const { code, overridable } of cases) {
    it(`${overridable ? "accepts" : "rejects"} an override for ${code}`, () => {
      expect(isValidConfig({ diagnostics: { [code]: "error" } })).toBe(
        overridable,
      );
    });
  }

  it("accepts all four severity values for an overridable code", () => {
    for (const severity of ["error", "warning", "info", "none"]) {
      expect(isValidConfig({ diagnostics: { TRULIC3001: severity } })).toBe(
        true,
      );
    }
  });

  it("rejects an unknown severity value", () => {
    expect(isValidConfig({ diagnostics: { TRULIC3001: "silent" } })).toBe(
      false,
    );
  });

  it("rejects a locked code even when the severity is otherwise valid", () => {
    expect(isValidConfig({ diagnostics: { TRULIC2077: "warning" } })).toBe(
      false,
    );
  });

  it("accepts a mixed map of overridable codes", () => {
    expect(
      isValidConfig({
        diagnostics: {
          TRULIC2030: "error",
          TRULIC3001: "error",
          TRULIC4007: "none",
        },
      }),
    ).toBe(true);
  });
});

describe("trulic.json projects and references (ADR-0050)", () => {
  it("accepts a workspace and a project with references", () => {
    expect(isValidConfig({ projects: ["src/Billing", "src/Orders"] })).toBe(true);
    expect(isValidConfig({ references: ["../Billing"] })).toBe(true);
  });

  it("rejects a file that is both a workspace and a project with references", () => {
    expect(
      isValidConfig({ projects: ["src/Billing"], references: ["../Lib"] }),
    ).toBe(false);
  });

  it("rejects a rooted folder and a repeated folder", () => {
    expect(isValidConfig({ references: ["/abs"] })).toBe(false);
    expect(isValidConfig({ references: ["C:/abs"] })).toBe(false);
    expect(isValidConfig({ projects: ["a", "a"] })).toBe(false);
  });
});

describe("trulic.json layout (ADR-0058)", () => {
  it("accepts library and in-host layouts", () => {
    expect(isValidConfig({ layout: "library" })).toBe(true);
    expect(isValidConfig({ layout: "in-host" })).toBe(true);
  });

  it("rejects unknown layout values", () => {
    expect(isValidConfig({ layout: "app" })).toBe(false);
    expect(isValidConfig({ layout: 123 })).toBe(false);
  });

  it("rejects layout on a workspace", () => {
    expect(isValidConfig({ projects: ["src/Domain"], layout: "in-host" })).toBe(false);
  });
});
