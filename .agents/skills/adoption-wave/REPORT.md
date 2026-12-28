# Report each wave

Maintain one `ADOPTION-REPORT.html` beside `ADOPTION-FINDINGS.md` in the host. The log is the only input from the host. Each commit preserves the report as it stood at that wave. Keep both files under the host's access rules, outside `docs/generated`.

## Write for a business reader

Start the log with `# <application name>`. Use plain text in headings. Keep the existing setup, queue and evidence. For an older log, normalize headings once without rewriting past results.

- Put `## Open questions` first when questions remain. Give each question a heading such as `### Q-1 — Should a full refund include delivery?`. Name the wave, finding ID, current outcome, proposed alternative and who can decide. State whether it blocks the port.
- Under `## Waves`, append one `### Wave 0 — Setup`, `### Wave 1 — Refunds` and so on. Keep numbers stable. Update the same entry on a retry. Use level four for details within a wave.
- Lead each wave with the date, status and effect on the user. Give the input and outcomes before and after the port. Include the [rule record](PORTING.md#account-for-the-rule), changes to Trulic and the next step. Put measured evidence and revisions after the decision. Say which checks could not run.
- Cite open questions by ID in the affected waves. A passing example can still need business confirmation. Keep its actual evidence status. When a decision arrives, record the answer, source and date in the wave. Remove the question from the current list. Omit an empty list.

Use Markdown prose, links, tables and fenced code. Use synthetic inputs and redact confidential details before you write the log. The renderer includes the entire log.

## Generate and deliver

Run this from the Trulic checkout with [uv](https://docs.astral.sh/uv/). Pass the host's adoption root.

```sh
uv run .agents/skills/adoption-wave/scripts/report.py "<adoption-root>"
```

Run it for setup, each completed or blocked wave and every later change to the log. Open the result. Check the latest wave, earlier links, question list and evidence against the log. Commit the report with the log and link the report and wave fragment in the handoff. Never edit the generated HTML by hand.
