import { readFileSync } from "fs";
import { join } from "path";
import { describe, expect, it } from "vitest";
import {
  LiveDecoration,
  LiveDecorationsParams,
  rowsForTarget,
} from "../src/liveVerification";
import {
  groupReferences,
  TrulicReferencesResponse,
} from "../src/references";

// ---------------------------------------------------------------------------
// The client half of the wire seam the 2026-09 audit (#979) measured. Every
// other test in this directory hand-builds the object it expects, in the
// PascalCase shape the TypeScript interfaces declare, so none of them ever
// sees what the server actually sends. These two fixtures are the serialized
// payloads copied from the server-side pins — src/Trulic.Lsp.Tests/
// LiveDecorationsWireTests.cs and TrulicReferencesWireTests.cs — and they
// pin what the reader does with them today: nothing.
//
// The receive path has NO decoder. `handleLiveDecorations` caches the raw
// notification payload and `findAllReferences` hands the raw response to the
// provider, so what the readers below are given is literally the JSON off the
// wire. That absence is the finding, and it is asserted directly against the
// source of the two receive lines — a normalisation added inside either one
// is the retirement, and it changes the line this test reads.
//
// Retire with the two server pins. Either end can be changed alone, which is
// why both ends are pinned: making the extension read camelCase leaves the
// server pins green, and adding JSON names to the server types leaves the
// reader assertions here green.
// ---------------------------------------------------------------------------

/** Exactly what LiveDecorationsWireTests asserts the server serializes. */
const LIVE_DECORATIONS_ON_THE_WIRE = JSON.parse(
  '{"uri":"file:///ws/A.trulic","decorations":[{"entryName":"One_one",' +
    '"sourceFile":"file:///ws/A.trulic","targetFunction":"Probe.One",' +
    '"line":4,"column":18,"state":2,"shortMessage":null,"expected":null,' +
    '"actual":null,"trace":null}]}',
) as LiveDecorationsParams;

/** Exactly what TrulicReferencesWireTests asserts the server serializes. */
const REFERENCES_ON_THE_WIRE = JSON.parse(
  '{"name":"Money","kind":"Type","module":"Refs.Lib","container":"",' +
    '"definition":{"uri":"file:///ws/Lib.trulic","line":2,"character":5,' +
    '"length":5,"usage":"Definition"},"references":[{"uri":"file:///ws/App.trulic",' +
    '"line":9,"character":12,"length":5,"usage":"TypePosition"}]}',
) as TrulicReferencesResponse;

const extensionSource = readFileSync(
  join(__dirname, "..", "src", "extension.ts"),
  "utf8",
);

describe("the receive path decodes nothing", () => {
  it("caches the live-decorations payload exactly as it arrives", () => {
    // The whole body of handleLiveDecorations that touches the payload. A
    // Phase 5 fix normalising here rewrites this line, which is what makes
    // the reader assertions below retire with it rather than outlive it.
    expect(extensionSource).toContain(
      "liveDecorationsByUri.set(params.Uri, params.Decorations);",
    );
  });

  it("hands the references response to the provider unchanged", () => {
    expect(extensionSource).toContain("provider.setResult(response);");
    // And that is the only call, so no second path decodes on the way in.
    expect(extensionSource.match(/provider\.setResult\(/g)).toHaveLength(1);
  });
});

describe("trulic/liveDecorations as the server sends it", () => {
  it("carries no field the extension's reader names", () => {
    expect(LIVE_DECORATIONS_ON_THE_WIRE.Uri).toBeUndefined();
    expect(LIVE_DECORATIONS_ON_THE_WIRE.Decorations).toBeUndefined();
  });

  it("leaves every row's position and state unreadable", () => {
    // The rows the payload really carries, reached the way the reader cannot:
    // by the name the server sends rather than the one the interface declares.
    const rows = (
      LIVE_DECORATIONS_ON_THE_WIRE as unknown as {
        decorations: LiveDecoration[];
      }
    ).decorations;

    expect(rows).toHaveLength(1);
    expect(rows[0].Line).toBeUndefined();
    expect(rows[0].Column).toBeUndefined();
    expect(rows[0].State).toBeUndefined();
    expect(rows[0].EntryName).toBeUndefined();
  });

  it("stores under an undefined key and cannot be read back", () => {
    // The cache the pinned line above builds, applied to this payload: keyed
    // by undefined with an undefined value, so the first consumer to walk it
    // throws rather than rendering nothing.
    const cache = new Map<string, LiveDecoration[]>();
    cache.set(
      LIVE_DECORATIONS_ON_THE_WIRE.Uri,
      LIVE_DECORATIONS_ON_THE_WIRE.Decorations,
    );

    expect(cache.has("file:///ws/A.trulic")).toBe(false);
    expect(() => rowsForTarget(cache, "Probe.One")).toThrow();
  });
});

describe("trulic/references as the server sends it", () => {
  it("carries no field the grouped-references tree names", () => {
    expect(REFERENCES_ON_THE_WIRE.Name).toBeUndefined();
    expect(REFERENCES_ON_THE_WIRE.References).toBeUndefined();
    expect(REFERENCES_ON_THE_WIRE.Definition).toBeUndefined();
  });

  it("cannot be grouped, because grouping reads References", () => {
    // groupReferences is reached from findAllReferences with no step between,
    // so this argument is the production one.
    expect(() => groupReferences(REFERENCES_ON_THE_WIRE)).toThrow();
  });
});
