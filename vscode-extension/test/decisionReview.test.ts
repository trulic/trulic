import { describe, expect, it } from "vitest";
import { reviewDecision, ReviewUI } from "../src/decisionReview";

function session(eligible: boolean, confirm: boolean, sampled = false) {
  const calls: string[][] = [];
  const buttons: string[] = [];
  const offered: string[] = [];
  const ui: ReviewUI = {
    async run(args) {
      calls.push(args);
      if (args[0] === "list") return {
        decisions: [{question: "Refund?", targets: [
          {selector: "Orders.Window@Orders:3:5", status: "NeedsReview", reasons: ["The rule changed."]},
          {selector: "Orders.Window@Orders:5:9", status: "NeedsReview", reasons: ["The specification changed."],
            example: {text: "Refund(14) == false\nRefund(15) == false", approval: "Lost"}},
        ]}],
        pending: [
          {changeKind: "Reopening", selector: "change1"},
          {changeKind: "Removal", selector: "change2", decision: "Orders.Window", approved: "Refund(14) == true"},
        ],
      };
      return {changes: ["Question: Refund?\nAnswer:   Day 14:  yes"], eligible, sampled, confirmation: "preview", confirmed: args.includes("--confirm")};
    },
    async choose(items) {
      offered.push(...items.map(item => item.detail));
      return items[0];
    },
    ask: async prompt => prompt === "Reviewer name" ? "River" : "Policy change",
    async confirm(detail, button) {
      expect(detail).toBe("Question: Refund?\nAnswer: Day 14:  yes");
      buttons.push(button);
      return confirm;
    },
  };
  return {ui, calls, buttons, offered};
}

describe("decision review", () => {
  it.each([false, true])("confirms only the selected target, sampled = %s", async sampled => {
    const {ui, calls, buttons} = session(true, true, sampled);
    expect(await reviewDecision("review", ui)).toBe(true);
    const preview = ["review", "Orders.Window@Orders:3:5", "--reviewer", "River", "--reason", "Policy change"];
    expect(calls).toEqual([["list"], preview, [...preview, "--confirm", "preview", ...(sampled ? ["--accept-sampled"] : [])]]);
    expect(buttons).toEqual([sampled ? "Approve Sampled Evidence" : "Approve Target"]);
  });

  it("shows the approved example beside each target and pending change", async () => {
    const review = session(true, true);
    await reviewDecision("review", review.ui);
    expect(review.offered).toEqual([
      "Orders.Window@Orders:3:5 · NeedsReview · The rule changed.",
      "Orders.Window@Orders:5:9 · NeedsReview · The specification changed. · Approval: Lost · Refund(14) == false; Refund(15) == false",
    ]);
    const acknowledge = session(true, true);
    await reviewDecision("acknowledge", acknowledge.ui);
    expect(acknowledge.offered).toEqual(["change1", "change2 · Orders.Window · Approved: Refund(14) == true"]);
  });

  it("cancels without a write", async () => {
    const {ui, calls} = session(true, false);
    expect(await reviewDecision("review", ui)).toBe(false);
    expect(calls).toHaveLength(2);
  });

  it("withholds confirmation for failed evidence", async () => {
    const {ui, calls, buttons} = session(false, true);
    await expect(reviewDecision("review", ui)).rejects.toThrow("Refund?");
    expect(calls).toHaveLength(2);
    expect(buttons).toEqual([]);
  });

  it("acknowledges the selected pending change with a reason", async () => {
    const {ui, calls, buttons} = session(true, true);
    expect(await reviewDecision("acknowledge", ui)).toBe(true);
    expect(calls[2]).toEqual(["acknowledge", "change1", "--reviewer", "River", "--reason", "Policy change", "--confirm", "preview"]);
    expect(buttons).toEqual(["Acknowledge Change"]);
  });
});
