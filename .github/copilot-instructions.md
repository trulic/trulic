
Trulic (from Truth + Logic) is a domain‑focused specification language for expressing business rules and invariants as executable, verifiable logic.
Trulic is not a general‑purpose programming language. It is designed to implement the domain core / kernel of an application: the part that defines what is valid, what transitions are allowed, and how business decisions are derived from inputs.
Trulic is a Domain-Specific Language (DSL) for modeling domain complexity. Verification blocks are executable assertions that prevent business‑logic drift.
Trulic generates always up to date documentation from the source.

- The compiler implementation lives in `src/` as a .NET 10 solution targeting C# 14
- The repository includes a VS Code syntax-highlighting extension in `vscode-extension/`; keep it up to date with language and grammar changes
- Keep descriptions concise, avoid verbosity 
- Do not create examples for everything, prefer fewer examples with better descriptions
- Do not mention older versions or iterations 
- Do not mention alternatives that were considered 
- Do not create inconsistencies 
- Do not review examples for absolute correctness, they are primarily used to show the syntax, capabilities and how to verify.