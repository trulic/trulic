# Report each wave

Maintain one `ADOPTION-REPORT.html` beside `ADOPTION-FINDINGS.md` in the host. The log is the only input from the host. Each commit preserves the report as it stood at that wave. Keep both files under the host's access rules, outside `docs/generated`.

## Write for a business reader

Start the log with `# <application name>`. Use plain text in headings. Keep the existing setup, queue and evidence. For an older log, normalize headings once without rewriting past results.

- Put `## Open questions` first when questions remain. Give each question a heading such as `### Q-1 — Should a full refund include delivery?`. Name the wave, finding ID, current outcome, proposed alternative and who can decide. State whether it blocks the port.
- Under `## Waves`, append one `### Wave 0 — Setup`, `### Wave 1 — Refunds` and so on. Keep numbers stable. Update the same entry on a retry. Use level four for details within a wave.
- Lead each wave with the date, status and effect on the user. Give the input and outcomes before and after the port. Include the [rule record](PORTING.md#account-for-the-rule), changes to Trulic and the next step. Put measured evidence and revisions after the decision. Say which checks could not run.
- Link each question to its wave with `[Wave 1](#wave-1)`. In affected waves, link back with `[Q-1](#q-1)`. A passing example can still need business confirmation. Keep its actual evidence status.
- On settlement, move the question under its wave as `#### Q-1 — Should a full refund include delivery?`. Record the answer, source and date. On reopening, return the heading to the open list and leave the prior answer in the wave. Omit an empty list. Never reuse an ID or depend on a module's numbering.

Use Markdown prose, links, tables and fenced code. The renderer includes the entire log. Use synthetic inputs. Before each render, check earlier entries too.

For each protected open question use only `### Restricted decision` under `## Open questions`. Its section gives the status. Omit links, IDs, prose and evidence, including earlier references in the log. Regenerate the report. Keep sensitive investigation details in the host's restricted records.

## Generate and deliver

Run this from the Trulic checkout with [uv](https://docs.astral.sh/uv/). Pass the host's adoption root.

```sh
uv run .agents/skills/adoption-wave/scripts/report.py "<adoption-root>"
```

Run it for setup, each completed or blocked wave and every later change to the log. Open the result. Check the latest wave, earlier links, question list and evidence against the log. Commit the report with the log and link the report and wave fragment in the handoff. Never edit the generated HTML by hand.
