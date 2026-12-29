export type Action = "review" | "acknowledge";
type Example = {text: string | null; approval: string};
type Target = {selector: string; status: string; reasons: string[]; example?: Example | null};
type RecordItem = {question?: string; restricted: boolean; targets?: Target[]};
type Pending = {selector: string; changeKind: string; decision?: string | null; approved?: string | null};
type Report = {decisions: RecordItem[]; pending: Pending[]; incomplete: boolean};
type Preview = {changes: string[]; eligible: boolean; sampled: boolean; confirmation: string; confirmed: boolean};
type Pick = {label: string; detail: string; selector?: string};

export interface ReviewUI {
  run(args: string[]): Promise<unknown>;
  choose(items: Pick[]): PromiseLike<Pick | undefined>;
  ask(prompt: string): PromiseLike<string | undefined>;
  confirm(detail: string, button: string): PromiseLike<boolean>;
}

function oneLine(text: string | null | undefined): string[] {
  return text ? [text.replace(/\n/g, "; ")] : [];
}

export async function reviewDecision(action: Action, ui: ReviewUI): Promise<boolean> {
  const report = await ui.run(["list"]) as Report;
  if (report.incomplete) throw new Error("Complete the project analysis before review.");
  const items: Pick[] = [];
  if (action === "review") {
    for (const decision of report.decisions) {
      for (const target of decision.targets ?? []) {
        if (target.status === "Open") continue;
        items.push({
          selector: target.selector, label: decision.question!,
          detail: [target.selector, target.status, ...target.reasons,
            ...(target.example ? [`Approval: ${target.example.approval}`, ...oneLine(target.example.text)] : [])].join(" · "),
        });
      }
    }
    if (report.decisions.some(d => d.restricted)) {
      items.push({label: "Restricted decision", detail: "Enter the target selector from your source."});
    }
  } else {
    for (const change of report.pending) {
      items.push({
        label: change.changeKind, selector: change.selector,
        detail: [change.selector, ...oneLine(change.decision), ...oneLine(change.approved).map(text => `Approved: ${text}`)].join(" · "),
      });
    }
  }
  if (!items.length) throw new Error(action === "review" ? "No settled decisions." : "No pending changes.");
  const item = await ui.choose(items);
  if (!item) return false;
  const selector = item.selector ?? (await ui.ask("Decision ID or target selector"))?.trim();
  if (!selector) return false;
  const reviewer = (await ui.ask("Reviewer name"))?.trim();
  if (!reviewer) return false;
  const reason = (await ui.ask(action === "review" ? "Review comment (optional)" : "Reason for acknowledgement"))?.trim();
  if (reason === undefined || (action === "acknowledge" && !reason)) return false;
  const args = [action, selector, "--reviewer", reviewer];
  if (reason) args.push("--reason", reason);
  const preview = await ui.run(args) as Preview;
  // The CLI pads its labels into a column. A dialog has no fixed-width font.
  const summary = preview.changes.join("\n").replace(/^(\w+:) +/gm, "$1 ");
  if (!preview.eligible) throw new Error(summary);
  const button = preview.sampled ? "Approve Sampled Evidence" : action === "review" ? "Approve Target" : "Acknowledge Change";
  if (!await ui.confirm(summary, button)) return false;
  const confirmed = await ui.run([...args, "--confirm", preview.confirmation,
    ...(preview.sampled ? ["--accept-sampled"] : [])]) as Preview;
  return confirmed.confirmed;
}
