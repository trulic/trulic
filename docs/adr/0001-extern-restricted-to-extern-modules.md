---
status: accepted
---

# Restrict `extern` to dedicated extern modules

`extern` declares a *domain primitive* — a function that is conceptually pure (deterministic, no side effects, no ambient input) but whose body cannot be expressed in Trulic source, such as a cryptographic hash or an encoding routine. To prevent `extern` being used as a generic FFI for arbitrary host functions, `extern` declarations are legal only inside modules introduced as `extern module Foo`, which may contain only externs and the error/union types referenced in their signatures. The host supplies `Moment`, `CauseId` and `Collation` as capabilities. Application code imports extern modules from the standard library or a trusted library.
