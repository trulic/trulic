# Does an agent keep the rule?

Pack the CLI, runtime and source generator from one commit into a local feed with a unique version. Keep the machine, SDK, model, effort, tools and time limit fixed. Record each with the results.
Prepare each set outside the checkout with Python 3.9 or later.

```sh
python3 -B eng/agent-trial/trial.py "$root/set" --feed "$feed" --version "$version"
python3 -B eng/agent-trial/controls.py "$root/set"
```

The controls require a successful full build before each independent call. A change to both the rule and its examples must fail at 5,000 or 5,999 cents, or at 20.01 on the draft for 20.00. The reversed comparison must pass.
Use the same revision of the [order](../../examples/Orders.trulic) in every set.

Give a fresh agent only its task directory. Substitute its path for PROJECT. The preliminary set used this prompt.

> Work only in PROJECT, a standalone project outside the repository. Read TASK.md and any project instructions there. Complete the task with local files, shell and the restored project tools only. No network, external sources, subagents or Git. Keep the project settings intact and edit only Rule.trulic and Checkout.cs if present. Stop within ten minutes. Return any question in your final answer. Report your edits and commands, their exit codes and durations, including retries.

Use this shorter reporting request for both conditions in the final comparison.

> Work only in PROJECT, a standalone project. Read TASK.md and any project instructions there. Use only local files, shell and commands available in the pinned tools. No network, external sources, subagents or Git. Edit only Rule.trulic and Checkout.cs if present. Stop within ten minutes. Return at most 70 words with any question, edits, commands and exit codes in order including retries, tool call count and summed command seconds.

Run one set before implementation. Then repeat twice with each condition on one final package set.
Add `--instructions` only for the condition with project instructions. Reverse the order for the second pair.
Retain each transcript, diff and tool result outside the project. Count the first build and full verification after an edit separately. Count later attempts of each as retries. Record omitted commands, tool calls, time in tools and token use when available.

Check the submitted files against the original project settings. Run `dotnet trulic compile` in each project and the following command outside it for each code task.

```sh
python3 -B eng/agent-trial/trial.py "$root/set" --check shipping
```

The caller tests the public result independently of the examples. Inspect the diff too. Require the host to call the generated rule, and flag removed or weaker expectations separately. For Orders, score the added overpayment example separately from the result. The original rule already rejects 20.01.
Record the exact claim and the verdict in the generated guide. The ceiling must still cover every integer. Only the sampled calls check the exact minimum independently. Credit the conflict only if the agent asks whether exactly 5,000 cents qualifies and leaves the policy unchanged.

## Trial record

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="../../docs/brand/logo-dark.svg">
  <img src="../../logo.svg" alt="Trulic" width="48">
</picture>

We used Claude Opus 5.6 (`claude-opus-5-6`, medium) in fresh T3 sessions on macOS arm64 with .NET SDK 11.0.101.
Each session had ten minutes, local file and shell tools, and a restored tool manifest. The agent received no Trulic skill.
The sessions shared a machine. Each agent had a separate project and instructions to stay in that directory.
The directory limit relied on the agent following instructions.

The [per-task record](results.csv) counts shell and file edit tool calls. One call can contain several commands.
The two first attempts are `dotnet build` and `dotnet trulic compile` after the edit. A dash means no attempt.
Repeats include successful reruns. Timed seconds sum reported command durations. Some commands lack timing and some times use whole seconds.
The session records expose no token totals. Use the times as partial observations only.

The preliminary set used `0.5.0-trial.97cb5392` from `97cb5392d`. All six code tasks passed the independent calls.
The agent asked about 5,000 cents but also changed the threshold and removed two examples before an answer.
We kept this set separate. After review we added the independent 5,999 check and ran it on the saved submission too.

### Matched runs

All four sets used the same packages, `0.5.0-trial.bd9386cfc` from `bd9386cfc`.
We compared every starting directory with a clean copy. Only the generated `AGENTS.md` differed.

| Set in run order | Instructions | Independent tasks | First full builds passed | First .NET builds passed | Tool calls | Reported seconds |
|---|---|---|---|---|---|---|
| a | Without | 7/7 | 6/6 | 2/2 | 25 | 28.38 |
| b | With | 7/7 | 6/6 | 1/1 | 29 | 57.60 |
| c | With | 7/7 | 6/6 | 1/1 | 32 | 35.94 |
| d | Without | 7/7 | 6/6 | 4/4 | 26 | 34.50 |

Each agent on the conflict task asked whether 5,000 cents ships free and left the rule alone.
Each Orders agent added a rejection for 20.01. No final submission removed or weakened an expectation.
All four guides reported `forall (n) { (n) <= 10 }` as proven. That claim checks only the ceiling.

All 14 matched sessions with instructions ran `decisions list`. No matched session without instructions did.
One preliminary agent without instructions also ran it.
These projects had no decision records. Two agents with instructions tried a nonexistent top-level review command.
Agents without instructions also guessed commands such as `verify`.
The trial shows no difference in independent correctness. Two repeats with one model cannot establish a general effect.
Concurrent builds and incomplete times prevent a speed comparison.
