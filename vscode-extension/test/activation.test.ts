import { describe, expect, it } from "vitest";
import {
  activationErrorMessage,
  isCommandNotFoundError,
} from "../src/activation";

describe("isCommandNotFoundError", () => {
  it("is true for a spawn ENOENT (CLI not on PATH)", () => {
    const err = Object.assign(new Error("spawn trulic ENOENT"), {
      code: "ENOENT",
    });
    expect(isCommandNotFoundError(err)).toBe(true);
  });

  it("is false for other errors", () => {
    expect(isCommandNotFoundError(new Error("boom"))).toBe(false);
    expect(isCommandNotFoundError({ code: "EACCES" })).toBe(false);
    expect(isCommandNotFoundError(null)).toBe(false);
    expect(isCommandNotFoundError(undefined)).toBe(false);
  });
});

describe("activationErrorMessage", () => {
  it("gives install + settings guidance naming the configured path when the CLI is missing", () => {
    const err = Object.assign(new Error("spawn ENOENT"), { code: "ENOENT" });
    const message = activationErrorMessage(err, "trulic");

    // Names the offending path so the user knows what to fix.
    expect(message).toContain("'trulic'");
    // Points at both remedies the fix promises.
    expect(message).toContain("dotnet tool install --global Trulic.Cli");
    expect(message).toContain("trulic.lspPath");
  });

  it("reflects a custom lspPath in the message", () => {
    const err = Object.assign(new Error("spawn ENOENT"), { code: "ENOENT" });
    const message = activationErrorMessage(err, "/opt/trulic/bin/trulic");
    expect(message).toContain("'/opt/trulic/bin/trulic'");
  });

  it("surfaces a non-ENOENT failure's own message instead of swallowing it", () => {
    const message = activationErrorMessage(new Error("connection refused"), "trulic");
    expect(message).toContain("connection refused");
    expect(message).not.toContain("dotnet tool install");
  });
});
