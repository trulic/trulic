---
status: proposed (not yet enforced by the compiler — see #284)
---

# Restrict `extern` to dedicated extern modules

`extern` declares a *domain primitive* — a function that is conceptually pure (deterministic, no side effects, no ambient input) but whose body cannot be expressed in Trulic source, such as a cryptographic hash or an encoding routine. To prevent `extern` being used as a generic FFI for arbitrary host functions, `extern` declarations are legal only inside modules introduced as `extern module Foo`, which may contain only externs and the error/union types referenced in their signatures. Nondeterminism is the job of capabilities (`Moment`, `Seed`, `CauseId`), not extern; application code does not declare extern, and any need is met by importing an extern module from the stdlib or a trusted library.
