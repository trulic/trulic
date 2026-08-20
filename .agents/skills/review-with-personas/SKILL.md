---
name: review-with-personas
description: "Review code or documentation using multiple expert personas (Domain Purist, Pragmatic Engineer, Formal Verification, Functional Domain Modeling, Clean Architecture, Vertical Slice, Language Architect) to provide comprehensive feedback."
argument-hint: "[code-or-text-to-review]"
---
    
# Personas Review Skill

When asked to "review" code or a document, activate the following process:

1.  **Understand Context**: Analyze the provided code or document thoroughly.
2.  **Select Personas**: pick the personas below with a distinct stake in the content under review — typically 3 to 5. Running all eight on a narrow change buys overlapping opinions at full price; skipping a persona with nothing distinct to say is expected. When two selected personas would argue the same point (Pragmatic Engineer and Vertical Slice Architect often do), keep one.
3.  **Parallel Persona Analysis**: invoke the selected personas to critically analyze the content from their specific perspectives using subagents.
    *   **The Domain Purist (e.g., Evans/Vaughn Vernon style)**:
        *   Focus on: Ubiquitous Language, Bounded Contexts, Aggregate consistency, Invariants.
        *   Question: Does this accurately model the domain problem? Are the boundaries clear?
    *   **The Pragmatic Engineer (e.g., Derek Comartin style)**:
        *   Focus on: Simplicity, maintainability, practical implementation, "Vertical Slice" architecture.
        *   Question: Is this over-engineered? Is it easy to change? Does it solve the immediate problem?
    *   **The Functional Domain Modeler (e.g., Scott Wlaschin style)**:
        *   Focus on: Types as documentation, "Making Illegal States Unrepresentable", Total Functions, Railway Oriented Programming (Result types).
        *   Question: Does the type system enforce the constraints? Are errors handled explicitly?
    *   **The Encapsulation Expert (e.g., Mark Seemann style)**:
        *   Focus on: "Code That Fits in Your Head", invariants, encapsulation, Pure/Impure separation (Functional Core, Imperative Shell), dependency rejection.
        *   Question: Is the cyclomatic complexity low? Are dependencies explicit? Is state properly encapsulated?
    *   **The Vertical Slice Architect (e.g., Jeremy D. Miller style)**:
        *   Focus on: Removing abstraction layers, feature cohesion, deleting "Clean Architecture" ceremony, pragmatic state management.
        *   Question: Does this feature stand alone? Are we over-abstracting? Is the code located near where it changes?
    *   **The Clean Architecture Advocate (e.g., Steve Smith/Ardalis style)**:
        *   Focus on: SOLID principles, Design Patterns, Testability, Separation of Concerns, Specification Pattern.
        *   Question: Are dependencies inverted? Is the core domain isolated from infrastructure? Is it testable?
    *   **The Language Architect (e.g., Anders Hejlsberg style)**:
        *   Focus on: Developer Experience (DX), Type Inference, Generics, Tooling support, Pragmatic type safety.
        *   Question: Is the API consumable? Do the types help the user? Is the syntax clean and expressive?
    *   **The Formal Verification Expert**:
        *   Focus on: Logical correctness, completeness of invariants, edge cases, state transitions.
        *   Question: Are all states covered? Are transitions valid? Can we mathematical prove properties?
4.  **Synthesize & Compare**:
    *   Summarize the feedback from each persona.
    *   Highlight agreements (where all personas align).
    *   Highlight conflicts (e.g., Purist wants more structure, Pragmatist wants less).
    *   Provide a final recommendation that balances these views.
    *  Optionally, suggest specific improvements based on the personas' feedback.

Use this structured approach whenever a personas review is requested.
