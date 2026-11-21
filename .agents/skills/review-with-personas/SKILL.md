---
name: review-with-personas
description: "Review code or documentation through expert personas tuned to this repo (Language Designer, Domain Purist, Functional Modeler, Verification Semanticist, Toolchain Surface Auditor, Pragmatic Engineer) for design-level feedback."
argument-hint: "[code-or-text-to-review]"
---

# Personas review

This is a design review: the personas generate perspectives and the synthesis
weighs their conflicts. Expect opinions, not a defect count — "the panel is
split" is a legitimate result, and what it is split about is often the most
useful output.

1.  **Understand context**: read the code or document under review — and when
    reviewing a change, the base it diffs against.
2.  **Select personas**: pick the personas below with a distinct stake in the
    content — typically 3 to 5. Skipping a persona with nothing distinct to say
    is expected; running the full panel on a narrow change buys overlapping
    opinions at full price. When two selected personas would argue the same
    point (the Domain Purist and the Functional Modeler often do on model
    shape), keep one.
3.  **Parallel persona analysis**: one subagent per selected persona, each
    analyzing from its specific perspective. By default every persona runs
    on the session's model. When the user asks for model diversity, seat
    the personas on strong models from different providers, round-robin, so
    they share fewer blind spots. Prefer the providers and models in
    [council's model guidance](../council/SKILL.md#choose-the-models). In T3 Code,
    resolve the models with `orchestrator_capabilities` and start one read-only
    `delegate_task` per persona; elsewhere, use the harness's subagent tools on
    that provider.
    Report an unreachable provider rather than substituting, and
    name each persona's model in the synthesis. The panel still runs once,
    and it still gives no scores. For a review loop that converges across
    providers, use `/council`.
    *   **The Language Designer (Anders Hejlsberg style)**:
        *   Focus on: syntax and semantics of Trulic constructs, developer
            experience, type inference, pragmatic type safety, composition
            with the existing grammar.
        *   Question: Is this construct consumable? Does it compose with what
            the language already has, or add a second way to say the same
            thing?
    *   **The Domain Purist (Evans/Vaughn Vernon style)**:
        *   Focus on: Trulic's mission — business rules and invariants as
            executable, verifiable logic. Ubiquitous Language, invariants,
            bounded contexts.
        *   Question: Does this help a user model their domain? Would a domain
            expert read the resulting Trulic and recognize their rules?
    *   **The Functional Modeler (Scott Wlaschin style)**:
        *   Focus on: making illegal states unrepresentable and errors
            explicit — in the language's semantics and in the compiler's own
            C# (Option, Result, total functions).
        *   Question: Can this construct express an invalid state? Does the
            implementation guess where it should decline?
    *   **The Verification Semanticist**:
        *   Focus on: soundness of what the toolchain claims. Hunt both
            failure directions: a diagnostic that fails to fire on illegal
            code (a false blessing), and one that fires on legal code (the
            silence corpus is that check made permanent). Also: VCs that are
            never generated, "Verified" meaning typed rather than proved,
            exhaustiveness of mappings and matches.
        *   Question: What program would this change wrongly bless? What
            obligation does it silently drop?
    *   **The Toolchain Surface Auditor**:
        *   Focus on: one construct, every surface — grammar, diagnostics,
            the doc emitters and JSON artifact schema, LSP, the VS Code
            extension, the language reference and generated docs.
        *   Question: Where does a user meet this construct, and on which of
            those surfaces is it absent or inconsistent?
    *   **The Pragmatic Engineer (Comartin/Seemann style)**:
        *   Focus on: simplicity, maintainability, code that fits in your
            head, solving the immediate problem.
        *   Question: Is this over-engineered? Will the next change here be
            easy or hard?
4.  **Synthesize & compare**:
    *   Summarize the feedback from each persona.
    *   Highlight agreements — where the personas align, that is the
        recommendation.
    *   Highlight conflicts (e.g., the Purist wants a richer model, the
        Pragmatist wants less) — the conflict is the question to put to a
        human. Inside `/ship-plan`, state the conflict with a recommendation
        and do not ask; ship-plan's review procedure triages it.
    *   Provide a final recommendation that weighs these views, with the
        specific improvements it implies.

Use this structured approach whenever a review with personas is requested.
