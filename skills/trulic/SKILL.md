---
name: trulic
description: Use when you write or review .trulic business rules, investigate Trulic diagnostics, assess verification results, or call generated rules from .NET.
license: MIT
---

# Trulic

## Use the project tool

Find the project that owns the rule. Run these commands from the folder with its `trulic.json`.
Repeat this step when you switch projects.

```sh
dotnet trulic --version
dotnet trulic --help
```

If the manifest pins Trulic but the tool is missing, run `dotnet tool restore`.
Do not substitute a global installation for a pinned tool.
If the project has no manifest, use the CLI its build uses. Adapt the commands below to that invocation.

If help lists `guide`, run `dotnet trulic guide`. Read the relevant topics it lists.
Use its reference link for details. For older tools, use their help, diagnostics and nearby examples.
If you cannot run the tool, say which checks remain open.

## Check the policy

- Read the rule, its rationale, decisions and independent examples before an edit.
- Derive expected results from the agreed policy. Never copy a result from the implementation.
- Choose inputs that distinguish plausible policies. Test the threshold itself and a value on each side.
- If the sources disagree, show the author one input and both possible results. Ask which they intend before changing the rule or its examples.
- Keep I/O and persistence in the host. Check what the application supplies to the rule and what it saves.

## Verify the change

Use `dotnet trulic check` for feedback during edits when available. Finish rule changes with `dotnet trulic compile`.
A focused check or a .NET build cannot replace full verification.
Report what the examples checked, what the tool proved and under which assumptions.
Distinguish samples from proofs. Flag failures and claims the tool could not settle.
