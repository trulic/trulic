# Roadmap

> [Back to README](README.md)

## Prioritized Backlog

Work is organized by priority tiers rather than version milestones. Each item is an independent, PR-sized unit of work. Issues are linked for tracking.

### Tier 1 — High Value, Bounded Scope

Concrete improvements with clear scope that directly improve the language, compiler, or developer experience.

| Issue | Feature | Why Now |
|-------|---------|---------|
| [#104](https://github.com/trulic/trulic/issues/104) | Static exhaustiveness checking | Foundational for hole detection; directly improves compiler correctness |
| [#103](https://github.com/trulic/trulic/issues/103) | Simplify import syntax | Small, high-DX win; removes friction for every `.trulic` file |
| [#29](https://github.com/trulic/trulic/issues/29) | Uniform Function Call Syntax (UFCS) | Core readability feature, self-contained parser + codegen change |
| [#118](https://github.com/trulic/trulic/issues/118) | LSP: semantic tokens, completions, type resolution | Builds on v0.5, incremental, high user-visible impact |
| [#102](https://github.com/trulic/trulic/issues/102) | Rejection composition semantics | Clarifies a language design question that affects codegen |
| [#117](https://github.com/trulic/trulic/issues/117) | Taint analyzer: cross-module resolution, declassification | Analyzer already ships with in-tree TODOs and two skipped tests — must land before the surface stabilises |
| [#220](https://github.com/trulic/trulic/issues/220) | Enforced code formatter (`compile format`) | Every modern language ships a formatter on day one; retrofitting later churns every doc, example, and user file. Epic tracked by [#214](https://github.com/trulic/trulic/issues/214)–[#219](https://github.com/trulic/trulic/issues/219) |

### Tier 2 — Important, Larger Scope

Valuable features that complete existing stories or require more design work.

| Issue | Feature | Why |
|-------|---------|-----|
| [#106](https://github.com/trulic/trulic/issues/106) | Tag metadata runtime enforcement | Completes the governance story |
| [#105](https://github.com/trulic/trulic/issues/105) | Aggregate roots vs value objects | Type system distinction; needs spec work first |
| [#80](https://github.com/trulic/trulic/issues/80) | Hole detection (What-If generation) | Depends on exhaustiveness (#104) |
| [#69](https://github.com/trulic/trulic/issues/69) | Auto-structured error data (i18n) | High value for real-world adoption |
| [#84](https://github.com/trulic/trulic/issues/84) | Mandatory governance transitions | Data sunset rule; extends tag system |
| [#86](https://github.com/trulic/trulic/issues/86) | Forbidden transitions | Compiler-enforced invalid state transition blocking |
| [#200](https://github.com/trulic/trulic/issues/200) | Property-based verification: `verify law` blocks | Quantified inputs turn `verify` into a true proof mechanism; the largest multiplier on verification rigor |

### Tier 3 — Big Bets

Major features that expand what Trulic can express. Each is a significant design and implementation effort.

| Issue | Feature |
|-------|---------|
| [#42](https://github.com/trulic/trulic/issues/42) | Execution trace fingerprinting |
| [#20](https://github.com/trulic/trulic/issues/20) | Saga, orchestration & unified DomainOutcome |
| [#21](https://github.com/trulic/trulic/issues/21) | Data requests (effect pattern) |
| [#28](https://github.com/trulic/trulic/issues/28) | Adapter (C# class import layer) |
| [#83](https://github.com/trulic/trulic/issues/83) | Native temporal epochs |
| [#85](https://github.com/trulic/trulic/issues/85) | Lifecycle journeys |

### Tier 4 — Long-Term / Ecosystem

Features that extend Trulic beyond the core compiler. Park until Tiers 1-3 are substantially complete.

| Issue | Feature |
|-------|---------|
| [#82](https://github.com/trulic/trulic/issues/82) | Mutation testing |
| [#23](https://github.com/trulic/trulic/issues/23) | Adversarial fuzzing |
| [#76](https://github.com/trulic/trulic/issues/76) | Gherkin / BDD export |
| [#77](https://github.com/trulic/trulic/issues/77) | DMN export |
| [#78](https://github.com/trulic/trulic/issues/78) | Semantic domain diffing |
| [#66](https://github.com/trulic/trulic/issues/66) | Decentralized package manager |
| [#79](https://github.com/trulic/trulic/issues/79) | WASM domain simulator |
| [#22](https://github.com/trulic/trulic/issues/22) | OpenTelemetry integration |
| [#24](https://github.com/trulic/trulic/issues/24) | NodaTime backend |
| [#124](https://github.com/trulic/trulic/issues/124) | Recurrence rules |
