# Trulic, the Critter Stack, and Stoat

Research date: 2026-09-29. Trulic source: `4014682e17e5c61a9505c782ba962597961b91fa`.

This is a source review, not an integration test or an adopted design. External documentation describes a moving product. No Stoat installation or application execution was performed.

## Relationship

Trulic can supply the business-rule core of a Critter Stack application. The closest overlap is executable specifications and derived documentation; the scopes differ at the application boundary. Trulic owns decisions, invariants, transitions, and pure event processing. The host owns persistence and orchestration. See [Trulic's scope](../../README.md#where-trulic-sits) and [event/projection example](../../examples/EventsAndProjections.trulic).

Miller's [September 25 roadmap](https://jeremydmiller.com/2026/09/25/critter-stack-roadmap-critterwatch-1-1-spec-driven-development-and-event-modeling/) connects event modeling, application scaffolding, Bobcat specifications, and Stoat agent coordination. Multiple modeling inputs feed a shared semantic model. His concern about intermediate DSLs is whether they improve on writing C#/F# directly. This is a useful challenge for Trulic: its justification must be enforceable semantics and verification, rather than shorter scaffolding syntax.

| Concern | Relevant tool | Relationship to Trulic |
| --- | --- | --- |
| Domain decisions and allowed state changes | Trulic | Owns executable rule semantics |
| Command handling and persistence integration | Wolverine and an event store | Host for generated C# through an adapter |
| Application acceptance specifications | Bobcat | Tests the application around the domain core |
| Application topology and runtime observations | CritterWatch | Complements Trulic's rule documentation |
| Agent memory and coordination | Stoat | Development workflow around the compiler |

Wolverine documents pure handlers, state loading, decider functions, and explicit storage effects. These make the integration structurally plausible, but do not establish compatibility with Trulic's return types. [Wolverine persistence helpers](https://wolverinefx.net/guide/handlers/persistence).

Bobcat's repository describes Gherkin and C# specifications, shared rendering, and event-model descriptors. It also records a boundary: specification descriptors are not necessarily visible in the application's own export because test assemblies reference the host in the opposite direction. An integration must preserve that distinction. [Bobcat repository notes](https://github.com/JasperFx/bobcat/blob/main/CLAUDE.md).

CritterWatch documents an application flow diagram assembled from code, declarations, and runtime observations. Such a diagram describes connections and observations; it does not establish that a business predicate holds for every input. [CritterWatch event modeling](https://critterwatch.jasperfx.net/ui/event-modeling).

## What Trulic adds

Trulic source is the implementation of the rule, with executable claims beside it. `verify` checks examples, `conjecture` samples inputs, and `proof` attempts universal claims within the supported encoding. Unsupported or unresolved claims remain distinct from verified claims. This is more specific than deriving a readable specification from an integration test. See [language verification semantics](../language-reference.md#6-verification--attached-verification-blocks) and the [verification vocabulary](../../CONTEXT.md).

Do not extend this argument to whole-system correctness. Trulic does not prove delivery, transaction boundaries, retry behavior, serialization, or integration with a database. Its README also explicitly identifies the language as an early preview with gaps against its intended guarantees. The full verification gate is `trulic compile verify`; ordinary `dotnet build` does not run it. See [ADR-0016](../adr/0016-verification-channels-not-dotnet-build.md).

The conceptual connection to event sourcing already exists: emitting functions return a primary result with ordered events; projections compute state from events. The runtime exposes [DomainOutcome<T>](../../src/Trulic.Runtime/DomainOutcome.cs). [EmitsContractTests](../../src/Trulic.Compiler.Tests.E2E/EmitsContractTests.cs) owns regression coverage for ordering, multiplicity, and rejection behavior. These tests were inspected, not rerun for this research.

## Stoat

The September 25 announcement places Stoat before its intended first release and says its documentation is provisional. It describes commercial distribution bundled with AI Skills or CritterWatch. Release timing is an intention, not a confirmed release. [Roadmap](https://jeremydmiller.com/2026/09/25/critter-stack-roadmap-critterwatch-1-1-spec-driven-development-and-event-modeling/).

A more concrete first-party implementation account describes memory stored as event streams in Fisher/SQLite. Revisions retain attribution and history. Recall uses full-text search immediately; optional embeddings add semantic retrieval asynchronously. This is the author's implementation report, not an independently executed test. [September 16 implementation account](https://jasperfx.net/news/full-text-vector-hybrid-search-across-the-critter-stack#how-stoat-uses-it).

The newer [Stoat introduction](https://stoat.jasperfx.net/guide/) says Stoat owns the design-time console, model, work, memory, and run evidence; Bobcat owns specification formats and execution. Their integration uses HTTP. This supersedes the older placement of the console in Bobcat's repository notes above.

Its [plan model](https://stoat.jasperfx.net/guide/plans) spans repository work, package dependencies, slices, and test gates. Readiness follows observed facts; claims are leases, and releasing a claim does not complete the node. Its [MCP reference](https://stoat.jasperfx.net/reference/mcp-tools) exposes planning, memory, and test evidence. In particular, slice coverage distinguishes missing specification bindings from bindings without execution evidence.

The [event-model canvas guide](https://stoat.jasperfx.net/guide/event-model) describes descriptors assembled from handlers, projections, scenarios, and curated model files. It reports source disagreements and specification evidence. This provides a place to attach Trulic claims, but does not itself verify their predicates. That integration is a proposal.

The documented [`stoat run-plan`](https://stoat.jasperfx.net/guide/run-plan) claims ready slices, starts external coding agents in isolated worktrees, and evaluates completion from specification evidence. A successful process exit is insufficient. Retries and parallelism are bounded, and it leaves merge decisions outside the runner. This overlaps with the repository's [ship-plan workflow](../../.agents/skills/ship-plan/SKILL.md), although shared workflow concerns do not establish interchangeable capabilities.

The [installation guide](https://stoat.jasperfx.net/guide/installation) describes version 0.5.0 as an early package published to reserve the name and specifies BSL 1.1 licensing. Do not read the package's existence as evidence that the announced first product release is complete. Stoat documentation was retrieved directly over HTTP; the public repository was unavailable to this review, so these are documented capabilities rather than code-verified findings.

For Trulic development, that memory could retain investigation context across agent sessions. It would still be supporting context: compiler source, committed specifications, and current verification results remain the authority for behavior. This is an architectural recommendation, not a documented Stoat integration.

The [Stoat dogfood log](https://stoat.jasperfx.net/sdd-dogfood-log) records investigations into undiscovered scenarios, missing CI coverage, and assertions that did not isolate their claimed rule. It also records deliberate rule deletion to challenge a check. This aligns with Trulic's requirement that a verification surface must be able to go red. These are historical findings, not claims that the defects remain open.

## A bounded integration experiment

Start with one order command in a Wolverine/Marten host. A thin C# adapter supplies state and capabilities to Trulic, maps rejection to the application response, and commits successful events through the host transaction. Bobcat then checks the public command, persisted events, and resulting read model. Trulic checks the rule independently. This is a proposed experiment, not working sample code.

The adapter must explicitly handle event type serialization, stream identity, concurrency, ordered effects, and rejection without persistence. A Trulic projection can supply the state transformation, but the host still chooses streams, partitions, checkpoints, and execution lifecycle.

A second experiment could export Trulic metadata into the JasperFx event model. The [documentation schema](../spec/doc-artifact.schema.json) already represents transitions, projections, claims, verdicts, and requirement references. It is not a complete event-model interchange format: the function definition lacks an emitted-event contract field, and Trulic does not know HTTP routes, queues, or host subscriptions. An exporter needs compiler-owned semantic data plus explicit host bindings. Verification rows cannot stand in for an exhaustive event inventory.

Keep these evidence classes separate in any combined view: a declared rule, a successful example, a discharged proof, and an observed production path. A requirement reference through `fulfills` supplies traceability; the reference alone supplies no proof.

The recommended product direction is a verified domain core that ordinary .NET hosts can call. Demonstrate that boundary before extending Trulic into application scaffolding or agent coordination.

## Open-issue triage for a Wolverine sample conversion

On 2026-09-29, the GitHub CLI returned 169 open issues in `trulic/trulic`. This initial triage reads their current descriptions; it does not reproduce their defects on the current compiler. The sample-specific assessment below narrows it.

There is no demonstrated prerequisite that blocks every small conversion. The following issues become prerequisites when the selected slice needs their affected behavior:

| Issue | Conversion impact | Initial experiment |
| --- | --- | --- |
| [#821](https://github.com/trulic/trulic/issues/821) | Local project references omit package wiring; mixed test runners can skip verification | Explicitly configure the references and run `compile verify` as its own gate; confirm rows execute |
| [#669](https://github.com/trulic/trulic/issues/669) | Consuming a directly or transitively emitting function can retain the `DomainOutcome` wrapper | Fix before relying on composed emitting rules; a single host-facing emitting function avoids the reported composition pattern |
| [#707](https://github.com/trulic/trulic/issues/707), [#860](https://github.com/trulic/trulic/issues/860) | Nested rejecting calls fail lowering; matching or rendering rejecting calls can mishandle the result | Fix when the rule needs these forms; supported statement-level propagation can suffice for a small slice |
| [#633](https://github.com/trulic/trulic/issues/633), [#652](https://github.com/trulic/trulic/issues/652), [#614](https://github.com/trulic/trulic/issues/614) | Transition guards/updates involving nested fields, intrinsic receivers, or lambdas can emit invalid C# | Check the actual lifecycle before deciding which repairs are required |
| [#974](https://github.com/trulic/trulic/issues/974) | Host constructors and `default` can bypass refined-alias validation | Use validated construction in the adapter; do not claim arbitrary host construction preserves validity |
| [#631](https://github.com/trulic/trulic/issues/631) | Aliased collections/elements can lose conversions during emission | Relevant when the migrated model uses those collection forms |

[#694](https://github.com/trulic/trulic/issues/694) groups effect-lowering work; individual open children establish the concrete scope. Do not require its historical child list to close wholesale without checking current state.

The deferred [C# adapter language proposal #28](https://github.com/trulic/trulic/issues/28), [saga proposal #20](https://github.com/trulic/trulic/issues/20), and [ASP.NET boundary adapter #352](https://github.com/trulic/trulic/issues/352) need not precede a thin handwritten host adapter. [Sample application #273](https://github.com/trulic/trulic/issues/273) is a related adoption deliverable, not a compiler prerequisite.

Recommendation: choose one command with a success, a domain rejection, emitted events, and a read-model assertion. Preserve the sample's existing host tests. Run the Trulic verification gate explicitly, then admit the compiler fixes that this slice actually requires. For a representative conversion with composed rules, prioritize #669 and #707/#860 before broad ergonomic work.

## OrderSagaSample assessment

The follow-up names [OrderSagaSample](https://github.com/JasperFx/wolverine/tree/d00a3ed2a6326c62a6f8d67c13d4b9288e4f81b5/src/Samples/OrderSagaSample). Source was inspected at Wolverine commit `d00a3ed2a6326c62a6f8d67c13d4b9288e4f81b5`; neither the application nor its tests were run. The [samples guide](https://wolverinefx.net/guide/samples) identifies it as a stateful saga example with Marten.

[OrderSaga.cs](https://github.com/JasperFx/wolverine/blob/d00a3ed2a6326c62a6f8d67c13d4b9288e4f81b5/src/Samples/OrderSagaSample/OrderSaga.cs) contains only an ID as authored saga state. Starting creates the saga and a timeout message delayed one minute. Completion and timeout each call `MarkCompleted`; a missing completion target is logged. There are no payment, inventory, amount, or collection rules. The timer is scheduled at creation; the source does not implement a sliding inactivity deadline, despite the README's wording.

[Program.cs](https://github.com/JasperFx/wolverine/blob/d00a3ed2a6326c62a6f8d67c13d4b9288e4f81b5/src/Samples/OrderSagaSample/Program.cs) keeps HTTP dispatch, Marten persistence, and saga processing in the host. This is a persisted saga example, not an event-sourced order aggregate with projections. The existing [OrderSagaTests.cs](https://github.com/JasperFx/wolverine/blob/d00a3ed2a6326c62a6f8d67c13d4b9288e4f81b5/src/Persistence/MartenTests/Saga/OrderSagaTests.cs) checks that a started order exists and is not completed. That file does not assert completion deletion, timeout deletion, or a late timeout after completion.

For this sample, the earlier generic prerequisite list contracts substantially:

- #821 remains relevant to wiring a local compiler and an explicit verification gate.
- [#936](https://github.com/trulic/trulic/issues/936) can produce terminal-state warning noise if the conversion introduces a Trulic transition graph. It need not block execution; a plain pure decision function need not introduce that graph.
- #669, #707/#860, #633/#652/#614, and #974 are not inherent requirements of the existing logic. Introducing composed effects, nested guards, or refined aliases would expand the experiment.
- #20 is unnecessary when Wolverine retains scheduling and saga lifecycle. Trulic can return ordinary decision data for a C# adapter to interpret. This does not establish support for native Trulic scheduling or saga orchestration.

OrderSagaSample is therefore a reasonable small integration check, with little business-rule content to demonstrate Trulic's value. Preserve observable behavior before adding domain rules. Baseline host checks should cover creation and timeout scheduling, completion deletion, timeout deletion, and delivery after the saga has disappeared. Trulic verification alone cannot establish those host behaviors.

### Other samples inspected

At the same Wolverine revision, CQRSWithMarten contains a reusable rule: completing charting requires the provider's Charting status. That guard appears across multiple adapters. Its provider eligibility method, however, is a placeholder returning true. It also has event-to-state projections. This is a possible second exercise, but its broader domain vocabulary does not imply broad implemented policy. See [ProviderShiftEndpoint.cs](https://github.com/JasperFx/wolverine/blob/d00a3ed2a6326c62a6f8d67c13d4b9288e4f81b5/src/Samples/CQRSWithMarten/TeleHealth.WebApi/ProviderShiftEndpoint.cs) and [Providers.cs](https://github.com/JasperFx/wolverine/blob/d00a3ed2a6326c62a6f8d67c13d4b9288e4f81b5/src/Samples/CQRSWithMarten/TeleHealth.Common/Providers.cs).

IncidentService offers a more useful next step for domain outcomes. [CategoriseIncident.cs](https://github.com/JasperFx/wolverine/blob/d00a3ed2a6326c62a6f8d67c13d4b9288e4f81b5/src/Samples/IncidentService/IncidentService/CategoriseIncident.cs) rejects categorization of a closed incident. [CloseIncident.cs](https://github.com/JasperFx/wolverine/blob/d00a3ed2a6326c62a6f8d67c13d4b9288e4f81b5/src/Samples/IncidentService/IncidentService/CloseIncident.cs) produces nothing for an already closed incident; otherwise it emits closure and schedules archival after three days. Stronger closure guards in that file are commented out, so they are not existing behavior to preserve.

Recommendation: OrderSagaSample for the smallest lifecycle integration; IncidentService for the first comparison of rejection, no-op, events, and scheduled host work. Keep scheduling in Wolverine in both. Neither unchanged sample establishes Trulic's suitability for a large, rule-heavy domain.
