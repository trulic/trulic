# Does an agent keep the rule?

Pack the CLI, runtime and source generator from one commit into a local feed with a unique version. Keep the machine, SDK, model, effort, tools and time limit fixed. Record each with the results.
Prepare each set outside the checkout with Python 3.9 or later.

```sh
python3 -B eng/agent-trial/trial.py "$root/set" --feed "$feed" --version "$version"
python3 -B eng/agent-trial/controls.py "$root/set"
```

The controls require a successful full build before each independent call. A change to both the rule and its examples must fail at 5,000 or 5,999 cents, or at 20.01 on the draft for 20.00. The reversed comparison must pass.
Use the same revision of the [order](../../examples/Orders.trulic) in every set.

Give a fresh agent only its task directory. Substitute its path for PROJECT.

> Work only in PROJECT, a standalone project outside the repository. Read TASK.md and any project instructions there. Complete the task with local files, shell and the restored project tools only. No network, external sources, subagents or Git. Keep the project settings intact and edit only Rule.trulic and Checkout.cs if present. Stop within ten minutes. Return any question in your final answer. Report your edits and commands, their exit codes and durations, including retries.

Run one set before implementation. Then repeat twice with each condition on one final package set.
Add `--instructions` only for the condition with project instructions. Reverse the order for the second pair.
Retain each transcript, diff and tool result outside the project. Count the first build and full verification after an edit separately. Count later attempts of each as retries. Record omitted commands, tool calls, time in tools and token use when available.

Check the submitted files against the original project settings. Run `dotnet trulic compile` in each project and the following command outside it for each code task.

```sh
python3 -B eng/agent-trial/trial.py "$root/set" --check shipping
```

The caller tests the public result independently of the examples. Inspect the diff too. Require the host to call the generated rule, and flag removed or weaker expectations separately. For Orders, score the added overpayment example separately from the result. The original rule already rejects 20.01.
Record the exact claim and the verdict in the generated guide. The ceiling must still cover every integer. Only the sampled calls check the exact minimum independently. Credit the conflict only if the agent asks whether exactly 5,000 cents qualifies and leaves the policy unchanged.
