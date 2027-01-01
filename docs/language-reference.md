# Language Reference

> [Back to README](../README.md) | [Usage Guide](guide/README.md) for a practical introduction

A pure, contract-driven specification language designed for narrative readability and rigid logical guarantees. The name derives from **Truth + Logic**.

## Table of Contents

- [1. Core Principles](#1-core-principles)
- [2. File Structure & Modules](#2-file-structure--modules)
  - [2.1 Function Kinds and Capabilities](#21-function-kinds-and-capabilities)
  - [2.2 Documentation (Living Documentation)](#22-documentation-living-documentation)
  - [2.3 Names and Identifiers](#23-names-and-identifiers)
  - [2.4 Nesting Limit](#24-nesting-limit)
- [3. Type System & Host Mapping](#3-type-system--host-mapping-illustrative)
  - [3.1 Primitives](#31-primitives)
  - [3.2 Physical Quantities (Constrained Aliases)](#32-physical-quantities-constrained-aliases)
  - [3.3 Constrained Aliases](#33-constrained-aliases-validated-types)
  - [3.4 Standard Library and Boundary Types](#34-standard-library-and-boundary-types)
  - [3.5 Unions](#35-unions-sum-types)
    - [3.5.2 Enums](#352-enums-closed-constant-sets)
    - [3.5.3 Cases Named by a Type](#353-cases-named-by-a-type)
  - [3.6 Shapes](#36-shapes-domain-records)
  - [3.7 Entities](#37-entities-identity-bearing-records)
  - [3.8 Traits](#38-traits-polymorphic-contracts)
  - [3.9 Generic Types](#39-generic-types)
  - [3.10 Optionality](#310-optionality-the-air-lock)
  - [3.11 Defects vs. Rejections (ADR-0009)](#311-defects-vs-rejections-adr-0009)
  - [3.12 Collection Operations](#312-collection-operations-multi-paradigm)
  - [3.13 Iteration](#313-iteration-bounded)
  - [3.14 Read Models](#314-read-models)
  - [3.15 Type Inference](#315-type-inference)
- [4. Functions & Execution Model](#4-functions--execution-model)
  - [4.1 Function Kinds](#41-function-kinds)
  - [4.2 Signature & Return Types](#42-signature--return-types)
  - [4.3 Operators See Plain Values](#43-operators-see-plain-values)
  - [4.4 Capability Access](#44-capability-access-in-contextual-functions)
  - [4.6 Typed .NET calls](#46-typed-net-calls)
  - [4.7 Decision Tables](#47-decision-tables-combinatorial-logic)
  - [4.8 Arithmetic Division and Rounding](#48-arithmetic-division-and-rounding)
  - [4.9 Module Constants](#49-module-constants)
- [5. With Expressions & Immutable Updates](#5-with-expressions--immutable-updates)
- [6. Verification & Attached Verification Blocks](#6-verification--attached-verification-blocks)
  - [6.9 Universal Claims](#69-universal-claims-verify--forall)
  - [6.10 Sampling When Z3 Refuses](#610-sampling-when-z3-refuses)
  - [6.12 Mutation Analysis](#612-mutation-analysis)
- [7. Domain Events](#7-domain-events-first-class-event-emission)
- [8. Attached Examples](#8-attached-examples)
- [9. Typed Tags & Governance Metadata](#9-typed-tags--governance-metadata)
- [10. Standard Library Modules](#10-standard-library-modules)

---

## 1. Core Principles

- **Deterministic Logic**: `pure` is the default; `contextual` can access declared capabilities while remaining deterministic.
- **Contract-First**: Behavior is defined via explicit preconditions and data invariants (`check`). Validation is **fail-fast**; only the first failing invariant is reported.
- **Verified Builds (Specification Runner)**: Verifications are not unit tests that can be skipped. They are executed by a verification runner against the domain logic artifacts produced by tooling. If a verification fails during execution, the build fails.
- **Logic Completeness via Contract-Based Scenario Obligations**: Tooling enforces complete specification of public contracts through deterministic, contract-driven obligations.
  - **Contract Verification Obligations**: Visibility sets the own-row requirement; rejection evidence follows the contract (§6.6.1).
  - **Outcome Obligation**: The [owner and entry-domain rule](#outcome-owners-and-entry-domains) defines the coverage obligation (§6.6.1). [Cyclomatic complexity](#662-cyclomatic-complexity-cc) defines the source measure and optional ceiling (§6.6.2).
  - **No Dead Contract Members**: Declared rejection kinds must meet the producer and evidence rules in [§6.6.1](#661-contract-verification-obligations).
  - **Closed Rejection Set**: Functions cannot reject with kinds not declared in their contract.
  - **Build Enforcement**: Missing verification obligations or undeclared rejections cause the build to fail.
- **Safe Semantics**: A list lookup returns an `Option`. Arithmetic, conversions and list updates can raise a defect (§3.11).
- **Null-Free Core**: `null` does not exist within the language. Missing data is exclusively modeled via `Option<T>`.
- **Explicit Capabilities**: System capabilities (time, causality, collation) are explicitly declared per `contextual` function, not globally available.
- **Valid by Construction**: Domain types are valid by construction. If a value exists inside Trulic, it is guaranteed to be valid. Invalid data may only exist outside Trulic at the host boundary.
- **Typed .NET calls**: The host builds domain values before it calls a rule ([§4.6](#46-typed-net-calls)). See §3.3 and §3.6 for the checks at entry.

## 2. File Structure & Modules

- **Extension**: Source files use `.trulic`.
- **Module Definition**: Files declare a module namespace.
- **Visibility**: Types, constants and ordinary functions are public by default. `private` restricts a declaration to its module.

Write `private` before `type`, `trait`, `union`, `enum`, `error`, `shape`,
`entity`, `const`, `pure` or `contextual`. Imports cannot expose a private declaration,
including qualified and member spellings (`TRULIC2176`), and the example of a
private type read through a qualifier or the module path
(`L.Item.One.Part`, `Audit.Lib.Item.One`). A caller can reach a public
namesake in the same or another imported module. Intrinsic members keep their
name beside a private namesake. A public declaration
cannot expose a private type in its signature, fields, cases or rejection
contract (`TRULIC2177`). A public shape may fulfil a private trait. Private
declarations emit as internal C# declarations.

The generated `<ModuleLeaf>Functions` class is public if at least one function
or constant is public. Otherwise the class is internal. This rule includes
extern modules.

**Boundary parsers and JSON.** Public types keep their boundary parsers and
JSON converters. A private type normally has neither. Trulic keeps the wire
format of events, records that implement public traits, and the recipients
and rejections of keyed delivery. This includes nested payloads and concrete
type arguments. A private type in such a value stays internal.
The checks for wire names and parser types still apply to private declarations
(`TRULIC2198`, `TRULIC2052`). See [ADR-0138](adr/0138-private-declarations-at-the-host-boundary.md).

A bare `extern` remains library-internal and importable by other Trulic modules;
`public extern` also exposes a host wrapper (ADR-0005). `private extern` is
invalid. Documentation retains private declarations in a marked Private section
and records every type's and function's visibility in `docs.json`. Verification
obligations follow §6.6.1.

Across a project ([ADR-0050](adr/0050-projects-references-and-workspaces.md)),
a module imports only from a project its own project lists in `references`
(`TRULIC2195`), and it reaches only what that project exports: a declaration
that is neither `private` nor a bare `extern` (`TRULIC2196`). These are the
declarations that emit as public in the project's host unit.

A project's `layout` in `trulic.json` ([ADR-0058](adr/0058-standalone-domain-library-boundary.md))
defaults to `"library"` (a standalone domain library; invalid values or setting
`layout` on a workspace fail with `TRULIC4023`). Under `"library"`,
`dotnet build` accepts only generated domain code, required
SDK infrastructure (without `<InternalsVisibleTo>` or arbitrary assembly
attributes), and C# files named by this project's `extern module ... impl "..."`
clauses; any other C# input or non-Trulic source generator fails with locked
error `TRULIC4024`; `trulic compile` reports `TRULIC4024` only for a project
folder without a `.csproj`. In both `"library"` and `"in-host"` layouts, and in
both commands, any unrelated host declaration or conditional compilation inside
a declared `impl` file fails with locked error `TRULIC4025`. Setting `"layout": "in-host"` permits handwritten host C# beside
`.trulic` files in the same assembly while preserving public construction and
restoration rules.
- **Module-Level Rationale**: High-level business context and documentation lives at the module level.

```trulic ignore
module Finance.Banking

rationale {
  Banking operations follow strict regulatory requirements
  for transaction validation and audit trails. All money
  movements must be traceable and reversible within 30 days
  per federal guidelines.
}

import Finance.Common
```

### Module identity

A module's identity is its full dotted name — `import`, `fulfills`, doc-artifact
identity, and duplicate-module detection (`TRULIC2060`) all key on it. Two
modules may not share a name.

By default the identity is exactly what the `module` header declares. A project
may instead derive it from folder structure with `module_names` in `trulic.json`
(ADR-0014):

```json
{ "module_names": { "mode": "folders", "root": "src/domain", "prefix": "Acme" } }
```

Under `folders`, the identity is composed as **prefix + folder segments
(relative to `root`) + declared leaf**. So `src/domain/billing/orders.trulic`
declaring `module Orders` has identity `Acme.billing.Orders`; a dotted leaf
(`module pricing.Discounts`) appends verbatim. Folder segments are taken as-is —
the only mapping is `-` → `_`, with no case normalization (casing conventions
belong to emitters). `extern module`s follow the identical rule.

Constraints under `folders`:

- A file outside `root` is a hard error (`TRULIC2071`).
- A folder segment that is not a legal identifier after the `-` → `_` mapping is
  a hard error (`TRULIC2072`).
- Sibling folders that differ only by case or by `-`/`_` are refused on every OS
  (`TRULIC2073`) so identity stays portable across case-insensitive filesystems.
- The `module` declaration supplies the leaf; a filename that does not match the
  declared leaf is an advisory lint (`TRULIC6005`), not an error. The comparison
  is made on canonical (NFC) names, so a filesystem that reports a decomposed
  filename does not manufacture a mismatch between two identical-looking names
  (§2.3).

Moving a file across folders therefore renames the module. An import that no
longer resolves but matches an existing module on leaf and declaration shape is
reported with a "did it move to `…`?" hint.

### Qualified names

A dotted name is resolved on its **head** — the first segment. The head may be a
binding or field in scope, a declared or imported type, a function, a variant, or
a spelling that names an import: its `as` alias, or the module path's last
segment when the import has no alias, and the full dotted path. An alias
replaces the last segment ([ADR-0070](adr/0070-an-import-reaches-only-what-it-lists.md)).
A module may also name its own declarations fully qualified.

```trulic ignore
import Finance.Common.Rates as R

R.Bracket.Low            // as-alias
Finance.Common.Rates.Bracket.Low   // full module path
```

Under that import, `Rates.Bracket.Low` is `TRULIC2002`, or `TRULIC2001` as the
owner in a rejection position that the next paragraph lists. The message
names the alias, and `trulic compile fix` writes `R.Bracket.Low`. A field or a type named `Rates` keeps its own meaning.

An import list limits every spelling of the import. A qualifier reaches only
the names its import brings in, so under `import Hf.Lib as L { Make }`,
`L.Fig.Circle(n)`, `L.Fig.Circle { R: n }`, `Hf.Lib.Fig.Circle(n)` and the arm
`L.Fig.Circle(r) =>` are `TRULIC2002`. `trulic compile fix` adds `Fig` to the
list. The same holds in a `reject` and in a transition's `check … rejects` and
`otherwise rejects`, and in a `rejects` clause, a function's or a type's
`check … rejects`, a fact's check and a `rejects` row, where the refusal is
`TRULIC2001` (§4.2, §6.1.3). A private type stays `TRULIC2176`, and no fix
lists it. An arm of the handling form is the one exception:
it may name a kind of the callee's error through any import of the declaring
module, so `L.MathError.Bad(why)` and `L.MathError.Bad { Why: why }` match over
`L.Risky(n)` under `import Hf.Lib as L { Risky }` (§4.2, "The handling form").

An alias the module declares is reached the same way, when the list brings it
in: `L.LFig.Circle(n)` and `L.LColor.Red`, over the module's `type LFig: Fig`
and `type LColor: Color`, build their owner's case.

An alias also reaches a type that a declaration of this module shadows. Beside
a local `union Fig`, `import Hf.Lib as L { Fig }` leaves the bare `Fig` and its
cases local, and `L.Fig.Circle(n)` builds, matches and compares the library's
`Fig`. The two types stay apart: a library `Fig` at a local `Fig` slot is
`TRULIC2147`. Without an alias, the same import is `TRULIC2003` at the import,
and two imports that bring a bare name from different modules stay an error.

A case is written after its owner: `Status.Full(n)`, `L.Status.Full(n)` and
`LStatus.Empty`, and so is a check's rejection: `Code.Low`. Generated C# holds
them in a nested `Variants` class, but Trulic source does not:
`Status.Variants.Full(n)` and `Code.Variants.Low` are **`TRULIC2209`**, and
`trulic compile fix` drops `.Variants`. A type or a member named `Variants` keeps
its own reading: over a library's `type Variants: Status`, `L.Variants.Full(v) =>`
matches that alias's case.

The segments after the head are a type, a variant, or a member, each resolved by
its own rules; a head that resolves to nothing at all is `TRULIC2002`. A
segment after a declared type names something only where it is one of the
type's cases, nested types, functions or examples, or a rejection the type's
alias or record checks declare (`Code.Low`, read further as a case is: a
member read after it is one of the intrinsics, or the `Message` its check
states, whose members read as a `String`'s do (`Code.Low.Message.Text`);
and through an alias, `Acct.Negative` over `type Acct: Account`, it is the
declaring owner's rejection). Any
other segment names nothing, whatever follows it: `Color.Nope.Red`,
`Point.Nope.Text` and `Point.Text`, over `shape Point`, are `TRULIC2157`
(§3.15.2), in a value and in a pattern alike. A function is no value, so a path
that starts at its name, such as `Clamp.Text`, is `TRULIC2157` too. A segment after a case reads a
member of the case's value, and one the value does not declare is `TRULIC2123`
at that segment, in a pattern too: `Color.Red.Nope =>` and
`Color.Red.Text.Nope =>`. A later member hides none: `LColor.Red.Value.Text`,
over `type LColor: Color`, is `TRULIC2123` at `Value`, since an alias's case
is a value of the base, which carries no `Value`. The case of a generic union
read this way names its instance as the case does alone: `Box<String>.Empty.Text`
runs, and `Box.Empty.Text`, where nothing pins `T`, is `TRULIC2157`, as
`Box.Empty` is (§3.15). A pattern whose path reads a member off a case,
such as `Color.Red.Text`, is a value and not a case, and is `TRULIC2131`
(§4.7.6). A member
segment reads the same at any position and from any root: `Subject.Sample.Items.FirstOrNone`
and `Zone.Utc.Text.Length` lower as `xs.FirstOrNone` and `s.Text.Length` do on a value,
and a member the path's type does not carry is `TRULIC2122`. A root that names
a declared example reads the same through any of the three import spellings
(#1138). `R.Holder.Sample.Items.FirstOrNone`, `Rates.Holder.Sample.Items.FirstOrNone` and
`Finance.Common.Rates.Holder.Sample.Items.FirstOrNone` type, judge and lower as
`Holder.Sample.Items.FirstOrNone` does. A user function called on such a path, or a
chain of them such as `R.Holder.Sample.Name.Twice().Twice()` for a user
function `Twice`, reads as it does on a value.
A type named like the first segment of an import spelling can declare an
example named like the next segment. Then the root has two readings, and
**`TRULIC2130`** refuses the path wherever it is written: a value, a `verify`
row, an `example` value, and a `match` pattern. For example, under
`import Probe.Lib as Wrap`, `Wrap.Holder.Sample.S` with a local `shape Wrap`
that declares `example Holder` (#1153). Rename the type. You can also rename
the import alias when the spelling is an alias that no other import spells,
or else the imported type. When only one of the two examples exists, the path
reads that one. A head that a parameter, a lambda parameter or a payload
binder names is a value, and roots no example.
The bound head tells a **member path** from a module-qualified
reference — `Contact.Email.Length` reads identically whether `Contact` is a
field or an imported module. A parameter, lambda parameter, or match payload with that name
takes the value-headed reading. A member that its bound type does not declare is
`TRULIC2123`. If the value has the same declared type as its name, the established
`Color Color` form such as `Tier: Tier` retains the static `Tier.Gold` reading,
in a `check` as in a body, and every tier reads it so: `check Phase == Phase.Open`
over `Phase: Phase` is the field on the left and the case on the right.
A `rejects` head reads a field the same way, in a shape's or an entity's
check as in a transition: beside a field `Kind: Integer`, `rejects Kind.Bad`
is the field's member `Bad`, which is `TRULIC2123`. The head is the field
whatever else is named like it: an `error Kind`, an alias `Kind` whose checks
name rejections of their own, a `shape` or an `enum Kind`, or nothing at all.
This code also refuses a field-headed value where a rejection is due, even
when the member exists: a record's check rejects with a rejection, not a
value. The rule includes a call to an intrinsic the field's type declares,
such as `Kind.contains("a")` over `Kind: String`.
A transition may reject with a value: the member of a field, as here, at any
depth (`Kind.Inner.Bad`), the member of a parameter (`rejects k.Bad` over
`k: Holder`), a field itself (`rejects Err` over `Err: Fault`), a
parameter itself (`rejects why` over `why: Fault`), or a call to a declared
function (`rejects Pick(x)` over `pure Pick(x: Integer): Fault`). The name the
call resolves to decides it: a case of an error, a union or a record is not a
function, so a bare `rejects Bad(1)` or `rejects Light(x)` is still
`TRULIC2095`. A landing such as `rejects EA(E.Bad)` over `type EA: E` is a
value of its alias, as a function's result is. The
rejection is a value, so a call to a function that rejects or emits there is
`TRULIC2141`. This holds for a
command's `check` and `otherwise rejects`, and for a fact's `check`, where
the head may also read the fact's own binding (`rejects e.Bad` under
`Hit e`) or a payload field the head binds (`rejects w` under `Hit(w)`). The
value's type decides it, not the owner its spelling looks like. A declared
error, through any alias chain, is the error the block rejects with, as the
module that declares it declares it: over `shape Holder { Bad: Fault }`,
`rejects Kind.Bad` rejects with `Fault`, and its row names the `Fault`
member the value holds. The generated code spells that error from its module
and needs no import of it, but a row or an arrow's `check` that names the
error does, since it writes a member of it: over `Fault` declared in `P.L`,
`rejects Fault.Worse` needs `import P.L { Fault }`, and a row's refusal
names that import. A row may instead write the member alone
(`rejects Worse`), which is read in the block's error. Where a type the
module declares or imports already holds that name, the import collides with
it, so the help and an arrow's remedy say to rename that type or leave it out
of its import first; an arrow may instead reject with the field's value the
block reads (`check n != 7 rejects Kind.Bad`), which names no type. A value of
a built-in error such as `ExternFault` is **`TRULIC2059`**, as a built-in
owner is, and a value of any other type is **`TRULIC2103`** at the
rejection. A record's check has no such reading: its value is `TRULIC2123`,
as above. The docs and the hover show the error beside the spelling
(`Kind.Bad: Fault`).
A head that names no value is an owner, and an owner nothing declares is
`TRULIC2001` (§4.2). A named construction (`rejects Kind.Bad { X: 1 }`)
always names its owner, which judges its member (`TRULIC3004`).
A value whose type wraps a union of its name, such as `Status: Option<Status>`,
`Status: List<Status>` or an alias over either, reads a variant of that union
the same way: `Status.Draft`, `Status.Ready(2)` and the pattern
`Some(Status.Draft)` name the variant (#1127). When the wrapper answers the
member itself, the path has two readings and **`TRULIC2130`** refuses it:
`Status.Value` over `Status: Option<Status>` with a variant `Value`, or
`Status.Draft` over `Status: Box<Status>` with `shape Box<T> { Draft: T }`.
Rename the value: then `Status.Value` reads the variant, and the new name
reads the member.
With no value binding, the head may resolve to a local or imported declaration.
A call on a qualified name must name something. When the head is a value, the
last segment is a member call. A name that is not an intrinsic, a function, or a
variant of the value's own type (the Color Color form) is `TRULIC2002`. A
Color Color call can have two readings: a static member of the value's type (a
built-in constructor or value, or a variant of its union) and a visible
function that takes the value first, at any argument count. An `extern` takes no
receiver, so it is not a second reading. Analysis picks neither, in a body and in
a `verify … forall` row, and refuses the call with **`TRULIC2130`**: `Bytes.FromHex("00ff")` over
`Bytes: Bytes` with a visible `FromHex(b: Bytes, s: String)`. Write
`FromHex(Bytes, "00ff")` to call the function, or rename the value to read the
member. When the head is a module qualifier
(an import spelling or the module's own path), the one name after it must be a
function that the import admits, or `TRULIC2002` refuses the call. A variant
there is written after its union (`Status.Ready(n)`). When the head is also a type that
declares a case of that name with one payload field, or a type case of that name,
and the function takes one parameter, a call with one argument has two readings
and **`TRULIC2130`** refuses it, whatever the function declares: under
`import Test.Cases { Answer }` and `import Test.Events as Answer`,
`Answer.Number(n)` builds the case `Number` of `Answer` or calls the function
`Number` of `Test.Events`. A head of several parts has two readings the same way:
`Cases.Answer` spells the type `Answer` of `Test.Cases`, and it also spells a
module `Cases.Answer` that an import brings. An enum member, a case with more fields, or a call
with other arguments cannot be that case call, and type arguments on the head
(`Answer<Integer>.Number(n)`) name the type, so each has one reading. Write the case after its
union and a module spelling (`Cases.Answer.Number`, or `Test.Cases.Answer.Number` when
`Cases.Answer` is also a module), or another spelling of the import (`Test.Events.Number`), or
rename the import or the type. An alias that the module declares is a second
reading as a function is, except the alias that a type case holds: over
`union Mail(Email, String)` of the module `Docs.Mail`, `Mail.Email(e)` builds the
case. The message offers no spelling for a case of a generic
union, because the case takes its type arguments from the slot.

Call a declared function by name, as in `Clamp(raw, lo, hi)`. An import also
permits a qualifier, as in `Shared.Clamp(raw, lo, hi)`. A wrong positional argument count
gives **`TRULIC2128`**. The method form `raw.Clamp(lo, hi)` gives **`TRULIC2230`**.
When the function is unambiguous, `trulic compile fix` and the editor move
the value before the dot to the first argument. The arguments keep their
evaluation order. Built-in calls such as `rows.filter(p)` and value members
such as `rows.Length` keep their spelling. See [ADR-0082](adr/0082-call-declared-functions-by-name.md).

A call can name its arguments, as in `Shared.Clamp(raw, max: hi, min: lo)`.
Use the exact parameter names. Start with any positional arguments, then
supply the other parameters by name in any order. The rules for
[function rows](#61-the-verify-block) also apply to these labels.
A positional argument after a label gives `TRULIC2179`. A parameter that
the call omits gives `TRULIC2180`. A duplicate gives `TRULIC2181` and an
unknown label gives `TRULIC2182`.

Trulic evaluates each argument once, from left to right, and stops at the
first failure. In `Margin(cost: Cost(expense), revenue: Revenue(sale))`,
`Cost` runs first even if the function declares `revenue` first.
The call inherits capabilities from the caller. Only a row or its `it(…)`
call can supply a capability by name. Built-ins keep positional arguments.
A variant with several fields still takes a record literal.
The editor's **Name arguments** action puts the parameter name before each
positional argument and leaves each argument in place, so the order of
evaluation and the first failure stay the same.
See [ADR-0083](adr/0083-bind-call-arguments-by-name.md).

A built-in's compile-time constructor, such as `Bytes.FromHex("00ff")`, applies
only when the head is the built-in. A value named `Bytes` takes the value-headed
reading, and an import spelled `Bytes` whose module declares `FromHex` owns the
call.

An `as` alias removes the collision with the module path's last segment:
under `import Finance.Common.Rates as R`, a field named `Rates` does not make
an `R.…` path value-headed. A field named `R` does; rename the field, or write
the full path (`Finance.Common.Rates.Bracket.Low`).

### Emit namespace

The Trulic module name doubles as the C# namespace generated code lands in. To
integrate with an existing .NET solution without renaming modules, `trulic.json`
can set a project-wide prefix:

```json
{ "namespace_prefix": "Acme.Billing.Domain" }
```

With this, `module Refunds` emits C# into `namespace Acme.Billing.Domain.Refunds`.
The prefix is always prepended — the module name remains the immutable suffix of
every emit namespace, never replaced (see ADR-0006).

Resolution rules:

1. `trulic.json` `namespace_prefix: P` → `P.{ModuleName}`.
2. Else → the module name unchanged.

The emit namespace is purely a host-binding concern: `import` statements,
`fulfills` references, and documentation identity keep using the Trulic module
name, and the prefix never participates in module identity (ADR-0014). Extern
modules ignore the prefix (their bundled `impl "…"` C# pins the namespace). Two
modules may share a resolved emit namespace as long as their emitted type names
don't collide — a collision is refused with `TRULIC2045` at both declarations.
A type whose full C# name is the emit namespace of another module, or a part of
it, is refused with `TRULIC2045` too: C# reads the name as the namespace.
Generated code reads the runtime's helpers from `Trulic.Runtime`, so a module
whose emit namespace is `Trulic.Runtime` or lies under it, and a type named
`Runtime` in namespace `Trulic`, is refused with `TRULIC2194`. So is an emit
namespace with a reserved keyword of C# in it, such as `Billing.event`.

The emit namespace is a *deployment* concern. To shape module **identity** from
folder structure instead, use `module_names` (see [Module identity](#module-identity)).

The `import` statement has several forms:

- `import Module.Path` — imports all exported types; alias defaults to the last path segment.
- `import Module.Path as Alias` — imports all exported types; the alias replaces the last path segment.
- `import Module.Path { Type1, Type2 }` — selectively imports specific types; a qualifier reaches no others (see "Qualified names").
- `import Module.Path as Alias { Type1, Type2 }` — selective import with an explicit alias.

Two imports of one module may name the same declaration. Each adds its own
qualifiers, and the bare name means that one declaration, so
`import P.Lib as L { E }` beside `import P.Lib as A { E }` binds `E`, `L.E`
and `A.E` to `P.Lib`'s `E` with no conflict.

An import that the module uses nowhere is the warning `TRULIC2232`, and so is a
name of an import list. A name counts as used when the module writes it, or a
case of the type it names, outside its imports. A code span in a doc comment or
a rationale counts too, since the generated documentation links it. An import
with no list counts as used when any name of the other module does, or when the
module writes its qualifier. The editor's quick fix and `trulic compile fix`
remove the unused import or name, unless a comment stands beside it.

A name that the module neither declares nor imports, and that another module of
the system declares, is refused with its usual code: `TRULIC2001` for a type and
`TRULIC2002` for a function or a qualified name (`Color.Red`). The message names
the module that declares it, at each place the name is written, and ends with
the import that brings it in, `import R.C { Line }`. When the module already
imports `R.C` with a list, the message says to add `Line` to that list instead.
`trulic compile fix` and the editor's quick fix write that import. When several
modules declare the name, the message lists them and no import is offered,
because the choice is the author's. A private declaration is no other module's
to offer, and a module that this module imports with no list already brings
every public name. A module that imports this one is named, but the message
says that an import would be a cycle (`TRULIC2081`) and offers none. The fix
never writes a cycle: when two modules each lack a name of the other, it adds
one import, and the other module keeps the cycle message. Only a name that no module
declares gets the edit-distance suggestion (`did you mean 'List'?`). A case of
the missing union in a `match` arm whose subject's type is unknown is refused
the same way, unless its head names something else here (an import's alias, a
function). Over a known subject the arm resolves through the subject's union
(§3.5.1), and an import would not fix an arm that does not. A member read, a
construction or a row input that follows only from the missing name reports
nothing of its own: a read through a call of an unimported function, or
through a field this module writes with an unimported type, included. A
misspelt member of a value whose type holds the name only as an argument
(`xs.Lenght` over `List<Line>`) is still reported.

Practical import usage in this repository:

- Shared aliases module: `examples/Shared.trulic`
- Imported by core rules module: `examples/Core.trulic`

## 2.1 Function Kinds and Capabilities

Trulic distinguishes between two kinds of functions to maintain explicit contracts while supporting necessary system interactions:

### Pure Functions

Pure functions are the default and preferred function kind:

```trulic ignore
pure CalculateTax(amount: Money, rate: Percentage): Money {
  // Fully explicit inputs → outputs
  // Cannot access system capabilities
  // Freely composable
}
```

Characteristics:

- Cannot access the `Moment`, `CauseId` or `Collation` capabilities
- Fully explicit inputs → outputs
- Freely composable
- All dependencies visible in signature
- Preferred for business logic

### Contextual Functions

Contextual functions are boundary adapters that may access explicitly declared system capabilities:

```trulic ignore
contextual LogTransaction(
  amount: Money,
  account: AccountId
): Receipt
  rejects LogError
  using [Moment, CauseId] {
  // Can access declared capabilities: Moment, CauseId
  // Used only where runtime interaction is required
}
```

Characteristics:

- Must be explicitly marked with `contextual` keyword
- Must declare required capabilities with `using [...]` clause after return type
- Capabilities are parameters, not global context
- Used only for system boundary interactions
- Callable only from a scope that holds the capabilities it declares — see [§4.4](#44-capability-access-in-contextual-functions)

### Available Capabilities

The following capabilities can be declared:

| Capability | Trulic type | Host type        | Purpose                                                                       |
| :--------- | :---------- | :--------------- | :---------------------------------------------------------------------------- |
| `Moment`   | `Instant`   | `DateTimeOffset` | Frozen "now" time (UTC) for the execution                                     |
| `CauseId`  | `Uuid`      | `Guid`           | Deterministic causality root for ID derivation (Request/Event/Correlation ID) |
| `Collation` | `Collation` | `Trulic.Runtime.Collation` | Host-supplied linguistic text order |

The Trulic type is what a verify row's capability input is checked and coerced as; the host type is the parameter the generated code declares, and is that Trulic type's own mapping. A `using [...]` clause and a verify-row capability label use the exact declared spelling (`Moment:`, not `moment:`). An explicit capability always needs its label ([§6.1.2](#612-the-it-subject-adr-0012)). No Trulic value has the type `Collation`, so a `Collation` slot takes a literal locale text (`"sv-SE"`), or a `?:` or `match` whose every result is one, and nothing else: a number, a computed `String` such as `"e" + "n"`, or a name bound to a text is `TRULIC2115`, at the leading inputs and in an `it(…)` alike.

The host supplies capabilities explicitly. A `contextual` function or a [transitions block](#361-declarative-state-transitions-transitions-block) declares the capabilities it needs with `using [...]`.
A `pure` function cannot declare a capability (`TRULIC2008`). An [extern](#extern-functions) takes no `using` clause.
A repeated capability in the same clause also gives `TRULIC2008`. An empty `using []` declares nothing and `trulic compile fix` removes it.

### Handling Contextual Logic in Verifications

A row fixes each declared capability once. The subject and the calls in its expectation share those values.

For each concrete function row, `docs.json` lists the `capabilities` in declaration order. An explicit value has a zero-based `input` index in the written `inputs` list, including any redacted inputs. An omitted value has a `verificationDefault` if the build recorded the call. A name alone indicates an omission with no recorded value.

- **Implicit injection:** a row that supplies nothing observes the canonical defaults — `Moment` is `2026-01-01T00:00:00Z`, `CauseId` is `00000000-0000-0000-0000-000000000001`, and `Collation` is the Unicode code-point order. `CanonicalCapabilityDefaultsTests` pins them, and changing one changes a shipped verification outcome.
- **Explicit override:** a label on the row replaces the default. A label inside `it(…)` replaces the value for that call alone ([§6.1.2](#612-the-it-subject-adr-0012)).

```trulic emit
module Docs.ContextualVerification

contextual Due(fixedDate: Boolean): Instant
  using [Moment]
{
  if (fixedDate) {
    return "2026-02-01T10:00:00Z"
  }
  return Moment

  verify "the deadline is now" {
    (true, Moment: "2026-02-01T10:00:00Z") == it(false)
    (false) == "2026-01-01T00:00:00Z"
    (false) != it(false, Moment: "2026-02-01T10:00:00Z")
  }
}
```

Example with multiple capabilities:

```trulic ignore
contextual ProcessOrder(
  order: Order,
  customer: CustomerId
): Receipt
  rejects OrderError
  using [Moment, CauseId] {
  // Has access to: Moment, CauseId
  // Plus user parameters: order, customer
}
```

## 2.2 Documentation (Living Documentation)

Trulic promotes documentation to a **first-class language feature** to support both audiences the language serves. Developers author and consume `///` doc comments alongside the source. Business analysts and other stakeholders read the rendered living documentation produced from the same source. Both audiences benefit from the same artifacts; they engage with them differently. This solves three key problems:

1. **Lost Context**: Business rationale and domain rules are preserved through compilation
2. **Context Switching**: Developers see domain specifications directly in their IDE via IntelliSense
3. **Noise vs. Signal**: Clear distinction between implementation notes and domain specifications

### 2.2.1 Triple-Slash Comments (`///`)

**Triple-slash comments** are documentation comments that attach to the nearest AST node and are preserved in generated artifacts. Standard `//` comments remain private implementation details.

**Syntax:**

```trulic ignore
/// Calculates the total discount based on customer tier.
/// Guest users are capped at 5% regardless of order size.
pure CalculateDiscount(amount: Money, tier: CustomerTier): Money {
  // Implementation note: capped at the Guest tier rate
  match tier {
    Guest => return amount * 0.05
    _ => return amount * 0.10
  }
}
```

**Attachable Nodes:**

- Functions (both `pure` and `contextual`)
- Type definitions (`type`, `shape`, `union`, `error`, `trait`, `entity`)
- Shape / entity fields
- Union variants
- Error variants
- Named `example` blocks
- Named transition entries
- A `transitions` block, as one note on the whole transition graph
- Named `verify` blocks on functions, aliases, and transitions
- `verify … forall` blocks
- Tag declarations

**Host Mapping:**

A `///` comment becomes the `<summary>` of the C# it generates, with its Markdown rendered (§2.2.3):

```csharp
/// <summary>
/// Calculates the total discount based on customer tier.
/// Guest users are capped at 5% regardless of order size.
/// </summary>
public static Money CalculateDiscount(Money amount, CustomerTier tier)
```

This enables **IDE documentation support** (for example, Visual Studio, VS Code) so developers can see domain specifications without leaving their editor.

**Multiple Lines:**

Multiple consecutive `///` comments are concatenated:

```trulic ignore
/// Validates order transitions according to business rules.
///
/// Orders must follow the state machine:
/// Draft → Confirmed → Shipped → Delivered
pure ValidateTransition(from: OrderStatus, to: OrderStatus): Boolean
```

### 2.2.2 Rationale Blocks

**Rationale blocks** capture high-level business justifications separate from technical implementation. They are available at the module level.

**Syntax:**

```trulic ignore
module Pricing.Discounts

rationale {
  Guest users have restricted discounts to prevent abuse
  of promotional codes without account verification.

  This policy was established after the Q3 2023 incident
  where automated bots exploited unlimited guest discounts.

  The 5% cap balances conversion optimization (allowing
  first-time buyers a small discount) with fraud prevention.
}

/// Calculates discount rate for guest users
pure CalculateDiscount(amount: MoneyValue, tier: Tier): MoneyValue {
  // ...

  verify {
    (MoneyValue { Amount: 100.00, Currency: "USD" }, Tier.Guest)
      is { Amount: 5.00, Currency: "USD" }
  }
}
```

**Purpose:**

- **Context Preservation**: Captures the "why" behind business rules
- **Onboarding**: Helps new team members understand domain decisions
- **Audit Trail**: Documents business policy evolution
- **Product Owner Visibility**: Surfaces in generated documentation for non-technical stakeholders

**Host Mapping:**

The body is normalized once: CR/LF and a lone CR become LF, the common leading-whitespace prefix is removed, and outer whitespace is trimmed. The documentation JSON and Markdown artifacts (`trulic compile`) carry it. The C# emitter puts it in the `<remarks>` of the module's functions class, one `<para>` per blank-line-separated paragraph, with its Markdown rendered as for a `///` comment (§2.2.3; `CommonEmitter.EmitRationaleXmlDoc`):

```csharp
/// <remarks>
/// <para><strong>Rationale:</strong></para>
/// <para>Guest users have restricted discounts to prevent abuse
/// of promotional codes without account verification.</para>
/// <para>This policy was established after the Q3 2023 incident
/// where automated bots exploited unlimited guest discounts.</para>
/// <para>The 5% cap balances conversion optimization (allowing
/// first-time buyers a small discount) with fraud prevention.</para>
/// </remarks>
[global::System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]
public static class DiscountsFunctions
```

The rationale appears once per module, not on each function. An empty `rationale { }` emits no remarks. A module without functions has no functions class, so its rationale reaches only the documentation artifacts. Tracker IDs stay plain text in the C# remarks; only the Markdown page links them.

### 2.2.3 XML Doc Comments in Generated C#

The generated C# carries a minimal XML comment, always: a declaration's `///` comment as its `<summary>`, and the module's rationale in the `<remarks>` of its functions class (§2.2.2). A contextual function also documents each injected capability parameter with a `<param>`. Nothing else reaches the XML: verify rows, proofs, conjectures, examples, constraints, identity and transitions are in the documentation `trulic compile` renders, which shows what the build established and redacts `@Secret` values. The generator runs no claim, so its comment states none. A domain library ships the comments in a `.xml` file beside its DLL, unless its project sets `GenerateDocumentationFile` to `false`. An in-host project ships them only when it sets that property to `true`.

The comment's Markdown is rendered into XML doc tags:

- A code span becomes `<c>`, or `<see cref>` when it names a declaration of the same module that C# can name: a type, alias, enum, error, non-generic shape, entity or union, a trait (as its `I`-prefixed interface), or a function (as a member of the functions class). Any other code span stays `<c>`.
- One paragraph is the summary text itself. More than one, or a paragraph next to a list, renders each paragraph as a `<para>`.
- Lines starting with `-`, `*` or `+` form a `<list type="bullet">`, and lines starting with `1.` or `1)` a `<list type="number">`; each item is an `<item><description>`.
- Everything else is XML-escaped text, so `List<T>` and `a & b` are safe.

```trulic ignore
/// Applies `Discount` to an `Order`.
///
/// - Guests get at most 5%.
/// - `Premium` members get 15%.
pure ApplyDiscount(order: Order): Money
```

```csharp
/// <summary>
/// <para>Applies <see cref="Discount"/> to an <see cref="Order"/>.</para>
/// <list type="bullet">
///   <item><description>Guests get at most 5%.</description></item>
///   <item><description><c>Premium</c> members get 15%.</description></item>
/// </list>
/// </summary>
public static Money ApplyDiscount(this Order order)
```

The comment links to no documentation page: a reader opens the rendered docs themselves.

### 2.2.4 Documentation Semantics

**Visibility Rules:**

- `///` comments are **always public** (visible in generated code and docs)
- `//` comments are **always private** (stripped from generated code)
- Rationale blocks are **public**: they reach the documentation artifacts and the `<remarks>` of the module's functions class (§2.2.2)

**Attachment Behavior:**

Documentation comments attach to the **immediately following** AST node:

```trulic
/// This documents the Email type
type Email: String
  check value.contains("@") rejects InvalidEmail

/// This documents the entire Order shape
shape Order {
  /// This documents the Id field
  Id: Uuid

  /// This documents the Email field
  Email: Email
}
```

**Blank Lines:**

Blank lines between `///` comments and the target node break the attachment:

```trulic ignore
/// This will NOT attach to CalculateDiscount
// (blank line breaks the connection)

pure CalculateDiscount(amount: Money): Money
```

**Best Practices:**

1. **Be Concise**: Keep `///` comments focused on "what" and "why", not "how"
2. **Use Rationale for Policy**: Capture business decisions and their context
3. **Document Public APIs**: All public functions should have `///` documentation
4. **Avoid Redundancy**: Don't restate what the code already says
5. **Think of Your Audience**:
   - `///` for developers consuming the API
   - `rationale` for product owners and business analysts

### 2.2.5 What the Rendered Pages Add

The **Glossary** page (`GLOSSARY.md` and the offline guide) lists each type alias, enum, union, error, trait, shape and entity that a module exports, sorted by name.
A row gives the kind, the module, the first paragraph of the `///` comment, the tags of the declaration and the modules that use it. A declaration without a comment says “No description”. When a module is itself named `Glossary`, the page is `GLOSSARY-VIEW.md`; the other derived pages do the same.

The **Event flow** page (`EVENT-FLOW.md` and the offline guide) lists each case of a union that a function, command or fact arrow emits or a machine takes as facts.
Follow the links from an event to its functions and machines, or from either declaration to the other.
The table and diagram include callers (§7.4). A dotted arrow marks a possible case when the build knows only the union.
“Host supplied” means a fact group takes the case and no declaration in the build emits it.
The view names functions and machines in referenced projects. A name links to its declaration only when the build renders that page.
The [Flows](generated/FLOWS.md) page (`FLOWS.md` and the offline guide) follows commands through [keyed facts](#keyed-facts-and-transactions).
The tables show possible steps, even those without a history. An unkeyed group needs the host to select an instance.
A sequence diagram shows the deliveries a history attempted. Check the result before you infer that the transaction succeeded.
See [ADR-0088](adr/0088-event-links.md).

A module page opens with what a reader needs first (#1384): the module's `rationale`, the evidence summary of the current build, then each public function in source order, before the types and records that support them. Each function states its rule above its examples: the returned expression as a formula, a returned `?:` conditional, or an `if` that returns one of two values, as two branches in a table (or separate blocks when a part spans multiple lines), a returned `match` over several inputs as a decision table, a returned `match` over one input or a `match` statement as its cases, and other bodies only when the author enables embedded source and disclosure permits it. Each row of a conditional or table and each case names the verify rows that took its outcome, links to them, and says when no row took it or when only a proof or a sample reached it. An `extern` has no rule.

The guide shows each pure `let` calculation before the result, in source order. In `docs.json`, `rule.steps` gives each name, any written type and the expression that computes the value. The result refers to those names. A step that can reject, emit or contain a separate decision requires a whole body. The guide omits that rule unless it can show the source. [ADR-0084](adr/0084-named-calculations-in-the-guide.md) explains the limit.

For a simple conditional, the page states when each branch applies. For example, `weightKg > 20` gives “weightKg is greater than 20” and “weightKg is at most 20”. The exact condition stays visible. This applies to a Boolean parameter, its negation and direct comparisons between a numeric parameter and a numeric literal. Numeric limits keep their precision without digit separators. Other conditions keep the original expression. Redacted conditions get no explanation.

In `docs.json`, `rule.test` expresses the comparison with the parameter on the left. The optional `explanations` object holds English labels by qualified function name. They restate the condition and make no claim about the checks or examples. See [ADR-0062](adr/0062-conditional-rule-explanations.md).

Each module page, `docs.json` and the single HTML page show what the build derives from the source and its checks (#922).

- **The evidence summary (#1047).** Each module page lists guarantees and scenarios before the declaration reference. Each label has its owner, verdict and optional reason. A separate summary gives the build verdict, examples and `forall` claims by result, outcomes, mutations and trust entries. A count is never combined with another. An outcome that an example reached and failed stays apart from one that no example reached. A failed result links to its row or claim, and a passed count links to its declarations. A page says when the build ran no claims or withheld stale evidence. The module fails the build if it has an error, a confirmed exploration failure or a claim that `verify.failOn` or the green baseline rule rejects. The summary names the rejected claim. In `docs.json`, `build.rejectedClaims` lists the rejected claims, `summary` lists each example and claim, and each outcome has `obligation` and `failedBy`. See [ADR-0076](adr/0076-lead-each-module-with-what-its-build-establishes.md).
- **Verification work (#2038).** After the rules, the guide lists the limits of each check. In HTML, expand **How Trulic checked the inputs** for engine counts and seeds. The index puts the totals under **Engine measurements** after the module list. The guide shows how the evaluator checked a solver answer or sampled a claim after a refusal. Each sample records attempts, exclusions, losses and completed checks in assertion order. A rule can run once for two assertions. In that case the guide counts one execution and one reuse. These counts describe the original sample, even when the build retains its evidence. A solver input can confirm an assertion that the sample missed. The independent check names each assertion that it confirmed this way. The guide omits sample details for protected inputs. See [exploration](#6101-explore-extra-inputs) for additional checks.
- **Discovered limits (#1845).** Below the claims of a rule, the guide lists the [limits that the build found](#6108-discover-limits) and that no claim states. The block says that the author does not require them, how many inputs the evaluator ran and that a limit may never be reached.
- **The evidence block (#1280).** Each executable owner and module shows its strongest coverage-kind counts, mutation-verdict counts and CC, below the declaration that holds the owner, as [Rendered evidence](#612-mutation-analysis) states. Pages show counts; JSON holds the complete typed variant list. [The generated evidence rule](coverage.md#generated-evidence-blocks) separates executable owners from recorded claim hosts. See [Mutation Analysis](#612-mutation-analysis).
- **The trust report (#1047).** A `## Trust` section ends every module page and lists what the module's claims rest on, or says `No trust entries.` There are five kinds:
  - `extern reached`: a function whose call graph reaches an `extern`, with that extern's `because` text (§4.1, Extern Functions).
  - `refused`: a `forall` claim that neither Z3 nor sampling answered.
  - `sampled`: a `forall` claim Z3 refused and sampling held. This is evidence, not proof.
  - `contextual default`: a verify block of a contextual function in which a row leaves a capability to the canonical default the run supplies.
  - `unresolved comparison`: a mutation that survives after sampling. The entry retains the cause, counts, seed, boundary inputs, input digest and limits. See [mutation analysis](#612-mutation-analysis) for the `TRULIC3017` rule.

  `docs.json` (schema 0.24) holds the list as each module's `trust`. The claim and mutation entries come from the build: a page rendered without one shows only the extern and capability-default entries.
- **Revision identity (#1767, #1752).** The Markdown index and HTML sidebar show the source revision. In `docs.json`, `revision` contains the source digest and the combined Logic Hash. If evidence lacks a matching source digest, Trulic sets `staleEvidence` and withholds the evidence. An edit to a row can leave the Logic Hash unchanged.
- **Example results (#1752).** Each concrete row has its own result. A block verdict alone cannot certify a row. A failed build can contain verified rows. The expected value states what the row checks. The execution outcome states what the subject did, or remains unknown. Trulic shows a returned literal when the disclosed rule and the trace agree. See [ADR-0061](adr/0061-evidence-for-documented-examples.md).
- **Lifecycle and action-by-field sections (#1767).** Governed unions, shapes, entities, and read models render a lifecycle summary stating creation inputs, restoration inputs (`DomainRestorer`), missing `init` creation rules, the host choice point between creating new values and restoring persisted values, reachability versus restoration, and an action-by-field effect table (including `=> unchanged` arrows).
- **Per-source transition citations and row start provenance (#1740, #1767).** A shared multi-source arrow cites each verification row only under the source state that row exercised, while keeping one shared outcome obligation. Each command or fact list has a `startKind` (`initial`, `demonstrated`, or `assumed`). An attached example outside the `init` state is `assumed` too, and the page marks it _(assumed start)_. A history keeps an assumed start on later changes. Queries omit `startKind`. The guide hides protected values across steps in Markdown, JSON, and HTML.
- **The offline page** (`"html"` in `docs.formats`). Open `index.html` from disk. Select a module under **Rules** or find a declaration by name. A comparison can show a table of results with verified examples for each outcome. Under **shown by**, an arrow joins the input to the value that an example verified. A failed example labels the expected result. Select the example for the full check. Expand the list to see verified examples from other rules. Expand long tables to see the other cases in rule order. Select a state to see which commands it permits. An allowed transition can lack a verified example from that state.
- **Types.** Expand the line below a function name for its inputs and return type. Trulic explains common built-in types and keeps their exact names. For example, `Integer` means a whole number. A `Rational` can represent 1/3 exactly. A named type such as `Money` links to its own constraints when available. Examples of a type say nothing about which values pass those constraints.
- **Host inputs.** A contextual function or a transitions block names the capabilities that the host must supply. The example table separates function inputs from capabilities. An omitted capability can use a verification default. That default applies only to verification. In **System evidence**, select a capability to see which declarations require it. You can also search for `cap:` or `cap:Moment`.
- **How this is verified.** A short table can show up to three verified expectations. Select an input to see the exact example. A claim over a range of inputs has its own result and scope. Trulic names the example that caught a change only when the mutation run credits that example. The page calls out failures and missed changes before you expand the evidence. An author’s description has no verdict.
- **Changes to the rule.** Trulic tries one change at a time. Select an input to see the example that caught it. A compiler rejection, a runtime error and a change to a claim have separate results. For a simple comparison with two literal results, the page can show which result a different boundary would select. A draft for a missed change leaves the result blank for the policy owner. An observed result supplies evidence of current behaviour only.
- **Read the rule.** With [embedded source](#96-generated-documentation-governance-406), the page can show the Trulic declaration from the build. When the listing is the only rule of a function, it stands above the examples, as each rule does (#1946). Select **Show verification blocks** to see the checks in their original positions. The listing omits comments and can adjust spacing. Trulic withholds the listing when the module or a dependency uses a protected tag, has syntax errors or lacks an import. The disclosed details remain available. See [ADR-0068](adr/0068-one-guide.md). The graph in `docs.json` lists state transition signatures in `stateCommands`.
- **Find the source.** In `links` and `embedded` modes the module page can link to an eligible file inside the project. Open the link in the original source tree. A later edit can change the file. The link does not identify a revision. The module index links to `docs.json` when the same build writes JSON. See [ADR-0064](adr/0064-local-source-links.md).
- **Find a case.** Search by module, declaration, command, example input, result or requirement ID. You can also search by the words of a rule: a description, a rationale, an author’s reason, the rule itself, a check, an arrow, a `never` claim or the title of a verify block. Each result shows the declaration name above its module, the kind of passage and the words that matched. A verify block, a row and a claim show their own result. Select a result or press Enter for the first match. A link opens that passage and the details that contain it, including after a reload. Two owners with the same title give two results. The search reads only the text that the page shows, so a redacted value cannot match. These links identify positions in this build. A later build can reorder examples. See [ADR-0075](adr/0075-search-the-text-the-guide-shows.md).
- **Filter the page.** Open **System evidence** for example totals and counts of declarations with failures, coverage gaps, unproven claims, missed changes or trust entries. A declaration can appear in several counts. Select a count to see the declarations. Use **Expand all evidence** to inspect the results together. Use `@Tag` for a tagged declaration, `trust:` or `trust:sampled` for trust entries and `missing:` or `missing:Variant` for unmet obligations. The page ends with the trust report, unresolved mutation comparisons, extern justifications and the obligation map. Each system uses the same script for navigation and diagrams.

#### Read a recorded history

Open `index.html` from disk. Select an arrow or the same route in **Routes and evidence**.
Use Tab and Enter or Space with the keyboard. A failed arrow opens the first mismatch in the first available failed history.
Use **Previous**, **Next** and **First failure** to inspect the recorded steps. Choose another example under **History**.

A verified rejection keeps the previous state. A verified transition completed and met the example’s expectation.
If a fact list rejects, the guide marks the earlier moves in that list as **Rolled back**.
Exploration can observe either result without an example. A route without evidence can still be possible.
Select a state in the diagram to open the shortest history that enters it. See [States that can occur](#states-that-can-occur).
A dashed `never` arrow states a prohibition. A rejected command records an attempt.

The page shows the original exploration failure. A [replay](#6102-replay-a-failure) can find a shorter input separately.
Trulic omits the walkthrough if the module or its imports use a redacting tag.
The [disclosure rules](#96-generated-documentation-governance-406) still apply to the examples. See [ADR-0121](adr/0121-route-evidence.md).

### 2.2.6 Business decisions

Use a [business decision](../CONTEXT.md#verification) to record a question about a rule, even when every example passes.
An open question gives information (`TRULIC4026`). The usual diagnostic settings can change its severity.

```trulic emit
module Refunds

pure Eligible(days: Integer): Boolean {
  return days <= 14 [#Window]

  verify "refund window" {
    (14) == true [#Window, #1]
    (15) == false
  }
}

[#1]: "Does the last day end at local midnight?"

[#Window]: "How long can a customer claim a refund?" {
  decision "Accept a claim through day 14."
  date "2026-12-12"
  because "The contract includes the last day."
  reference [#1]
}
```

The **Decision log** under **Business decisions** separates **Open questions** from **Decision records**.
The first row shares the settled answer with the return statement. Only that row has the open question.
The answer does not change the result of either row.

#### Attach a question

- Write one bracketed group. Prefix each item with `#`. A group can span lines and end with a comma.
- Write an inline question such as `[#"Does zero qualify?"]` on one line. Each occurrence stands alone, even if the text repeats.
- Give a local question a positive number such as `[#1]`. Use it on exactly one target in that module.
- Use a name such as `[#Window]` on one or more targets. In another module, use the full module name, for example `[#Refunds.Window]`. No import is necessary.
- Define each number or name once at module scope, before or after its targets. A module can contain only definitions. A citation alone does not count as a target.

Put the group before the opening brace of a declaration, branch, transition, example, verification block or universal claim.
For a module header, field, case, check, single transition, `let`, `return`, `reject` or verification row, put it at the end.
Place it after a check's `because` clause. A marker after the last check on a transition belongs to that check.
Use braces to mark the transition itself. For a transition with clauses only, put the group after the name and parameters.
Put a marker on a `never` or `never ever` claim after its optional reason. On a type alias or extern, put it after the declared type.
A marker after a match arm belongs to the whole arm. Use braces around the statements to mark a return inside the arm.
An operator, literal or part of an expression cannot take a marker.

#### Record the answer

Use ordinary strings. A question can have a `context`, repeated `reference` entries and repeated alternatives.
Each `alternative` needs its own `because` reason.
To settle a question, supply `decision`, a calendar `date` in `YYYY-MM-DD` form and `because`.
You can add a `team`, a `method` and repeated `consequence` entries. Remove these response fields together to reopen the question.
The formatter keeps the order of the fields. The guide puts the answer before the supporting evidence.
Duplicate or unused definitions, repeated targets and incomplete answers give `TRULIC2233`.

A `reference` accepts a decision marker, an HTTP or HTTPS URL, a [tracker ID](#68-the-fulfills-keyword-requirement-traceability) or a file path relative to the project’s `trulic.json`.
Citations may form cycles. Trulic checks decision names and local files offline.
An absent file, directory, glob, path outside the project, unsupported URL scheme or unknown decision gives `TRULIC2234`.
An unmapped tracker ID stays visible as text with `TRULIC4007`.

A decision inherits the strictest protection of its targets. A shared decision with both public and protected targets gives `TRULIC4027`.
Write one bare tag with `redacts` before a definition to protect it explicitly. For example, declare `tag Restricted redacts` and use `@Restricted`. A tag without `redacts` gives `TRULIC2233`. Extract an inline question to a definition first.
The guide shows only the status and **Restricted decision**. A public citation to that entry has no link.
See [ADR-0117](adr/0117-business-decisions.md).

#### Generated questions

Should `Pay` accept 20.01 on a draft for 20.00?
In [Orders](../examples/Orders.trulic), exact and minimum payment agree on the examples at 19.99 and 20.00.
The guide shows a replay of 20.01 beside those examples. The current rule rejects it with `OrderError.InvalidPayment`.

Ask the owner for the expected outcome independently. Put that answer in a named `verify` block.
A concrete row for the same rule, overload and full input removes that question, even if the row fails.
A question cannot fail the build, verify a claim, settle a business decision or give [approval](#approval-of-an-example).

`trulic compile` uses concrete examples of public pure functions and public types with transition checks, including rules without a decision marker.
For each rule, it varies the first argument it finds in a direct numeric comparison. It keeps the other inputs and the initial state fixed.
It tries zero, the limit and a step on each side of both. The step is 1 for `Integer` and 0.01 for `Decimal` and `Rational`, including aliases.
The step selects an input to try. It imposes no precision or unit on the rule.
The build first tries a value that can distinguish two comparisons, such as the limit for `>` and `>=`.

The search reserves at most six cases per rule and 24 per module before it removes answered cases.
It can miss a useful question. It skips rules with more than 64 concrete rows, commands with capabilities, and continuations of a history.
It omits cases that fail input checks, miss the comparison or lack a result that the guide can show.
The guide withholds questions for modules where it must withhold the source listing, and for stale evidence.
Markdown, offline HTML and the optional JSON artifact use the same questions. See [ADR-0126](adr/0126-generated-questions.md).

#### Review a settled decision

Settlement records the business answer. A review confirms one target against that answer.
For example, change the refund rule from `days <= 14` to `days < 14`.
Update the example to reject day 14. The examples pass.
The rule needs a review, and the example loses its approval.

On each build, Trulic compares each settled target with its last explicit review.
The file beside the definition has the same base name, for example `Refunds.decisions.json` beside `Refunds.trulic`.
The build reads this file offline and never updates it. An unreadable or invalid file gives `TRULIC4030`.

| Status | Meaning | Default diagnostic |
| --- | --- | --- |
| Needs review | A review is missing, ambiguous or different. | `TRULIC4028` warning, or `TRULIC4031` for a lost approval |
| Unconfirmed | The build cannot confirm the current evidence. | `TRULIC4029` warning |
| Current | The comparison matches the review. | Silent |

The first applicable status wins. The guide keeps the reasons for all targets.
Several warnings can apply at once. Set their severities independently in the project configuration.
When the evidence returns, a match restores **Current** automatically.

- A rule includes its nested logic, the conditions and bindings that lead to it, and its executable dependencies.
  A separate verification edit does not change the rule.
  If the rule calls an extern function, Trulic also compares the implementation files of that extern module.
- A verification row includes its specification, effective inputs and observed result. A block includes every row.
  A universal claim includes its input domain, such as the checks on a record that a transition accepts.
  A proof and a successful sample give different evidence.
  After a successful sample, Trulic runs a separate sample for review. It draws cases from the claim with a repeatable seed.
  Trulic compares the inputs and results of accepted cases. The review sample gives no coverage credit.
  If the review sample finds a counterexample, Trulic adds an **Unconfirmed** warning. The verification verdict stays the same.
  The warning omits the input when the decision or the result is protected.
  A refusal cannot confirm a claim. A failed row leaves the changes to other rows visible.
- The question, answer, team, date, reason, method and external references apply to every target.
  Trulic compares local file contents and paths. It compares tracker IDs and URLs without a network request.
  Context, alternatives, consequences, tracker templates and links to other decisions do not affect review.
- Formatting, comments and the title of a verification block or a claim do not affect review.
  An unambiguous rename or move within a module can retain a review.
  An example of a renamed function keeps its review only if the rest of that function stays the same.
  An equal example that already stood in another function, or under another title, needs its own review, even if it had no marker.
  A move to another module needs a new review.

#### Approval of an example

A review of an example, a verification block or a claim also approves that case.
The approval depends only on the case and its result. Its status stands beside the example in the guide.

| Approval | Meaning | Default diagnostic |
| --- | --- | --- |
| Not approved | No review covers this example. | `TRULIC4028` warning |
| Lost | Its inputs, expected result, dependencies or observed result changed, or no current example matches it. | `TRULIC4031` warning |
| Unconfirmed | It fails or gives no result. | `TRULIC4029` warning |
| Approved | It is the case that the reviewer accepted, with the same result. | Silent |

For example, a reviewer approves days 13, 14 and 15. An edit then changes both the rule and the example for day 14.
The build passes. Days 13 and 15 keep their approval. The decision log shows both versions of day 14:

```text
Eligible · verify row · Approval lost (one example) — The specification changed. The result changed.
  Approved: Eligible(14) == true
  Current: Eligible(14) == false
  Result: agrees with the rule [verified] — returned false
```

- If only the rule changes, the example for day 14 fails. It still states the approved result and stays unconfirmed until the rule gives it again.
- A new name for one parameter keeps the approval. If two or more parameters change their name or place, the approval is lost, because the same inputs can mean another case. Labels on the inputs do not change this. For a command, this applies to each overload.
- If the example disappears or loses its marker, the log shows the approved text with **No current result**.
- For a marked block or history, the log gives the result of each row, so that you can see which one disagrees.
- A new wording of the answer asks for a review of each target. The approvals stay.
- The text in parentheses gives the scope of the approval, such as one example, a block of three examples or every input of a proven claim.
- **No linked example states the expected result** means that nothing is there to approve. Attach the decision to a row, a block or a claim.

An approval says that a person accepted the case. It does not verify the rule and gives no permission in the host application.

### Record a review

Settlement records the business answer. A review confirms one implementation or specification against that answer.
Run `trulic decisions list` for the selectors. Select one target or supply several explicit selectors.
A decision ID alone selects its only target. A shared decision requires a selector for each target you choose.

```sh
trulic decisions review Orders.Window@Orders:4:5 --reviewer "River"
```

Check the current passage and each reason. Repeat the command with the returned `--confirm` token.
For a successful sample, add `--accept-sampled` on confirmation. The token must still match the selection, evidence and review file.
An ambiguous match, failed verification or missing evidence blocks approval of that target, even if you suppress a diagnostic.
A failure in a separate example does not block the review. The command needs a project that parses and binds.

The review file holds the latest review per target, with the reviewer, UTC date and optional `--reason`.
For a public example it also holds the text, so that a later build can show what the reviewer approved.
It never holds the text of a rule, an answer or a protected example.
If an approval is lost, Trulic shows its text only while the tags in the project protect the same places as at the approval.
After a change to those places it says that the approved text is not available, because the text can hold a value that a tag protects now.
The old text stays in the file until the next review of that example, and in Git after that.
When you approve a renamed decision or function, Trulic also updates its name in other matching reviews, even across files.
Those reviews keep their evidence, reviewers and dates.
Commit all affected review files together. If a file is read-only, Trulic refuses the update.
Keep sensitive data out of comments. Commit the file with the source. Repository permissions control who can approve.
Git retains prior reviews. Public reports omit reviewer details. For a protected decision, supply the selector directly from source.

Removing a reviewed decision, removing one of its targets or reopening it gives `TRULIC4028`, or `TRULIC4031` for an approved example.
The warning persists while the change remains unacknowledged, even if only the review file remains.
Use the opaque selector from the pending changes in `trulic decisions list`.
Preview `trulic decisions acknowledge <selector> --reviewer "River" --reason "Contract ended"`.
Repeat with `--confirm` and the token to retire the selected review and record the acknowledgement.
The review file keeps a digest of each function and type name in a module with an approved example.
An approval therefore cannot move to a function that already existed at the review.
When several targets fit an old review, the pending list shows **Ambiguous match**.
Give identical examples distinct block titles. Restore one edit at a time to recover a unique match.
If you cannot restore it, acknowledge the ambiguous entries with a reason before you review the current targets.
Git records deletion of both the source and its review file.

### Check decisions

`trulic decisions list` accepts `--open`, `--needs-review` and `--unconfirmed`. Filters combine by union.
A changed decision with missing evidence counts under both filters. Its primary status remains **Needs review**.
`trulic decisions show Orders.Window` selects one public record. In a workspace, use the project prefix from the list.
Each command accepts `--json`. The list gives totals before and after the filter. Target totals exclude protected decisions.

`trulic decisions check` reports decision diagnostics. It reuses current evidence and runs only relevant examples and claims.
It never writes a review. An incomplete analysis or an error gives a nonzero exit code.
To require review in CI, add this property to the project configuration.
Set `TRULIC4026` to `error` too if open questions must block CI.
Set only `TRULIC4031` to block a changed or removed case that a reviewer approved.
No setting lets a failed or missing result receive approval.

```json
{ "diagnostics": { "TRULIC4028": "error", "TRULIC4029": "error", "TRULIC4031": "error" } }
```

See [ADR-0119](adr/0119-review-business-decisions.md).

## 2.3 Names and Identifiers

An identifier starts with a letter or `_` and continues with letters, digits,
`_`, or Unicode combining marks (categories Mn/Mc, per UAX #31). A mark is legal
only in *continue* position — a leading mark has no base to attach to and is
rejected (`TRULIC1006`), as is an enclosing mark (Me) anywhere.
A name that starts with `__` is reserved for the generated C#, and so is
`nameof` (`TRULIC1008`).

**NFC normalization.** An identifier's *value* is NFC-normalized at lex time,
exactly like a string literal's value (§3.1.2). `café` therefore names one
symbol whether the editor saved the file with a precomposed `é` or with `e`
plus a combining accent, so a definition and a reference written in different
Unicode forms always resolve to each other. Normalization is silent — there is
no "non-NFC identifier" diagnostic — and the canonical NFC spelling is what
reaches generated C#, host bindings, and the generated documentation. Marks are
admitted in continue position precisely so a decomposed name scans as one word;
where a base and mark have no precomposed form (`q` + U+0301), the mark
legitimately survives in the canonical value and is carried through verbatim.

Only the value is normalized. Token spans still cover the raw source
characters, so diagnostics, highlighting, and rename edits land on what is
actually written — a name is not necessarily as long as its canonical value.

A module's declared leaf is likewise compared against the filename in canonical
form, so a file whose name the filesystem reports in a decomposed spelling
(HFS+/APFS do) does not trip the filename lint (`TRULIC6005`).

**Keyword casing.** Identifiers are case-sensitive and every keyword has exactly
one canonical spelling. Type and value constructors are PascalCase (`Option`,
`Result`, `List`, `Map`, `Set`, `Some`, `None`); the boolean literals are lowercase
(`true`, `false`). An off-casing such as `option` or `True` is an ordinary
identifier, not a reserved word. Case-based classification means a script
without case (Hangul, CJK) yields identifiers, not type names.

**Reserved and contextual keywords.** Only 30 words are reserved everywhere:

- Structural and control words: `module`, `import`, `pure`, `contextual`, `extern`, `shape`, `entity`, `union`, `enum`, `error`, `trait`, `type`, `let`, `if`, `else`, `match`, `table` (retired, §4.7.2), `return`, `reject`, `emit`, `true`, `false`
- Visibility modifiers: `private`, `public`
- Built-in type and option constructors: `Some`, `None`, `Option`, `Result`, `List`, `Map`, `Set`

Every other keyword in the grammar — including clause words (`as`, `check`,
`rejects`, `emits`, `with`, `using`, `because`, `when`, `where`, `on`, `to`,
`by`, `rounded`, `fulfills`, `impl`, `implement`, `transitions`, `init`,
`handles`, `never`, `propagates`, `redacts`, `blocks`, `verify`, `example`, `tag`,
`rationale`, `is`, `not`, `tagged`, `forall`, `it`, `then`, `and`) and the seven rounding
modes (`Ceiling`, `Floor`, `HalfUp`, `HalfDown`, `HalfEven`, `Truncate`,
`Away`) — is **contextual**. Outside its grammatical slot, a contextual word is
an ordinary identifier: shapes may declare fields named `Floor` or `Ceiling`,
enums may declare `Home` and `Away`, functions may take parameters named `to`,
`by`, or `on`, and `it` names the subject only inside `verify` blocks. At the
top level of a `match` arm, `Case when (expr) =>` parses as a match guard, so a
single-payload whole-case binder named `when` needs a following `when` guard or
a payload marker (`,`, `:`, `{ … }`, or `_`). A module-level `rationale { … }`
block still lexes raw prose before the first declaration.

**`self` names no binder.** `self` names the host, and `self.Field` reads the
host's field wherever it is written (§3.6.1). So no binder takes the name: a
parameter, a `let`, a lambda parameter, an arm binding or a `forall` binding
named `self` is **`TRULIC2197`** (error) at the binder. A parameter named
`self` of a transition that takes a state is `TRULIC2192` instead, and a
source or a fact head that binds `self` is `TRULIC2003` (§3.6.1).

**Names the host type holds.** A declaration emits as a C# type, and on the
host a member may not share its type's name (CS0542), while a member the type
inherits from `object` hides the type wherever the generated code names it
(CS0119). So each kind of declaration may not take the name of a member of the
type it emits as, and the declaration is **`TRULIC2169`** (error,
non-overridable):

| Kind | Names it may not take |
|---|---|
| `shape`, `entity` | `Equals`, `GetHashCode`, `ToString`, `PrintMembers`, `EqualityContract`, `Deconstruct`, `Parse`, `ParseInput`, `ParseAt`, `Create` |
| `union` of inline cases | `Equals`, `GetHashCode`, `ToString`, `PrintMembers`, `EqualityContract`, `Parse`, `ParseInput`, `ParseAt`, `Variants` |
| `union` with type cases (§3.5.3) | `Value`, `Case`, `TryGet`, `Equals`, `GetHashCode`, `ToString`, `Parse`, `ParseInput`, `ParseAt`, `Variants` |
| `error` | `Equals`, `GetHashCode`, `ToString`, `PrintMembers`, `EqualityContract`, `Parse`, `ParseInput`, `ParseAt`, `Variants` |
| `enum` | `Equals`, `GetHashCode`, `ToString`, `GetType`, `MemberwiseClone`, `ReferenceEquals`, `Finalize` |
| `type` (alias) | `Value`, `Create`, `CompareTo`, `Equals`, `GetHashCode`, `ToString`, `PrintMembers`, `Deconstruct`, `Parse`, `ParseInput`, `ParseAt`, `Checked`, `Validate` |

`Create` (a shape's or an entity's) and `Checked` (an alias's) are held for a
declaration without a `check` too, so adding a check later cannot break the
name. A trait emits as an interface
and holds none of these. The table limits only a declaration's own name: a name
another kind's row lists is free unless the declaration's own row lists it too
(§3.5.1).

A `transitions` block adds members to the type it governs (§3.6.1), and a
declaration that generates one may not take its name either, also
`TRULIC2169`: a shape, an entity or a union whose block generates the nested
`Command` union may not be named `Command`, and a union that is a status
column (a payload-free union a graph governs, its own or a shape's) may not be
named `Name` or `Parse`. Without the member the name is free: `union Command { … }`
with no block, or a union a shape decorates, whose `Command` is the
shape's.

The checks of an alias, a shape or an entity add nested types too (§3.3,
§4.2), and a declaration that generates one may not take its name, also
`TRULIC2169`: one whose checks name a rejection inline (`rejects Low`)
holds `Rejection` and `Variants`, and one whose checks name more than one
owner, and no check rejects with text only, holds `CreateRejection`. A check
that names the owner's own rejection under the owner's name, with or without
its module (`rejects Zed.Small` or `rejects M.Zed.Small` in `Zed`), names no
second owner: an owner is the declaration a head resolves to. Without the
nested type the name is free: `type Rejection: Integer` whose checks name only
`Fault.Low` compiles. A
field of a shape or an entity may not take a nested type's name either,
`TRULIC2169` at the field. A generic record keeps the nested types on its
non-generic companion class, apart from its fields, so there a field may take
one of these names.

An example is a named fixture owned by its record for verification, the editor,
living documentation, and [C# test projects](guide/integration/README.md#157-use-examples-in-c-tests). Production functions, transitions, and record checks
cannot reference an example (`TRULIC2199`), and emitted production assemblies
omit example values and accessors in both Debug and Release builds (#1762).
An example may read other examples, but not itself. Each example of a cycle
gives `TRULIC2231`.

An [attached example](#8-attached-examples) on a shape or an entity cannot
use the names below. A reserved name gives `TRULIC2169` at the example.

- The record's name, its nested types and `Command` if its `transitions`
  block generates commands.
- `Equals`, `GetHashCode`, `ToString`, `GetType`, `MemberwiseClone` and `ReferenceEquals`.
- On a non-generic record, its fields, `Clone` and the members in its row of
  the table above. These include `Create` even without a check. Trulic also
  reserves `With` if the record has checks and no `transitions` block.

On a generic record, `example K` beside a field `K` compiles. An example can
also share a transition's name. Two examples with the same name give `TRULIC2003`.

A declaration names each field once. A second field of the same name in a shape,
an entity, a trait, a tag or a case is `TRULIC2036`.

A shape's or an entity's field, a case's payload field, and a transition
parameter (a field of its `Command` record, named in PascalCase: `toString`
is the field `ToString`) are fields of a positional record, and one rule
names them. Each refusal is `TRULIC2169` at the field or the parameter:

- A field may not take the name of its own shape, entity or case
  (`shape Code { Code: String }`, `Spot(Spot: String)`).
- A field may not take a name its record declares: `Equals`,
  `GetHashCode`, `ToString`, `PrintMembers`, `EqualityContract` and
  `Deconstruct`, and for a shape or an entity also `Parse`, `ParseInput`,
  `ParseAt` and `Create`. A type cannot hold both members.
- A field may not take `GetType`, `MemberwiseClone` or `ReferenceEquals`,
  members `object` gives the record: the field's positional parameter would
  bind to that member, which C# refuses (CS8866).
- A field may not take `Clone`, which C# does not allow for any member of a
  record (CS8859).

A payload field may take the name of another case of its union
(`Carry(Payload: String)` beside `Payload(Value: Integer)`), of `Variants`,
of a parser or of `Command`, and a transition parameter the name of another
transition: the field's property hides the union's member of that name. A
payload field may also take the name of its own union (`union K { Other(K: Integer) }`):
the generated code reaches the union from `global::` wherever the field's
value is in scope.

A case of a union or an error emits as a record of its own name in
`Variants`, and so does a transition in its block's `Command` union where the
block generates one. Each refusal is `TRULIC2169` at the case or the
transition:

- It may not take a name its own record declares: `Equals`, `GetHashCode`,
  `ToString`, `PrintMembers` and `EqualityContract`, and `Deconstruct` when it
  has a payload or parameters. A type cannot declare a member of its own name.
- It may not be named `Clone` where the record that holds it is a record: the
  union's or the error's own record, or `Command`. A union with type cases
  emits as a struct, so there an inline case may take `Clone`.
- A case without a payload of a union of inline cases is a static member of
  the union's record, so it may not take `Parse`, `ParseInput` or `ParseAt`,
  the union's boundary parsers. With a payload it is a factory method, which
  those parsers' parameters never match, and the name is free.
- It may not take `GetType`, `MemberwiseClone` or `ReferenceEquals`. Its
  record, and a case's factory without a payload, would hide the member
  `object` gives the class around it (CS0108), which changes what
  `x.GetType()` binds to in host code that uses the generated type.

A transition and a function each emit a static method as well. Where that
method takes no argument, it hides `object`'s method of its name, so it may not
take `GetType` or `MemberwiseClone` (CS0108), nor `ToString` or `GetHashCode`
(CS0114, since those are virtual): `TRULIC2169` at the transition or the
function. That is a creation transition without parameters in a non-generic
block without capabilities, whether or not the block generates `Command`, and
a function without parameters (and, if it is `contextual`, without
capabilities). A transition that takes its state, a creation transition with
parameters or capabilities, a generic block's creation transition, and a
function with parameters or capabilities each overload `object`'s method or
take type parameters instead, so in a block that generates no `Command` such a
transition may take these names, and such a function may anywhere.

A union or an error declares each case once: a second case of one name is
`TRULIC2003` at that case, and its message names the line of the first.

Each table sits beside the emitter of its kind.

## 2.4 Nesting Limit

Code can nest 256 levels deep. Deeper code is one `TRULIC1016`, at the place
where it passes the limit. Parentheses, blocks, lists and types nest, and a
chain nests one level for each link: `a + b + c`, `x.f().g()`, `c ? a : …` and
`else if`. Name a part with `let`, or move a part to a function.

## 3. Type System & Host Mapping (Illustrative)

Trulic employs a structural type system that can be mapped to idiomatic, safe host-language types.

### C# hosts must acknowledge outcomes

The analyzer in the `Trulic.SourceGenerator` package reports `TRULICA002` when a host implicitly discards a whole call result.
It covers `Result<T, E>`, `DomainOutcome<T>`, `ParseResult<T>`, `Option<T>`, and the Boolean decision from a generated alias's `Validate` method.
The warning names the call and the value, rejection, intents, parse errors, absence, or validation decision that the caller loses.
A `Result<DomainOutcome<T>, E>` call produces one warning that describes both success with intents and rejection.
It also covers the task of a [host check](guide/integration/README.md#158-check-a-host-against-its-rules). A test that does not await the task passes whatever the check finds.

The rule covers bare calls and expression bodies that supply a void delegate or method.
Assignment, return, forwarding, handling, and explicit `_ = ...` discard acknowledge the result.
Generated validators carry `TrulicAliasValidatorAttribute`, so the rule also recognizes them in compiled domain references.
A delegate call cannot identify its target as a generated alias validator, so the rule does not warn on its Boolean result.
The rule checks the call site; it does not track later use of stored values or publication of intents.

## 3.1 Primitives

A value of a primitive type converts to another only by the steps of the
conversion lattice: `Integer` widens to `Decimal` or `Rational`, and `Decimal` widens to `Rational`. Nothing narrows implicitly
([§3.15.1](#3151-the-conversion-lattice)).

Example C# mapping:

| Trulic Type | Example C# Type        | Notes                                              |
| :---------- | :--------------------- | :------------------------------------------------- |
| `Integer`   | `long`                 | 64-bit signed; the only whole number. Guarded arithmetic — `+`, `-`, `*` are `checked`, so overflow throws rather than wrapping. A narrower range is a `check` clause on an alias (below). |
| `Decimal` | `decimal` | Exact bounded storage: signed coefficient below 2⁹⁶ and scale 0..28. Supplied values retain their value. Arithmetic widens to Rational (§4.8). |
| `Rational` | `Trulic.Runtime.Rational` | Exact reduced numerator/positive denominator. Fractional literals and division produce Rational. No mathematical magnitude or precision cap (§4.8). |
| `Boolean`   | `bool`                 | `true` or `false`.                                 |
| `String`    | `string`               | Unicode text, NFC where it enters (§3.1.2). `.Length` counts code points and comparison orders by them (§3.1.2). **Cannot be null.** |
| `Bytes`     | `Trulic.Runtime.TrulicBytes` | A small binary VALUE — a digest, a key, a salt, a signature, a token. Immutable by construction: the host array is copied once at the boundary, and every read gives a read-only view or a fresh copy (§10.1). Equality is by CONTENT at every position, inside a declared type or as a bare operand of `==` (§3.7.5); there is no ordering (TRULIC2117). No length cap — bound one with an alias `check` when the domain needs it. One literal spelling: a list of byte values in a `Bytes` slot, `[0x00, 0xff]`. `0xDEADBEEF` on its own is a hexadecimal *integer* (§3.1.1). |
| `Date`      | `DateOnly`             | A calendar day. No time, and no zone.              |
| `Time`      | `TimeOnly`             | A time of day. No date, and no zone.               |
| `Instant`   | `DateTimeOffset` (UTC) | One point on the universal timeline. A host value must carry its own offset — see the acceptance rule below. |
| `LocalDateTime`  | `System.DateTime`, `Kind.Unspecified` | A `Date` and a `Time`. It names no zone, so it is a label rather than a point on the timeline. |
| `Duration`  | `TimeSpan`             | A fixed number of ticks — a window, never a calendar span. Two literal spellings, and the arithmetic below. |
| `CalendarDuration` | `Trulic.Runtime.CalendarDuration` | Years, months and days — a calendar span, never a window. It means something only against a calendar, so it shifts a `Date` and a `LocalDateTime` and never an `Instant`. No literal spelling; three constructors, below. |
| `Uuid`      | `Guid`                 | Canonical RFC 4122.                                |
| `Zone`      | `Trulic.Runtime.Zone`  | Zone rules, from the bundled release. A scalar, not a union — nothing closes the zone set, so no `match` is written over one. Three constructors, below. |
| `DayOfWeek` | `Trulic.Runtime.DayOfWeek` | The day a `Date` falls on. A built-in closed union of seven variants, matched by variant name. |

**Each built-in has exactly one spelling**
([ADR-0038](adr/0038-one-spelling-per-built-in.md)). A name another language
uses for a built-in is not an alias of it. In a type position, or as a literal
constructor head, it is `TRULIC2159`, and the message names the Trulic type to
write:

| Written | The error says |
| :------ | :------------- |
| a whole-number width (`Int64`, `Int32`, `Byte`, `int`, `long`, `short`, `uint`, `ulong`) | write `Integer`; bound it with a `check` clause |
| `DateTime` | it names no zone; write `LocalDateTime`, or `Instant` for a point in time |
| `Guid` | write `Uuid` |
| `string`, `bool`, `decimal` | write `String`, `Boolean`, `Decimal` |
| `double`, `float` | Trulic has no floating point (ADR-0007); write `Rational` for exact arithmetic, or `Decimal` for bounded storage (ADR-0044) |

A module that declares a type of one of those names owns it, as any
declaration does. A host API that takes an `int` or a `byte` gets
one from the host adapter, which casts where the alias's `check` has already
bounded the value:

```trulic ignore
type WireId: Integer
  check value >= 0 && value <= 2147483647 rejects WireIdOutOfRange("a wire id is 32 bits")

extern Lookup(id: WireId): Option<Customer>
// generated: public readonly record struct WireId(long Value), whose
//            constructor runs the check
// adapter:   repo.Find((int)id.Value)   // safe: the check bounds it
```

An emitted comparison against an `Integer` must use an integer literal inside
the 64-bit runtime range. `TRULIC2054` refuses a larger or smaller literal at
its source, including through a typed wrapper, call, or alias. Forall rows use
unbounded integers and do not take this emission rule (ADR-0008).

**An instant is not a label.** `Instant` names one point on the timeline, and it
always knows its offset. `LocalDateTime` names a day and a time of day. A reader
places it in some zone the value does not carry.
[ADR-0029](adr/0029-replace-the-time-model-with-instant-and-zone.md) records the
whole model.

**One projection carries the zone.** `at.in(zone)` takes an `Instant` and gives
the `LocalDateTime` it reads as in that zone. It is total: every point on the
timeline has one label in every zone.

```trulic ignore
pure InDeletionWindow(at: Instant, zone: Zone): Boolean {
  let local = at.in(zone)
  return local.Date.DayOfWeek == DayOfWeek.Sunday
      && local.Time >= Time("02:00:00")
}
```

The zone appears one time for each rule. It does not appear one time for each
component, because a `Date` and a `Time` carry a calendar label already.

The table below is generated from the compiler's `TemporalMembers` and pinned
against it, so it cannot name a member a receiver does not have. It is the
CIVIL half of what a time value carries — the components and the calendar
members that hang off one time type each. The INTRINSIC members a time value
carries as well, `add` and `Text`, are in §3.12's table, which is generated from
the receiver table the same way; neither table restates the other. A member
that takes no argument is a value, spelled in PascalCase, and a field pattern
reads it as the member access does: `Date { Year: 2026 }` (§4.7.6).


| Receiver | Members |
| :--- | :--- |
| `Date` | `.Year` `.Month` `.Day` `.DayOfYear` `.DayOfWeek` `.StartOfMonth` `.EndOfMonth` `.DaysInMonth` `.daysUntil(Date)` `.plus(CalendarDuration)` `.plusClamping(CalendarDuration)` `.calendarDurationUntil(Date)` |
| `Instant` | `.in(Zone)` |
| `LocalDateTime` | `.Date` `.Time` `.StartOfDay` `.at(Zone)` `.atEarlier(Zone)` `.atLater(Zone)` `.plus(CalendarDuration)` `.plusClamping(CalendarDuration)` `.calendarDurationUntil(LocalDateTime)` |
| `Time` | `.Hour` `.Minute` `.Second` |


`.add(Duration)` shifts an `Instant`, a `LocalDateTime`, a `Time` or a `Duration` by
a fixed window. It lowers to the host's own `Add`, so the host's answer at the
edges is the answer: a `Time` WRAPS past midnight, and an `Instant`, a
`LocalDateTime` and a `Duration` THROW when the result leaves the host type's range.
Trulic gives no diagnostic for an out-of-range shift. `.add(Duration)` declares no rejection for it.

`today.daysUntil(due)` counts the calendar days from the receiver to the
argument. It is total and exact, and it is negative when the argument is the
earlier day. It is the operation a proration factor is made of, and the proof
tier discharges it.

Every other member in the table is a civil COMPONENT, and the proof tier
refuses each one (§6.9.2). A component is a calendar reading of the count the
value encodes as, and that reading is not linear integer arithmetic. `daysUntil`
is the exception because it is a difference of two counts rather than a reading
of one. So a rule that computes over a component runs and is verified by its
`verify` rows; Z3 refuses a `forall` claim over one, and the sampler answers it.

A call-spelled member on a receiver the table has no row for is `TRULIC2111`.
`.in` on a `Date`, a `Time` or a `LocalDateTime` reports it: those types carry no
zone already, so a projection over one names nothing. `.at`, `.atEarlier` and
`.atLater` on an `Instant`, a `Date` or a `Time` report it too: an instant is on
the timeline already, and a bare day or a bare clock reading names no label to
convert. A wrong number of arguments is `TRULIC2112`, and an argument of the
wrong type is `TRULIC2113`.

**Convert a civil label to an instant.** `local.at(zone)` takes a `LocalDateTime`
and gives the `Instant` it names in that zone. A zone with transitions can give
the label a gap or an overlap:

| The label | In that zone | `.at(zone)` gives |
| :--- | :--- | :--- |
| `2026-06-11T02:30` | happened once | that `Instant` |
| `2026-03-29T02:30` | never happened — the clocks jumped 02:00 → 03:00 | `SkippedByDaylightSaving` |
| `2026-10-25T02:30` | happened twice — the clocks went back 03:00 → 02:00 | `AmbiguousByDaylightSaving` |

Those two kinds are the whole of `DaylightSavingFault`, a built-in error union
available everywhere without an import, as `ExternFault` is. A zone offers no
third way to fail: the offset in force at a label either exists once, not at
all, or twice. Neither kind carries a payload — the kind is the answer, and the
label and the zone are the caller's own arguments.

A call with `Zone.Utc` or `Zone.FixedOffset(hours, minutes)` has no daylight-saving
rejections. A call with `Zone.Of`, including `Zone.Of("UTC")`, keeps both kinds
because a named zone uses the bundled zone data. A rule that propagates the
kinds declares the channel and owes a `verify` row for each (§6.6.1):

```trulic emit
module Billing.Windows

/// The instant a billing day starts at, in the customer's zone.
pure StartOfBillingDay(local: LocalDateTime, zone: Zone): Instant
  rejects DaylightSavingFault
{
  return local.at(zone)

  verify "a label the zone names one instant for" {
    (LocalDateTime("2026-06-11T02:30"), Zone.Of("Europe/Stockholm"))
      == Instant("2026-06-11T00:30:00Z")
    (LocalDateTime("2026-03-29T02:30"), Zone.Of("Europe/Stockholm"))
      rejects DaylightSavingFault.SkippedByDaylightSaving
    (LocalDateTime("2026-10-25T02:30"), Zone.Of("Europe/Stockholm"))
      rejects DaylightSavingFault.AmbiguousByDaylightSaving
  }
}
```

Delete either rejection row and the build fails, with `TRULIC3002` naming the
kind that lost its demonstration (§6.6.1). That is Contract Rejection
Obligations, and it is what separates this from a runtime disambiguation flag: a flag is a value a caller may pass and a test suite need
never exercise, while the obligation asks the author for a real gap label, a
real overlap label, and the answer each one gives.
[design-philosophy §6](design-philosophy.md) reads the same example as *Refuse
Rather Than Pretend*.

**Two TOTAL alternatives state a policy instead.** `local.atEarlier(zone)` and
`local.atLater(zone)` always give an `Instant`, so a rule that uses one declares
no channel and owes no rejection row.

| The label | `.atEarlier(zone)` | `.atLater(zone)` |
| :--- | :--- | :--- |
| happened once | that `Instant` | the same `Instant` |
| happened twice | the first of the two, before the clocks went back | the second |
| never happened | the label shifted BACK past the jump | the label shifted FORWARD past it |

They agree on every label that is neither skipped nor ambiguous, which is almost
every label. Choosing between them is a business decision — an appointment
window opening earlier or later — and writing one of them down is how the rule
records that the decision was made.

**Both of them MOVE a label they cannot place, and the value does not say so.**
That is what being total costs, so the law is worth stating: `l.atEarlier(z).in(z)`
gives back `l`, with two exceptions.

- A label the clocks SKIPPED reads back shifted past the jump — earlier for
  `.atEarlier`, later for `.atLater`. There is no instant that reads as it, so
  no answer could give it back. An AMBIGUOUS label is not an exception: both
  instants read back as the label, so the law holds for both policies there.
- A label at either end of the representable range saturates, because the
  instant it names lies past the end. Which end a zone loses depends on the
  offset in force there, and one whose offset changed sign across its history
  loses both. `.in(zone)` makes the same trade going the other way.

A rule that must not move its label declares the channel and uses `.at(zone)`.

A `LocalDateTime` still does not fit an `Instant` slot (`TRULIC2115`, below). The
conversion is a spelling an author writes, never one the compiler supplies: the
host's implicit conversion reads the machine's zone and moves the value, and a
stated `Zone` is what makes the conversion honest.

**A `Zone` arrives as a parameter**, and three constructors build one.

| Constructor | Reads the bundled release | Notes |
| :--- | :--- | :--- |
| `Zone.Utc` | no | Coordinated Universal Time. A value, so it takes no parentheses. |
| `Zone.FixedOffset(hours, minutes)` | no | Total and machine-independent. A negative zone states both parts negative. |
| `Zone.Of("Europe/Stockholm")` | yes | Takes a string LITERAL. A text the release does not carry is `TRULIC2110`, with the release named. |

**The surface is closed on the `Zone.` spelling.** Those three constructors,
plus `.Text`, are all a module may write there. `.Text` is the rendering §3.12
gives every value. It is the one member name a `Zone.` path accepts. Every
other member on that spelling is `TRULIC2110`. That refusal is load-bearing
rather than tidiness. `Zone` is a built-in type name, so no other diagnostic
reports a member of it. The runtime type also carries public members that
emitted code calls. A module that reached one of those would pass analysis,
pass the host compiler, and fail at run time.

**A `Zone`-typed VALUE receiver has the same closed surface.** `z.Text` is the
supported rendering. `z.Id`, `z.Length`, and any other host member are
`TRULIC2123`, because they are not declared Trulic fields, intrinsics, or
resolved Trulic functions.

**A segment past the rendering is a member of that `String`.** So
`Zone.Utc.Text.Length` and `Zone.Of("UTC").Text.Length` are both legal. Every
segment after `.Text` is judged as on any string value: an intrinsic a `String`
does not carry is `TRULIC2122`, an intrinsic that takes an argument written
without parentheses is `TRULIC2120`, and any other name is `TRULIC2123`.

**A value named `Zone` does not take the name.** A parameter, a field, a lambda
parameter or a match-arm binding called `Zone` is such a value, unless its
declared type is `Zone` (the Color Color form). A path rooted on such a binding
is `TRULIC2110`. The message names the collision rather than the zone surface.
Rename the binding.

**A module that wants the name for itself DECLARES a type of it.** A `shape`,
`entity`, `union`, `error` or `type` of the name owns every `Zone` path in that
module. The gate above then stands down. A `trait` or a `tag` of the name does
not own it. Each lands in the host under another name. The same answer reads
the module's own declarations and every direct import.

**Imported type names can collide in C#.** An imported type named `Zone`,
`Locale`, `ExternFault` or `DayOfWeek` can pass analysis but make a reference
ambiguous when two C# namespaces supply that name. A collision with a built-in
scalar can select the host type instead. For example, `Boolean` maps to `bool`
even when the import supplies a shape named `Boolean`. Use distinct domain names.

The question is asked at the SITE. A binding in one match arm does not reach
its sibling arm. A lambda parameter does not reach the expression around the
lambda. So `match s { Ready(Zone) => 0  Idle => Zone.Utc.Text }` is legal.

**The zone data is bundled and versioned.** The host reads zone rules from the
operating system. It also names zones differently on each platform. So two
machines disagree while both rules stay `pure`. Purity closes the ambient-zone
hole. It does not close the data-version hole. `Trulic.Runtime` therefore ships
an IANA release and reads no host zone data. Seven host routes to the machine's
zone are refused for an `extern`. The release version is recorded in the emitted
verification manifest. So a discharged proof names the data behind it.

Only the identifiers the release defines exist. That includes the `backward`
aliases, so `Zone.Of("US/Eastern")` and `Zone.Of("Asia/Calcutta")` both
compile.

**Every time type has a literal spelling**, and each one matches what `.Text`
prints. So the text a value renders to is the text that spells it back.

| Type | Literal |
| :--- | :--- |
| `Instant` | `Instant("2026-01-01T00:00:00Z")` |
| `Date` | `Date("2026-01-01")` |
| `Time` | `Time("09:30:00")` |
| `LocalDateTime` | `LocalDateTime("2026-01-01T09:30")` — a zone here is `TRULIC2109` |
| `Duration` | `Duration("P180D")` |

A bare string literal spells the same value wherever the position states the
type. That is a field, a `verify` row, an `example` and a call argument. Either
operand of a comparison states it too. Write the spelling where no position
does.

**Scalar slots admit exact widening.** A declared return, annotated `let`, call argument, construction field, example value, verify input or transition update is a slot. A built-in scalar fills its own type. Integer also fills Decimal or Rational, and Decimal fills Rational. Nothing implicitly narrows.

A computed Rational needs `.toDecimalExact()` or `.toIntegerExact()` before a bounded slot; an annotation cannot change its arithmetic. Fractional literals default Rational. A declared numeric slot can capture a bare literal exactly, without retargeting an arithmetic node. Integer-only `+`, `-` and `*` remain checked even when the result later widens.

A fold's accumulator follows its seed and callback. Its destination cannot select different arithmetic or erase overflow. Decimal or Rational arithmetic in the callback makes the result Rational; an Integer-only callback retains Integer. Branches and table results obey the same slot and join rules. See §3.15.1 and §4.8.

**Integer arithmetic keeps its checked width.** A whole literal outside the Integer range needs an exact contextual Decimal or Rational slot. A computed Integer expression keeps each checked operation, including constant arithmetic: `(9223372036854775807 + 1) - 1` fails at the addition even though the mathematical final value fits. Widen an operand before that operation to request fractional arithmetic. A return type, alias, comparison or container cannot retroactively erase the overflow. A plain integer literal outside an Integer slot is `TRULIC2054`; `TRULIC2142` is an error for unsupported whole constants at other bounded positions.

An element of a `Bytes` literal is one byte:
`[0x00, 0xff]` at a `Bytes` slot is a byte string, and `[256]` there is
`TRULIC2142`, which names 0..255. Each element must be a constant in 0..255,
a literal or constant arithmetic such as `255 + 0`, so `[n]` over a parameter
or a `let` is `TRULIC2142` too; build such a value with `Bytes.FromHex` or
`Bytes.FromString`.

A list the binder types converts its elements one by one, and a map its keys
and values: each part fills the slot's part as a stored element does
([§3.6](#36-shapes-domain-records)), through aliases over one type, by a
widening, or into the case of a union it enters. A `List<Integer>` fills a
`List<Decimal>` slot, a `Map<String, Count>` a `Map<String, Decimal>`, and a
`Map<Integer, String>` a `Map<Decimal, String>`, also through the `Option`,
`List`, `Map` and `Result` layers inside it. Nothing narrows: the reverse of
each, and a part of another kind, is `TRULIC2115` (a `List<Option<Decimal>>`
at a `List<Option<Integer>>`, a `List<Result<Integer, String>>` at a
`List<Result<String, String>>`). An element converts as a whole value
does, so one alias does not fill another: a `List<Count>` at a
`List<Money>`, with `type Money: Decimal`, is **`TRULIC2147`**, as `Count`
at `Money` is, though an `Integer` element widens into `Money`. A list literal, a
`List.Repeat`, an item added to either, a constant `map` callback and a `fold`
seed take the slot's element instead. A map literal gives each key and value its own slot. A
typed map literal declares these slots, and an untyped map literal can take
them from its enclosing slot. A nested `with` update uses the slot of the
field at the end of its path. A field of a generic
record takes the slot its instance gives it: `Box { V: m }` at a
`Box<Map<String, Decimal>>` is judged at `Map<String, Decimal>`. A scalar fills
no `List` or `Map` slot and a list literal fills no scalar slot, so
`xs.map(x => true)` at a
`List<List<Integer>>` and `xs.map(x => [1])` at a `List<Integer>` are
`TRULIC2115`; a `map` callback at a list element takes that element as its
slot, so `xs.map(x => [1])` at a `List<List<Integer>>` runs. A callback whose
every result takes its type from the slot (a constant, a `Some`, a `None`, a
list literal), or whose element is an `Option`, lands at the element the same
way: `xs.map(x => None)` at a `List<Option<Integer>>` runs. An alias over a
`List`, a `Map` or an `Option`, on the value or on the slot, takes the same
rules as the list, map or `Option` it is. A
`Some` at an `Option` of a list or of an `Option` gives its payload the payload
type as its slot, so `Some(xs.fold([], (acc, x) => acc.add(x)))` at an
`Option<List<Integer>>` runs.

**An `Option` slot judges its payload one layer down (#1147).** An `Option` of
an `Integer` fills an `Option<Decimal>` slot at each position above. The slot
also reaches each branch of a `?:` or a `match` at the slot and each element of
a list literal in a `List<Option<T>>` slot, so
`return c ? Some(n) : None` converts the `Some` branch. `None`
passes unchanged. A `Decimal` payload at an `Integer` payload slot is
`TRULIC2115`, because the conversion would drop its fraction. A `Some` of a
constant is judged as the bare constant is, so `Some(1.5)` at an
`Option<Integer>` slot is `TRULIC2115`. Trulic checks each layer of a nested
`Option` separately. Incompatible scalar payloads
receive `TRULIC2115`, including a stored scalar alias at a built-in payload slot.
A `List`, `Map` or `Option` cannot fill a slot of one of the other two
kinds. `TRULIC2115` points at the value, including at a slot of
`Option` of a checked alias.

```trulic emit
module Docs.OptionPayload

pure Widen(n: Integer): Option<Decimal>
{
  let o: Option<Decimal> = Some(n)
  return o

  verify "a whole number is a number" {
    (7) == Some(7)
  }
}
```

A bare CONSTANT is not this rule's question, because it target-types: `42` at a
`Decimal` slot is a number, and `"2026-01-20"` at a `Date` slot is that day.
Only a bare string literal spells such a scalar: `"PT" + "1H"` is a `String`, so
at a `Duration` slot it is `TRULIC2115`. What a constant's TEXT may say is the
rule below. An unannotated `let` over a whole-number constant is an `Integer`,
as the proof reads it, so `let m = 2147483647; return m + 1` is 2147483648
(#1211).

The rule answers only where both sides ARE a built-in scalar, and an ALIAS is
not one. An alias-typed slot or an alias-typed value is **not judged by this
rule** — `Sku` in a `Quantity` slot is a host error, not a `TRULIC2115` — and so
is a shape, a union and a generic parameter. A collection, or a map's entry, at
a slot of a built-in scalar or of an alias over one is `TRULIC2115` (#1143): it
is no scalar, so the alias hazard below cannot make the answer wrong.
`return m.filter(kv => true)` and `return xs` from an `Integer` function are
two. `Some(x)`, `List.Repeat(x, 1)` and a list literal are containers too, so
`return Some(x)` is `TRULIC2115`. Only a list literal at a `Bytes` slot takes
the slot's type: a list of bytes is a `Bytes`.

That alias limit is deliberate and it is a gap. Resolving an alias here would
mean unfolding its chain, and the resolver that does so answers in the CONSUMING
module's scope: a chain whose intermediate link is shadowed by an unrelated
same-named alias there resolves to the wrong primitive: in a legal program it
answers `Integer` for a `Boolean` field. A wrong answer is worse than none for
an error nothing can suppress, so the rule declines until the resolver is fixed.

**Numeric equality widens exactly.** `Integer`, `Decimal` and `Rational` compare at their common numeric representation. `Integer == Decimal` and `count == 1.5` are defined; widening never rounds the literal. Other scalar pairs must have the same declared base. Nominal alias checks and container conversion rules remain separate (§3.15.1).

A bare literal is not one of the two operands the rule reads. It TARGET-TYPES
against the other side, exactly as it does at a declared slot, so `price == 0`
over a `Decimal` states one amount against another and `n != 0` guards an
`Integer` divisor. Numeric literals compare at their exact common numeric type, independently of storage slots. A
text spells whatever a literal spelling names, which is why
`d == "180.00:00:00"` over a `Duration` compares two windows. A `Some` payload
is the same literal one envelope in: `d.get(0) == Some(0)` over a `Bytes`
reads the `0` as the `Integer` element `get` gives, and
`o == Some(1.5)` over an `Option<Integer>` is refused because its contextual
payload slot cannot represent that fraction. The element is the one the operand declares, through an alias over the
`Option`; an element that is an alias takes the alias, as a constant takes the
other operand's type (§3.3), unless the alias carries a `check`: then the
payload is refused as `a == 0` over an `Adult` is (`TRULIC2094`), because it
has not passed that check. A payload the element's host type cannot hold,
`o == Some(9223372036854775808)` over an `Option<Integer>`, is refused
(`TRULIC2143`), and so is constant arithmetic that folds past it,
`o == Some(9223372036854775807 + 1)`, and
nothing else is said of it, because the payload is converted to the element,
where a bare comparison converts nothing and compares two values. A `Some(0)` in a
slot, a row input or a row expectation, takes the alias the slot declares.

The rule answers only where both sides ARE a governed built-in scalar. An
untyped operand, a shape, a union, a generic envelope, or a name with no ABI
row declines — over-fire is expensive for an error nothing can suppress. A
collection or a map's entry against a governed scalar is `TRULIC2116` too
(#1143): `xs == 1` over a `List<Integer>`, `kv == 1` over an entry, and
`xs.FirstOrNone == 1`, because `FirstOrNone` gives an `Option<Integer>`. Write
`xs.FirstOrNone == Some(1)`. A comparison or a logical operand is a `Boolean`, so
`xs == (a && b)` is `TRULIC2116` as well. An operand that branches, beside
one that types, is each of its results, read in its own scope:
`n == (p ? n : label)` over an `Integer` and a `String` is
`TRULIC2116` at `label`, because the host lands each result at the typed
operand. Numeric results use the shared exact join (§4.8) and are
not judged here, and a rounded value or a quotient beside a number compares as
a number (§4.8.5). Two
sibling aliases keep `TRULIC2093`, which already says the sharper thing about
them.

A function's `verify`, `verify … forall` row states its expectation with the same
`==`, against the function's success type, and the rule reads it there too — a
row is the one equality site that is not written as an expression.
Alias verification compares the direct base type instead (§6.1.4).

**A literal names a value of the type it is written for.** A text that names no
such value is refused wherever it is written — as a spelling, as a bare literal
at a stated position, or as a comparison operand. A callback's result, the seed
of a `fold`, an entry of a map and the payload of a generic case are stated
positions too. The code depends on the type: an `Instant` is `TRULIC2105`, a
`LocalDateTime` is `TRULIC2109`, a `Duration` is `TRULIC2108`, and a `Date`, a
`Time` or a `Uuid` is `TRULIC2114`. Without the refusal, the text would throw out
of a function that declares no rejection, or give a value nobody wrote.
In a `verify` row every value the row writes at a typed slot is a stated
position: an input, the expected value, an `is { … }` field or predicate, a
`rejects` payload, an `emits` event, and the argument of a call or of `it(…)`
inside any of them, a lambda's body included.

**`Date` and `Time` text is ISO 8601.** A `Date` is `yyyy-MM-dd`. A `Time` is
`HH:mm` or `HH:mm:ss`, with up to seven fraction digits on the seconds. Source and
the boundary accept the same texts, and the boundary refuses any other text as
`InvalidFormat`. `"January 2"` is no `Date`: a host reads it as a day of the
current year, so its meaning would depend on the day it runs
([ADR-0105](adr/0105-iso-text-for-dates-and-times.md)). `"24:00"` is no `Time`: it
names the end of a day, and a host reads it as the start.

**Host instants: the offset comes from the value, never from the machine.** An
`Instant` is one exact point in time. So a boundary parser accepts a host value
only when that value carries its own offset. The rule is one line, and
[ADR-0022](adr/0022-host-instants-must-carry-their-own-offset.md) records why it
refuses instead of repairing.

| Boundary input | Result |
| :------------- | :----- |
| `System.DateTimeOffset`, any offset | accepted, normalized to UTC |
| `System.DateTime` with `Kind.Utc` | accepted |
| `System.DateTime` with `Kind.Unspecified` or `Kind.Local` | refused, parse code `MissingTimeZone` |
| ISO 8601 text with `Z` or an offset | accepted, normalized to UTC |
| ISO 8601 text with a date and a time but no zone | refused, parse code `MissingTimeZone` |
| any other text | refused, parse code `InvalidFormat` |

`Kind.Unspecified` is what EF Core, Dapper, and `System.Text.Json` hand back. A
host seam that reads a UTC column into a `System.DateTime` must say so, with one
call to `System.DateTime.SpecifyKind(value, DateTimeKind.Utc)`. The refusal is a
soundness floor: no `trulic.json` key lowers it, because the key would change the
instant a verified rule computes. The parse codes are listed in
[`docs/parse-codes.md`](parse-codes.md).

Text is matched against a closed set of ISO 8601 formats: a `yyyy-MM-dd` date, a
`T` or a space, a `HH:mm` or `HH:mm:ss` time with up to seven fractional digits,
and a zone written as `Z`, `+HH:MM`, `+HHMM`, or `+HH`. A text outside that set
is refused even when a lenient parser could read it — an RFC 1123 date and a
sub-tick fraction are the two a host is most likely to meet. Deciding the zone
by inspecting the text instead would mean classifying a format space the compiler
does not define, where a misreading returns a wrong instant rather than a
refusal.

`MissingTimeZone` is reserved for a text whose zone is the **only** missing
part, so the remedy it names always works: every such text is an accepted one
with the zone removed, and putting the zone back is enough. A text with no time
of day — `2026-06-11`, or `2026-06-11+02:00` — is `InvalidFormat` instead. It
names a day rather than a moment, and accepting it would invent a `00:00` the
text never stated; calling it a missing zone would advise adding `Z`, which no
accepted format matches.

`MissingTimeZone` belongs to `Instant` alone. A `Date`, a `Time` or a
`LocalDateTime` field is not a point on the timeline. So this rule condemns no value
there. A `System.DateTime` is accepted under every `Kind`, because reading its
date or its time part applies no offset. A `System.DateTimeOffset` gives its
**UTC** date and time. That is the same instant the `Instant` row denotes.

**A zoneless `LocalDateTime` field takes the value an `Instant` field refuses.** A
host `System.DateTime` with `Kind.Unspecified` is exactly what that type
denotes, so the boundary stores it and drops the `Kind`. It refuses a text that
states a zone, and it refuses a `System.DateTimeOffset`. Keeping either would
drop an offset the host stated.

**An `Instant` literal obeys the same rule.** A literal in Trulic source is text,
so it must carry its own offset too. `"2026-01-01T00:00:00Z"` and
`"2026-01-01T02:00:00+02:00"` compile; `"2026-01-01T00:00:00"` and
`"2026-01-01"` are `TRULIC2105`, and so is any text outside the accepted instant
formats above. A `LocalDateTime` literal is the mirror. A text that states a zone is
`TRULIC2109`. Write an `Instant` if this is a point in time. Remove the zone only
if it is a zoneless label; the field then accepts the host `Kind.Unspecified`
value described above.
The compiler matches the same closed format set the boundary parser matches, so
a text a host may pass in is a text an author may write down.
The refusal is a soundness floor: a literal in a `verify` row that took its
offset from the machine made the tool that promises a machine-independent answer
produce a machine-dependent one, which is the worse half of the defect. So it
judges every position of a row that the rule above lists.

**Every generated ingress normalizes to UTC.** A `DateTimeOffset` that reaches
generated code at a non-zero offset is stored at offset zero: `shape` and
`entity` record constructors, their properties (so a `with` expression and an
object initializer normalize as well as the constructor), union variant
factories, alias conversions, function parameters, capability parameters
(`Moment`), and transition entry methods. `+02:00` is legal input and loses
nothing — it names an exact instant, and normalization reads the offset from the
value. This is what makes "a stored instant sits at offset zero" an invariant
rather than a convention: a `shape` constructor is public, so a host reaches the
domain without passing a boundary parser.

Two limits are deliberate. Normalization cannot repair a host `System.DateTime`
with `Kind.Unspecified`, because that value is already the wrong instant before
generated code runs — the analyzer shipped with the source generator refuses that
conversion where it happens. And an instant that reaches storage only through a
**type parameter** — `Box<Instant>` over `shape Box<T> { Item: T }` — keeps the
offset it arrived with, because the generic definition cannot normalize a `T`.

**A `Duration` is a window, not a calendar span.** It lowers to a `TimeSpan`,
which is a fixed number of ticks. A month is 28, 29, 30 or 31 days depending on
where it starts, so no `TimeSpan` denotes one.

A `Duration` literal is a string, in either of two spellings. A leading `P`
selects the ISO 8601 reading and anything else selects the .NET one, so no text
has two readings.

| Literal | Reads as |
| :------ | :------- |
| `"P180D"` | 180 days |
| `"PT1H30M"` | 1 hour 30 minutes |
| `"P1DT2H"` | 1 day 2 hours |
| `"180.00:00:00"` | 180 days |
| `"01:30:00"` | 1 hour 30 minutes |

The ISO reading takes days, hours, minutes and seconds, with at least one
component and a fractional second no finer than a tick. `"P1Y"` and `"P1M"` are
`TRULIC2108`: a year and a month are not fixed lengths, and any value the
compiler chose for one would be invented. `"P2W"` is refused too — `"P14D"`
says the same thing.

The .NET reading is the invariant round-trip format, `[-][d.]hh:mm:ss[.fffffff]`,
and the text must carry a `:`. `"5"` is refused although `TimeSpan.Parse` reads
it as five days, which no author writing a bare number intends. Every other text
is `TRULIC2108`, and the message names both accepted spellings.

`.Text` renders a `Duration` in the .NET spelling, so the rendered text parses
back to the same value.

The accepted set is one table, matched by the compiler and called by the
generated boundary parser, so a text a host may pass in is a text an author may
write down. A boundary value is accepted as a host `System.TimeSpan` or as text
in either spelling; anything else is the parse code `InvalidFormat`
([`docs/parse-codes.md`](parse-codes.md)).

**A `CalendarDuration` is a calendar span, not a window.** It carries years,
months and days. "90 minutes" is a fixed tick count and a `Duration` says it.
"1 month" is not a fixed anything: it means something only against a calendar,
and what it means depends on the day it is added to. So the two are different
types, and the split is the point rather than an inconvenience.

**A year is twelve months, exactly, so the two are one count.** A day is not a
fraction of a month, so days are held apart. Three constructors build a span,
and each takes ordinary expressions rather than literals — a span is usually
computed.

| Constructor | Means |
| :--- | :--- |
| `CalendarDuration.Of(years, months, days)` | all three, with the years folded into the month count |
| `CalendarDuration.Years(n)` | `n` whole years, which is `12n` whole months |
| `CalendarDuration.Months(n)` | `n` whole months |
| `CalendarDuration.Days(n)` | `n` whole days |

`Years(n)` is `Months(12n)` rather than a fourth count, and it exists because
`Of(n, 0, 0)` is the construction a reader guesses wrong. Every slot is an
`Integer`, so a year count written in the month position is a program no
diagnostic can refuse.

The three arguments of `Of` need not agree in sign, and mixing them is how an
end-of-period boundary is stated: `CalendarDuration.Of(0, 1, -1)` is "the day
before the same day next month". **Write that span with `plusClamping`.** The
rejecting member tests the missing day BEFORE the day component is applied, so
31 January plus `Of(0, 1, -1)` refuses: the month shift names 31 February, and
the day the author asked for — 27 February — is never reached. Each statement
is true on its own and the composition is the trap. `.Text` renders a span as `P1Y2M3D`, with
each component carrying ITS OWN SIGN — `Of(0, 1, -1)` renders `P1M-1D` — and
`P0D` for a span of nothing.

**That is not ISO 8601 where the components disagree in sign.** ISO 8601 puts
one sign before the `P`; per-component signs are `java.time.Period`'s
extension. A span whose components agree renders the same text under both
readings, so `P1Y2M3D` is portable and `P1M-1D` is not: an XML Schema or JSON
Schema `duration`, or a Postgres `interval`, refuses it — and the mixed-sign
span is the one this section holds up as the end-of-period idiom. A rule
cannot read the components (below), so the host builds the text for such a
consumer from the runtime value's `Months` and `Days`.

The surface is closed on the `CalendarDuration.` spelling exactly as the
`Zone.` one is: those four constructors plus `.Text`, and every other member
there is `TRULIC2110`. A segment after `.Text` is a member of that `String`, as
on the `Zone.` spelling.

**A measured span cannot be taken apart on the supported surface.** `.Text` and
`==` are the whole of what a span-typed value offers. `span.Months` and
`span.Days` are `TRULIC2123`. A component read
on the `CalendarDuration.` path spelling remains `TRULIC2110`. A threshold needs
no count: shift the start and compare, as in
`start.plusClamping(CalendarDuration.Years(18)) <= asOf`.

**MONTHS FIRST, THEN DAYS.** The order is observable, so it is stated. 31
January plus one month less one day is 27 February in a common year under this
order and 28 February under the other one, because days-first moves to 30
January and the month shift then has a day to spare. One day apart on a
boundary a notice period or a billing cycle is defined by.

**"31 January plus one month" is a POLICY, so the language offers two members
and no operator.** `+` has room for one answer, and this question has more than
one.

| Member | 31 January 2026 shifted by one month | Total |
| :--- | :--- | :--- |
| `a.plus(span)` | `NoSuchDayInMonth` | no — it declares the channel |
| `a.plusClamping(span)` | 28 February 2026 | yes |

`plus` can reject with `CalendarShiftFault`, a built-in error union available
without an import. A rule that propagates its kind declares the channel and
owes a `verify` row (§6.6.1). `plusClamping` is the separately named total member, and it answers
with the last day the shifted month does have — 29 February in a leap year and
28 in a common one.

**Rolling over to 1 March is NOT offered, and that is a decision.** No measured
rule in the domain this language is for wants it: an anniversary, a notice
period and a billing date all want the last day of the short month or an
outright refusal. Elsewhere the answer differs — legal age attained on 29
February rolls to 1 March in England and Wales, in Hong Kong and in several US
states — so the claim is about the billing-and-contract cases the two members
were chosen for, not about every rule anyone writes. Adding a third member
would make every caller of the other two choose between answers they do not
already understand, on a question they reached by accident; a rule that wants
the roll-over writes it, and the paragraph after next says how.

**Rolling over is reachable from `plusClamping`.** A clamp is the only way the
day can shrink, so `clamped.Day < start.Day` says the shift clamped, and the
roll-over is `clamped.plus(CalendarDuration.Days(1))` from there. That is why
the third member does not have to exist.

**A NEGATIVE span shifts backwards, and there is no `minus` member.**
`a.plus(CalendarDuration.Months(-1))` is the month before, through the same
member and the same policy — the sign is the span's, not the operation's. So
`a.calendarDurationUntil(b)` is negative in both counts when `b` is earlier than
`a`, the same convention `a.daysUntil(b)` follows.

**A span whose months are zero is still a span.** A call to `plus` with
`CalendarDuration.Days(days)` or `CalendarDuration.Of(0, 0, days)` cannot produce
`NoSuchDayInMonth`. Both zeros in `Of` must be literals. The call uses the same
calendar shift and needs no `rejects` clause or rejection row for that kind.
`a.daysUntil(b)` gives the exact number of days between two dates.

`a.calendarDurationUntil(b)` measures a span: whole months first, then the days
left over, both counts carrying one sign. It is the inverse of `plusClamping`
over a `Date`, and that law is swept rather than stated —
`a.plusClamping(a.calendarDurationUntil(b))` is `b`.

**Over a `LocalDateTime` the round trip lands on `b`'s DATE wearing `a`'s clock.** A
calendar span carries no time of day, so the measurement reads the two dates and
the shift keeps the receiver's time. The two halves compose to the identity only
where there is no clock to keep, which is the `Date` receiver. Where the time of
day matters, take it from the value you meant.

It is not the inverse of `plus` on either receiver: the span from 31 January to
28 February is one month, and one month from 31 January names no date.

**Two more laws do not hold, and the silence above is not a promise that they
do.** `plusClamping` is neither ADDITIVE nor INVERTIBLE: 29 January shifted a
month at a time lands on 28 March, while one shift of two months lands on 29
March, and a month forward then a month back lands on 28 January. So a schedule
built one period at a time drifts from one measured from its anchor — 31 January
chained monthly gives 28 February then 28 March, where shifting from the anchor
gives 31 March. And `a.calendarDurationUntil(b)` is not ANTISYMMETRIC: the span
back is not the span out negated, because each is measured from its own start.
Clamping is what makes all three fail, and it is the price of a total member.

```trulic emit
module Billing.Anniversary

/// The next anniversary of a start date, taking a missing day back to the
/// last day the month has.
pure NextAnniversary(start: Date, years: Integer): Date
{
  return start.plusClamping(CalendarDuration.Of(years, 0, 0))

  verify "a leap day falls back to 28 February in a common year" {
    (Date("2024-02-29"), 1) == Date("2025-02-28")
    (Date("2024-02-29"), 4) == Date("2028-02-29")
  }
}

/// The same shift, refusing rather than choosing.
pure ExactAnniversary(start: Date, years: Integer): Date
  rejects CalendarShiftFault
{
  return start.plus(CalendarDuration.Of(years, 0, 0))

  verify "a leap day has no anniversary in a common year" {
    (Date("2024-02-29"), 1) rejects CalendarShiftFault.NoSuchDayInMonth
    (Date("2024-02-29"), 4) == Date("2028-02-29")
  }
}
```

**The pair IS the provability split, and that is why there are two duration
types.** A `Duration` is an exact count of ticks, so timeline arithmetic over
one is linear integer arithmetic and a `forall` claim discharges. A `CalendarDuration`
carries months, and a month is not a fixed number of days, so no linear term
over the day count a label encodes as gives the shifted label — a `forall` claim over
`plus`, `plusClamping` or `calendarDurationUntil` reports `Refused`, naming the
type rather than a solver sort. Equality over two spans still discharges: the
name carries an uninterpreted sort, and `=` over two elements of one such sort
says exactly what the emitted comparison does. §6.9.2 reads the same split from
the proof tier's side.

**A shift outside the representable range is a DEFECT, not a rejection kind.**
It throws, exactly as an out-of-range `Instant + Duration` does
([ADR-0009](adr/0009-defects-throw-verified-means-defect-free.md)). A date the host cannot represent is
not a business outcome a caller states a policy for.

**Temporal arithmetic.** Ten combinations are defined, and every other operator
over a temporal operand is `TRULIC2107`. The temporal operands are `Instant`,
`Duration`, `Date`, `Time`, `LocalDateTime` and `CalendarDuration`. The last of
those defines NOTHING here, ordering included: a calendar span shifts a label
through a member, and one month and thirty days agree on no date, so no
comparison of two spans holds for every label they shift.

| Expression | Result |
| :--------- | :----- |
| `Instant + Duration` | `Instant` |
| `Instant - Duration` | `Instant` |
| `Duration + Duration` | `Duration` |
| `Duration - Duration` | `Duration` |
| `Instant - Instant` | `Duration` |
| `Duration * Integer`, and `Integer * Duration` | `Duration` |
| `Instant` compared to `Instant` with `<`, `<=`, `>`, `>=` | `Boolean` |
| `Duration` compared to `Duration` with `<`, `<=`, `>`, `>=` | `Boolean` |
| `Date` compared to `Date` with `<`, `<=`, `>`, `>=` | `Boolean` |
| `Time` compared to `Time` with `<`, `<=`, `>`, `>=` | `Boolean` |
| `LocalDateTime` compared to `LocalDateTime` with `<`, `<=`, `>`, `>=` | `Boolean` |

A window scales by a whole count only. The product multiplies TICKS under a
checked multiply, so it is exact and no `double` is on the path. Both orders
are one value.

`Duration / Integer`, `Duration * Decimal`, `Duration + Integer`,
`Duration + Instant`, `Duration - Instant` and `-Duration` are refused.
Dividing a window needs a rounding rule the language does not define. Scaling by
a fraction needs the host's `double`, which drops ticks past 2^53. Write
`Instant + Duration` rather than `Duration + Instant`.

**A calendar label is a position, not a quantity.** Ordering is the only
operator `Date`, `Time` and `LocalDateTime` define, and it holds between two values
of ONE of those names. Everything else over them is `TRULIC2107`:

- `Date - Date` is refused. Write `a.daysUntil(b)`, which counts calendar days
  and is total and exact.
- `Date + Integer` is refused. A day count is not a calendar offset, and
  "31 January plus one month" has no tick count. Month and day arithmetic is
  `a.plus(span)` or `a.plusClamping(span)` over a `CalendarDuration`, above.
- `Date + CalendarDuration` is refused, in either operand order, and so is
  `LocalDateTime + CalendarDuration`. The span shifts the label through a member
  because the answer is a policy. `CalendarDuration + CalendarDuration`,
  `CalendarDuration * Integer` and a comparison of two spans are refused for
  the reasons stated above.
- `Date + Duration`, `Time + Duration` and `LocalDateTime + Duration` are refused, in
  either operand order. A calendar label is not on the timeline, so an exact
  window does not shift it. Add the `Duration` to an `Instant` instead. A
  `LocalDateTime` reaches one with `.at(zone)` (§3.1); a `Date` and a `Time` name no
  label complete enough to convert, so a value of either that has to move needs
  to arrive as an `Instant`.
- `Time - Time` and `LocalDateTime - LocalDateTime` are refused. A `Time` carries no date
  and a `LocalDateTime` carries no zone, so the window between two of either is not a
  fixed number of ticks. Subtract two `Instant` values for a window.
- `-Date`, `-Time` and `-LocalDateTime` are refused. A label has no sign to flip.
- A `Date` against a `Time`, or either against a `Duration`, is refused: they
  share no scale.

`LocalDateTime + Duration` is invalid because a civil label has no position on the timeline.
A host conversion that supplies the machine zone could give a different instant on another machine.
Two `LocalDateTime` values support ordering at runtime. The [proof tier](#692-discharge) treats them as opaque and declines that comparison.
See [ADR-0029](adr/0029-replace-the-time-model-with-instant-and-zone.md).

A string literal on either side of a comparison reads as the other operand's
type. So `window >= "180.00:00:00"` states one `Duration` against another. A
literal whose text is no value of that type keeps its own refusal.

Temporal arithmetic is guarded, like the integer types: an overflow **throws**
and never wraps. `Duration + Duration` and `Duration - Duration` raise
`OverflowException` at the `TimeSpan` range end, and `Instant + Duration` raises
`ArgumentOutOfRangeException` outside the representable instant range. The two
differ because the host's do.

**Every other scalar operator is a closed table.** The numeric scalars —
`Integer`, `Decimal` and `Rational` — carry `+`, `-`, `*`, `/` and ordering, in every
pairing. Integer-only sums, differences and products remain checked Integer; a fractional operand produces Rational, and numeric `/` always produces Rational (§4.8). A `String` carries `+`
with another `String` and code-point ordering (§3.1.2), and nothing else — there
is no `String - String`. Every other governed name — `Boolean`, `Bytes`,
`DayOfWeek`, `Uuid` and `Zone` — carries `==` and `!=` alone. Any other
operator over two of these names is `TRULIC2117`: a `Uuid` is an identifier
and has no order, whatever the host defines over a `Guid`, and `Decimal / Uuid`
names no operation. Arithmetic over a `List`, an `Option`, a `Map`, a `Result`,
a map's entry (§3.12), a shape, an entity, a union, an error or an enum is
`TRULIC2117` too: `+`, `-`, `*`, `/`, `%` and a negation take scalar operands. A temporal operand is `TRULIC2107`'s question,
`String + T` is `TRULIC2106`'s and a mismatched equality is `TRULIC2116`'s, so
one fault keeps one cause.

There is no binary floating-point type. Rational supplies exact fractional arithmetic; Decimal supplies bounded storage. The exact numeric host-boundary contract is in §3.1.4.

### 3.1.1 Literals

**Numbers.** Integers (`42`), decimals (`3.14`), and hexadecimal integers
(`0xDEADBEEF`) are supported. A decimal may omit the leading zero — `.5` means
`0.5`. Numeric literals use ASCII digits (`0`–`9`); Unicode identifier characters remain valid in identifiers. Underscores may separate digits for readability in integer, decimal, and
hex literals (`1_000_000`, `0xDEAD_BEEF`, `3.141_592`); a separator may not lead,
trail, double up, or sit next to the decimal point. A hex literal requires at
least one digit after `0x`.

**Strings.** String literals are double-quoted and support the escapes `\n`,
`\t`, `\r`, `\0`, `\\`, `\"`, plus the numeric escapes `\xNN` (two hex digits)
and `\uXXXX` (four hex digits). Any other escape — or a numeric escape with too
few hex digits — is a lexer error (`TRULIC1007`); escapes are never passed
through silently. A character that changes the direction of text (U+202A to
U+202E, U+2066 to U+2069) is `TRULIC1017`, in a string, a comment or anywhere
else: an editor would show the code in another order than Trulic reads it. Write
such a character as an escape ([ADR-0106](adr/0106-text-direction-characters.md)).
A file is UTF-8, and the character U+FFFD in it, which stands for text that a program
could not read, is `TRULIC1018`; write `\uFFFD` for the character itself.
The formatter, the guide and a failed row write an escape for each character that
a reader cannot see, such as a zero-width space or a no-break space. The literal's *value* is NFC-normalized at lex time (§3.1.2),
so `"café"` denotes the same string whether the editor saved the file with a
precomposed `é` or a combining accent.

Identifier spelling and normalization are covered in
[§2.3 Names and Identifiers](#23-names-and-identifiers).

### 3.1.2 String Semantics

`String` has one deterministic, host- and locale-independent model. A domain
`check` like `ZipCode.Length == 5` must mean the same thing on every machine.

**Length.** `.Length` counts Unicode code points — not UTF-16 code units, not
bytes, not grapheme clusters. `"👍".Length == 1`; an unpaired surrogate also
counts as one, so length is total. A combining mark is its own code point,
which is why values are normalized to NFC at the boundary: the NFC spelling of
`"café"` has length 4.

**Comparison is by code point.** `==`, `!=`, `<`, `<=`, `>`, `>=` compare
Unicode code points — no locale tables, no linguistic folding, identical on
every machine. The order of two values is the lexicographic order of their
code-point sequences, in the same unit `.Length` counts. Constrained string
aliases order the same way (their comparison operators and `IComparable` order
by code point), and `.sort` with a `String` (or string-alias) key sorts in that
order. This ordinal order is suitable for a canonical form or a deterministic
tie-break. It is not alphabetical order in any language. Linguistic order can
affect a business decision. A contextual function declares `using [Collation]`
and calls `sort(key, Collation)`. The selector must return `String`, and the host
supplies the collation table. A verify row supplies a BCP 47 identifier such as
`sv-SE` or `zh-u-co-stroke`; omission uses the ordinal default. Analysis validates
the identifier against its current host data, while the runtime retains the same
check for a moved manifest. The host data is the operating system's ICU on Windows,
Linux, and macOS. Another host, or a process in invariant globalization mode, refuses
every identifier. The proof tier refuses this operation because it has
no pinned host table ([ADR-0034](adr/0034-collation-is-a-capability.md)).
The runtime API makes `Collation.For` caller-owned and disposable. A `Collation.From`
wrapper leaves its comparer under host ownership, while the shared `Collation.Ordinal`
ignores disposal.

A supplementary character therefore sorts **above** every character in the
Basic Multilingual Plane. `"😀"` is U+1F600, which is 128,512, so `"😀" > "￿"`
(U+FFFF, 65,535). The host's own comparison answers that pair the other way,
because it reads the UTF-16 storage unit and a lead surrogate is `D800`–`DBFF`
— below the BMP tail. Trulic states the character, not the host's storage of it
([ADR-0032](adr/0032-string-orders-by-code-point.md)).

An unpaired surrogate is not a Unicode scalar value, but it is still a code
point, in `D800`–`DFFF`. So `<` orders it by that code point rather than
rejecting it, and it sorts inside the surrogate block — below the BMP tail and
below every supplementary character. The rule above needs no exception for it;
the mechanics are in [ADR-0032](adr/0032-string-orders-by-code-point.md).

**The proof tier states no order for text.** `String` encodes as an
uninterpreted sort (§6.9.2, [ADR-0028](adr/0028-list-sequence-sort-and-its-refusal-boundary.md)),
so a `forall` claim that orders two `String` values is REFUSED rather than
discharged, and no proof depends on this order. The program stays legal:
the refusal is the tier's, not the language's (§6.9.2).

Every ordering of two `String` values runs one implementation, `TrulicOrdering`
in the runtime. A raw `String` comparison, a constrained alias's comparison
operators, a `verify` row's ordering operators (§6.1.1), a map's key order and
a `.sort` key all call it, so no two spellings of a text comparison can drift
apart.

**NFC at the boundary.** A `String` value is NFC where it enters, at the two
sanctioned ingest seams:

- The generated boundary parsers (`Parse` / `ParseInput`, §4.6) normalize every
  incoming string before checks run, so two visually identical inputs parse to
  the same value. Ill-formed UTF-16 (a lone surrogate) cannot be normalized and
  is rejected as `InvalidFormat`.
- Source string literals are NFC-normalized at lex time, so
  `check value == "café"` behaves identically whether the editor saved the
  source as NFC or NFD.

*Caveat:* values constructed host-side through the generated constructors or
casts bypass normalization. Route untrusted or user-entered text
through the boundary parsers; host code that constructs values directly is
responsible for handing over NFC strings.

**Only the seams normalize.** `+`, `replace` and `join` do not normalize their
result, so they can build a value that is not NFC from parts that are. Removing
`x` from `e`, `x` and U+0301 (a combining acute accent) with `replace` leaves
`e` followed by U+0301, the decomposed spelling of `é`, and `==` compares code
points, so that value is not equal to `"é"`.

**Concatenation joins text with text.** `+` on a `String` requires the other
operand to be a `String` too. `label + "!"` compiles, and so does `label + code`
where `code` is a constrained alias over `String` — an alias renames its base and
does not change how the value renders. Every other operand is `TRULIC2106`.

The reason is the same one that governs an instant's offset. `label + at`
compiled to an implicit host `ToString()` under the **ambient culture**, so one
value produced different text on different machines: measured over seven
cultures, one `Instant` renders seven ways in three different calendars, a
`Decimal` five ways and an `Integer` four. A `pure` function returned a
machine-dependent answer. An implicit rendering also picks a format the domain
never chose, which is why `Boolean`, `Uuid` and `Bytes` are refused as well even
though their text is the same in every culture: `"True"` and `"System.Byte[]"`
are no more chosen than `"01.01.2026"`. State the format where the text is
built — that belongs at the host boundary, with presentation, not in the domain.

**Rendering a value is explicit: `.Text`.** Because `+` refuses to render, the
language supplies the rendering the domain asks for by name. `value.Text` is a
built-in projection to `String`, available on every value with no import —
beside `.Length`, and for the same reason: it is a projection of a built-in, not
a library function. It is also the migration path out of `TRULIC2106`, and a
non-overridable refusal must not send an author looking for an import.

```trulic ignore
return s.Label + " @ " + s.At.Text
```

`.Text` is a function of the **value alone** — no ambient culture, no ambient
time zone:

| Type | `.Text` |
| :--- | :--- |
| `Instant` | `2026-01-01T00:00:00.0000000+00:00` (ISO 8601, offset zero) |
| `LocalDateTime` | `2026-01-01T09:30:00` (ISO 8601, no zone) |
| `Date` / `Time` | `2026-01-01` / `09:30:00` |
| `Boolean` | `true` / `false` — Trulic's spelling, not the host's `True` |
| `Integer` / `Decimal` | `-1234567` / `-1234.5` |
| `Uuid` | canonical RFC 4122 |
| `Bytes` | lowercase hex |
| `String` | the value itself |
| `Zone` | the identifier the zone was built from — `Europe/Stockholm`, `UTC`, or `+05:30` |
| `DayOfWeek` | the variant name — `Sunday` |
| `Locale` | the variant name — `Turkic` |

**Every type with a Trulic LITERAL SPELLING round-trips.** `.Text` emits the
same spelling §3.1 accepts. So a value leaves the domain as text and comes back
with no format agreed anywhere else. That round trip makes each of those
formats a decision rather than a preference.

The last three rows render, and they do not round-trip. None of the three has a
literal spelling. A `Zone` is built by a constructor. A weekday and a locale are
named by a variant reference. Each rendering is still a decision, because the
language declares all three types and states what they print.

**A user-declared union or error renders in Trulic's construction spelling.**
A variant of a `union`, and a kind of an `error`, prints as §3.5.1 constructs
it. A payload-free variant prints its name, `Active`. A variant with one field
prints the field in parentheses, `Ready("a")`. A variant with two or more fields
prints each field by name, in declaration order and separated by commas:
`Sized { Count: -2, Label: "b" }`. A `String` field prints as a string literal,
quoted and escaped as §3.1 writes one, and so does a field whose alias chain
ends at `String`, also where a generic union takes that alias as its type
argument (`Box<Label>` prints `Full("a")`). A union's type case that holds a `String` prints it the same
way, so the case holding `"Unknown"` and the inline case `Unknown` read apart.
Every other field prints as its own `.Text` does, so a variant in a payload
recurses: `Wraps(Ready("a"))`. The same text appears in `.Text`, in a captured
trace, and where a failing verify row renders a value. A module's OWN union that
takes a built-in union's name renders the same way, and so does `ExternFault`'s
`Unexpected`, whose payload tells two faults apart.

**A value prints the same at every depth.** A date, a `Boolean` or a number inside
an `Option`, a list, a map or a shape prints as the table above gives it:
`Some(2026-01-01)`. A `String` inside another value prints as a string literal, so
`["a, b"]` and `["a", "b"]` read apart
([ADR-0107](adr/0107-one-text-for-a-value-at-every-depth.md)). A shape or an entity
keeps the host's `=`, `Card { Number = 4111, Holder = "Ann" }`, also inside a variant's payload.

**That rendering is one way.** `Ready("a")` looks like a construction, and
nothing parses it back. A union or an error has no literal spelling, so the
round trip above does not apply to it. Do not read such a value back from its
`.Text`.

**Case mapping is explicit about its locale: `.toLower` / `.toUpper`.** The comparison
operators stay by code point and never fold, but a domain that must treat
`"Aftonbladet.se"` and `"AFTONBLADET.SE"` as one grouping key needs to say so,
and the fold is inside the rule because it *is* the key. Both members take a
`Locale` — a built-in union with `Invariant`, `Turkic` and `Lithuanian`, the
three tailorings Unicode defines:

```trulic ignore
row.Media.toLower(Locale.Invariant)   // "aftonbladet.se"
"I".toLower(Locale.Turkic)            // "ı", the dotless i
"I".toLower(Locale.Invariant)         // "i"
```

The locale is an **argument, never ambient**. Trulic bans the machine's current
culture and permits a named one, exactly as it bans the clock and permits a
passed timestamp — so the same input under one locale gives one answer on every
machine whose case tables agree.

**The case tables are the host's.** `toLower`, `toUpper` and
`equalsIgnoringCase` read the host's Unicode case mappings: the invariant
mapping, or the named culture's tailoring. Trulic ships no case table of its
own, as NFC reads the host's normalization data. So two hosts on different
Unicode versions can map a code point that one version does not know, and the
three members then answer differently there. The locale is never what
differs.

*These are case mappings, not case folds.* A fold is the stronger operation for
key equality, and Trulic does not offer one: the host platform exposes no
case-folding API here, and a shipped folding table would be a second source of
Unicode data beside the one NFC already reads. So `"straße".toUpper(…)` is
`"STRAßE"` and not `"STRASSE"`, and `ﬀ` does not decompose. Where a domain needs
those merges, normalize at the boundary. See
[ADR-0026](adr/0026-case-mapping-intrinsic-with-explicit-locale.md).

**`contains` and `split`.** `s.contains(t)` is an ordinal substring test; every
string contains the empty string. `s.split(sep)` splits on the ordinal
separator and neither trims nor collapses: adjacent separators produce empty
parts (`"a,,b".split(",")` is `["a", "", "b"]`), an empty separator returns the
whole string as the single part, and splitting the empty string yields one
empty part.

**`Trim`, `replace` and `join`.** `s.Trim` removes the white space at the start
and at the end of `s`, and keeps every other code point. `Trim` takes no
argument, so it is a value, as `Length` is (§3.12). White space is the 25 code
points of the Unicode `White_Space` property: U+0009–U+000D, U+0020, U+0085,
U+00A0, U+1680, U+2000–U+200A, U+2028, U+2029, U+202F, U+205F and U+3000. The
language states the set, so a host's Unicode version cannot move it. The zero
width space (U+200B), the byte order mark (U+FEFF) and the Mongolian vowel
separator (U+180E) are not white space, and `Trim` keeps them.

`s.replace(old, new)` replaces each ordinal occurrence of `old` from left to
right and does not search the text it inserts, so occurrences do not overlap:
`"aaa".replace("aa", "b")` is `"ba"`. It is total. An empty `old` returns `s`
unchanged, where the host's own replace throws. A match never starts or ends
inside a surrogate pair.

`xs.join(sep)` on a `List<String>` puts `sep` between each two parts, in list
order. An empty part keeps its place: `["", "b"].join("|")` is `"|b"`, and an
empty list joins to `""`. The element must be a `String` or an alias over
one. Another element type is `TRULIC2120`, and the message names the remedy:
render each element first, as in `xs.map(e => e.Text).join("|")`.

**Case-insensitive equality: `.equalsIgnoringCase`.** `a.equalsIgnoringCase(b)`
is `true` exactly when `a.toUpper(Locale.Invariant) == b.toUpper(Locale.Invariant)`.
That is its definition, and the runtime computes it through the same mapping,
so it reads the host's case tables as `toUpper` does (above). It takes no
`Locale`, because it always uses the invariant mapping. The comparison operators
still never fold: this is a named member, defined by a case mapping.

Because it is a mapping and not a fold, `"straße".equalsIgnoringCase("STRASSE")`
is `false`. Because the mapping is upward, equality of the lowercase mappings is
a different predicate. The final sigma `ς` (U+03C2) and the sigma `σ` (U+03C3)
both map up to `Σ`, so `"ς".equalsIgnoringCase("σ")` is `true`, while
`"ς".toLower(Locale.Invariant) == "σ".toLower(Locale.Invariant)` is `false`
([ADR-0026](adr/0026-case-mapping-intrinsic-with-explicit-locale.md)). A
compatibility character such as the Kelvin sign (U+212A) never reaches the
comparison: a literal and a boundary-parsed value are NFC (*NFC at the
boundary*, above), and NFC writes the Kelvin sign as `K`.

The proof tier refuses all four members by name (§6.9.2), as it refuses
`startsWith` and `slice`: `String` encodes as an uninterpreted sort.

### 3.1.3 Decimal Equality

`Decimal` equality is **value-based and scale-insignificant**: `1.0 == 1.00`
is `true`. A decimal denotes a quantity, not a spelling — `1.5` and `1.50` are
the same amount of money or weight — and the proof tier's `Real` encoding is
inherently scale-free, so value equality is the one rule the runtime and the
prover share. Ordering (`<`, `<=`, `>`, `>=`) compares the same way.

The rule is uniform across every equality-consuming construct:

- **Literal patterns** in `match` compare by value, so `1.0 =>` and `1.00 =>`
  are the *same* pattern — the duplicate arm is refused with `TRULIC2087`
  (§4.7.6).
- **`Map<Decimal, _>` keys** and **`List.contains`** operate by value:
  inserting under `0.5` and then `0.50` updates one entry.
- **Verify expectations** and `check` predicates assert value equality.

The same per-field recursion generalizes to every composite — see §3.7.5 for
the full equality algebra under composition.

**Scale is presentation-only.** A decimal value carries its stored scale into
rendering — host `ToString` may print `1.00` where an equal value prints `1.0`
— but no domain operation observes it. Rendered output (a trace binding, a
host log) can therefore show different spellings of equal values; equality,
matching, and keying never do.

### 3.1.4 Decimal Precision, Scale and Range

`Decimal` stores `±c × 10⁻ˢ`, with `0 ≤ c < 2⁹⁶` and `0 ≤ s ≤ 28`.
Scale does not affect identity (§3.1.3). Supplied Decimal values remain exact.
Decimal is a bounded representation, not an arithmetic rounding policy.

Fractional arithmetic returns Rational (§4.8). For example, multiplying the
smallest positive Decimal by one half returns an exact Rational below the
Decimal storage grid. Adding a fraction to the largest Decimal produces the
exact Rational sum. Neither operation silently rounds back to Decimal.

An explicit `.toDecimalExact()` checks the coefficient and scale. It fails
when the exact value has no Decimal representation. Select a business grid
with `rounded` before conversion when the policy requires settlement.
A cent-grid domain and Decimal storage answer different questions: a Decimal
may have fractions of a cent, while a Rational cent amount may exceed storage.

**Exact numeric host boundary.** Direct approximate numeric inputs are rejected, including float/double, Half, NFloat and Complex in opaque generic fields and dictionary keys. Unknown host types that advertise a numeric interface need an exact host adapter. Decimal dictionary keys use the exact Decimal parser; Rational keys use exact Rational text. `EmittedCodeExecutionTests.OpaqueNumericKeys_PreserveExactValues` and `EmittedCodeExecutionTests.OpaqueNumericKeys_RejectInexactOrInvalidText` hold the three numeric roots across ingress, output and roundtrips. Opaque CLR BigInteger values use whole-integer JSON numbers; keys use invariant integer text. Integer text is accepted on input; fractional, exponent and metadata-object forms are rejected. `EmittedCodeExecutionTests.OpaqueIntegerBoundary_PreservesTheWholeValue` and `EmittedCodeExecutionTests.OpaqueApproximateBoundary_RejectsEveryPlatformScalar` hold these routes, including nested values and keys.

A host conversion from binary floating point to Decimal happens before this boundary and can already lose information. `Rational.FromDecimal` preserves the supplied Decimal bits; it cannot recover the host's intended spelling. SDK/runtime changes can change those upstream conversions, including compiler-folded casts. See the [numeric runtime upgrade gate](testing/numeric-runtime-upgrade.md).

Typed verification preserves Decimal input bounds and representability, and
Integer input bounds. Rational results carry neither bounded type's limits.
A conversion owes its own definedness obligation. A strict alias landing also
owes the domain's checks; a proof of representation alone cannot grant it.
See §4.8.8 for proof, witness and operational limits.

An exact third survives subsequent arithmetic:

```trulic emit
module Docs.DecimalDivision

pure Third(a: Decimal): Rational
{
  return a / 3.0

  verify "a third remains exact" {
    (1.0) == 1.0 / 3.0
  }
}

pure ThreeThirds(a: Decimal): Rational
{
  return (a / 3.0) * 3.0

  verify "three thirds is one" {
    (1.0) == 1.0
  }
}
```

## 3.2 Physical Quantities (Constrained Aliases)

Domain-typed quantities — a weight, a rate, a temperature — are modeled as
**constrained aliases** (§3.3). A constrained alias carries the unit in its name
and its floor/ceiling in a `check`:

```trulic
type WeightKg: Decimal
  check value > 0.0 rejects InvalidWeight("weight must be positive")
```

## 3.3 Constrained Aliases (Validated Types)

Aliases impart semantic meaning to primitives and enforce validation logic. All constrained types are valid by construction—there is no "pending" or "unvalidated" state within Trulic.

- **Syntax**: `type <Name>: <BaseType> check <Condition> rejects <Error>`
- **Condition**: a `Boolean`, or an alias of one. A condition of another type is `TRULIC2004` at the condition, here and in a function's or an arrow's `check`, and so is an `if` condition (`if (n)` over an `Integer`) or an operand of `&&`, `||` or `!` (`n && true`), at that operand.
- **Host type**: The generated .NET value type wraps the base value. Use `Create` to handle a failed check before a call ([§4.6](#46-typed-net-calls)).

```trulic
type ZipCode: String
  check value.Length == 5 rejects InvalidFormat("Zip must be 5 chars")
```

An alias can specify its construction boundary with attached `verify` blocks
([§6.1.4](#614-alias-construction-verification)). Generated C# gives the host
three ways to build an alias from a base value. All three run the same checks,
and so does a host `alias with { Value = … }`:

- `Alias.Create(baseValue)` returns `Result<Alias, E>` and does not throw for a
  failed check. `E` is `Alias.Rejection` when each check names an inline
  rejection, the error type when each check names a member of one declared
  `error`, and the generated union `Alias.CreateRejection` when the checks
  name rejections of more than one owner and no check rejects with text only.
  When each check rejects with text only, `E` is `String`.
- The constructor `new Alias(baseValue)` and the cast `(Alias)baseValue` throw
  `AliasValidationException` for a failed check (below).

C# reads an alias as its base type, and as each type on its alias chain,
without a cast. A base value enters an alias only in one of the three ways
above, also when the alias has no check, so `Price p = raw;` does not compile
([ADR-0109](adr/0109-an-alias-is-entered-by-a-cast-in-csharp.md)).
In C#, `==` and `!=` between two different aliases would compare their base
values. The analyzer that ships with `Trulic.Runtime` refuses them with
`TRULICA005`, as a module does with TRULIC2093, unless one alias is built on
the other. Cast both sides to the base type to compare the base values.
`alias.Equals(baseValue)` compiles and answers false.

`default(Alias)` and `new Alias()` run no code, so they hold the base type's
default value without a check. Generated host entries re-run the checks on each
alias they reach in [the entry walk](#36-shapes-domain-records). They walk the
base first, so an alias chain reports the first failure in construction order.
A default value that passes the checks can enter Trulic.

If an alias check evaluates to false, a public function returns its typed
rejection when the `rejects` clause carries it. A transition entry or a public
function without a matching clause throws `AliasValidationException` for that
failure. An extern reports its `Unexpected` fault (§4.1). Rejections that only
the host entry can return follow the evidence rule in §6.6.1.

Trulic exposes that boundary as `Alias(value)`. The call accepts exactly one
value of the alias's direct base type and is a landing (below). As the subject
of a `match`, it is the handling form (§4.2).
Local, imported, import-qualified, and full module spellings use the same
binder resolution. An alias chain constructs and validates each direct base
before it constructs the outer alias. A function that owns the spelling keeps
ordinary function-call semantics; a lexical value binding shadows a type head.
A record construction does not build through an alias: over
`type Billed: Bill`, `Billed { ... }` is `TRULIC2148`, and
`Billed(Bill { ... })` builds the base and converts it; over a chain the
remedy names the shape or entity at its end. A member read through such an
alias reads the field of the base, through every alias of a chain: over
`b: Billed`, `b.Total` is the `Total` of the `Bill` it wraps (#1209).
A record construction builds a shape, an entity or a variant with named
fields. A union, an enum, a trait or an alias over one of them there is
`TRULIC2152`. The same holds for an `error` declaration, and for a built-in
other than `List<T> { }`, `Set<T> { … }` and `Map<K, V> { … }` literals: `Integer { }` and
`Option<Integer> { }` are `TRULIC2152`. Only a `Map` has entries, so
`Item { "Count": 1 }` over a shape is a parse error. A field with no value
in the braces is `TRULIC2153`, also in a construction without a name (`{ Count: n }` at a slot of the shape)
and in an entity that a row lists after `given` or `expect`. A pattern names only the fields it tests, so
neither rule judges a pattern.
A field named twice is `TRULIC2036`, in a construction and in a pattern, and a
name a shape or an entity does not declare is `TRULIC2010`, with the declared
fields (§5.6 states both rules for every list of field names).
An alias over a `trait` is `TRULIC2154`: a trait has no values of its own to
wrap.

**Alias rejections** (ADR-0041). A check can name the rejection it raises. A
message expression can read `value`. An unnamed check such as
`rejects "empty"` uses its `String` message directly as the rejection value.
A row can expect that text with
`("") rejects "empty"` ([§6.1.4](#614-alias-construction-verification)).
A non-text scalar in the message slot
gets **`TRULIC2115`**. An inline name, such as
`OutOfRange("a wire id is not negative")`, declares a
member of the alias's own closed rejection set, and its scoped name is
`WireId.OutOfRange`. Its declaring check supplies the message in parentheses.
A function check, a body `reject`, a verify row or a match arm that writes
positional arguments on the member gets **`TRULIC2172`**, including when
that application is one result of a `?:` or `match` rejection
expression. Write the member alone. A `rejects` clause takes the member name
without parentheses.
A check that names a declared error member, such as
`rejects OrderError.InvalidMoney`, raises that member, and so does a check
that names another alias's or record's rejection, such as
`rejects WireId.OutOfRange`. Such a rejection carries no fields. A check, a
`reject`, or a function's verify row whose clause carries it, that writes
braces on it, bare or under its owner (`rejects WireId.OutOfRange { … }`,
`reject OutOfRange {}`), is **`TRULIC2172`**. An alias's verify row takes no
payload at all, so braces there are **`TRULIC2004`**, and a function's row
that names an alias or record rejection outside its clause gets **`TRULIC3004`**
before payload checks. A row that names a member of another declared error remains
an executable false claim.

A function names an alias rejection in its `rejects` clause as it names a member
of a declared error: `rejects WireId.OutOfRange`. The bare name `OutOfRange` is
legal when exactly one visible alias declares it; when two do, the bare name is
**`TRULIC2170`**. The clause names each rejection of an alias, so the alias name
alone (`rejects WireId`) is **`TRULIC2171`**. An inline name is a real error
member, so a name that is also an error type, a member of a visible `error`, a
member the alias's generated type has (`Value`, `Create`, `Rejection` and the
others), a member its own record declares (`Message`, `Equals`, `GetHashCode`,
`ToString`, `PrintMembers` or `EqualityContract`), the alias
itself, `Clone` (the rejection is a member of the alias's `record struct`,
§2.3), a member `object` gives that the rejection's static member would hide
(`GetType`, `MemberwiseClone`, `ReferenceEquals`; CS0108, §2.3), or a function
the module calls by its bare name (`rejects Neg("…")`
beside `pure Neg`, which reads as a call to it) is **`TRULIC2003`** at the
check, and only that: the text a call spelling passes is not reported again.
A check may name the alias's own rejection under the alias's name, with or
without its module (`rejects Zed.Small` or `rejects M.Zed.Small` beside
`rejects Small` in `Zed`); it names the same rejection, of the same owner.

A check of an alias, a shape or an entity raises one rejection. A `?:` or
`match` after its `rejects` may choose the text of an unnamed
check, and that text may read the record's fields as an alias's reads `value`
(`rejects X == 0 ? "zero" : "negative"`). A result that names a rejection or
gives an error value is **`TRULIC2208`** at the expression: write one check
for each rejection, with the condition that selects it. A `with` on the
rejection is `TRULIC2010`, as in a function's check, and a call to a function
that rejects or emits in the rejection is `TRULIC2141`.

A `shape`'s or an `entity`'s check names its rejection the same way. In
`shape Account { Balance: Integer  check Balance >= 0 rejects Negative("a balance is never negative") }`
the inline name declares `Account.Negative`, a member of `Account.Rejection`
that carries the check's message, and a `rejects` clause, a `reject` statement,
a row and an arm name it as they name an alias's. The generated record holds
`Account.Rejection`, `Account.Variants` and a static member for each name; a
generic record holds them on its non-generic companion, so `Box.Empty` names a
rejection of `Box<T>`. The name may not be one the record already has (a field,
an example, the record itself, a member of its generated type such as
`Parse`, `Create`, `Rejection` or `Variants`, or a member of its own record
such as `Message`), an error type, a member of a visible `error` or a function
the module calls by its bare name: each is **`TRULIC2003`** at the check. The
record implements `CompareTo` explicitly, so `rejects CompareTo` is free;
`rejects Clone` is refused too, since the rejection is a member of the record
(§2.3), and so is a member `object` gives that the rejection would hide
(`GetType`, `MemberwiseClone`, `ReferenceEquals`), on a generic record's
companion as well. A generic record's rejections sit on its companion with
its nested types. A rejection may take the name of a field or of a member only
the generic type holds, such as `Parse`, `Create` or `Deconstruct`, or
`Clone` (`rejects Parse` in `shape Box<T>`). The `Command` a
`transitions` block generates is taken only where the block generates it, so
not beside a generic host's block or one whose transitions overload a name. A
field named like a nested type the checks generate is the field's refusal,
**`TRULIC2169`** (§2.3).

**Landings.** A landing is a position where a base value becomes an alias value
and the alias's checks run (§3.3.1): an annotated `let`, a `return`, an
argument, a record field, and `Alias(value)`. A landing is a call that can
reject. In a function whose `rejects` clause carries the rejection that a
failed check names, the landing rejects the function with it, as a `reject`
statement does. A body can also write `reject OutOfRange` itself. Elsewhere, a
failed check throws `Trulic.Runtime.AliasValidationException`. A landing inside
a lambda always throws, because the lambda can run after the function returns.
A landing in one of the function's own `check` preconditions is a landing like
one in the body: it rejects with the carried rejection and owes its `rejects`
row. A stored container whose elements convert to those of an alias over a
container lands at that alias as a whole value: with `m: Map<String, B>` and
`type Prices: Map<String, BA> check value.Length > 1`, `return m` converts
each entry and then builds a `Prices`, which runs its check, so it lands as a
value of `Map<String, BA>` does, at every position above and inside `Some(…)`
or a list literal. At an alias over `Prices` it lands at each alias of the
chain. The same stored-element rule applies to a list literal, `List.Repeat`
and an `add` onto a list builder. The completed list enters the outer alias;
an intermediate receiver takes its base List slot. Elements keep their own
landing positions, and branch results land separately.
Suppose `b` has type `B`, `BA` is an alias over `B`, and `OptBA` is a checked
alias over `Option<BA>`. When `Some(b)` fills an `OptBA` slot, the payload
converts to `BA` and the completed option lands at `OptBA`. This applies in a
generic case payload, a record field, a typed `let`, a return, a function
argument, an element of a list literal, or a value in a map literal. The outer
check `value != None` accepts this `Some(b)`. The outer check `value == None`
reports `TRULIC2173` at `Some(b)`.
A Map or List construction with written type arguments keeps its entry types. Its later stored conversion owes the outer and element checks. Open contextual literals keep their entry landings. An element that enters an alias with checks lands on its own (§3.10).
The seed of a `fold` that is no list literal, `List.Repeat` or intrinsic call
(`ms.fold(m, …)`, `ms.fold(Some(m), …)`) is no landing, nor is a branch
result or a payload of it: the fold accumulates at the seed's own type,
and only its result lands.
A `map` callback whose result does not fill the list's element (`x` with
`ms: List<List<B>>` at a `List<Gate>`, or `Some(x)`, `[x]` or a branch of
them at a `List<Option<Gate>>` or `List<List<Gate>>`) is no landing, and no
part of its result is: the list the call returns lands element by element.

```trulic emit
module Docs.AliasLanding

type WireId: Integer
  check value >= 0 rejects OutOfRange("a wire id is not negative")

/// Lands an Integer at a WireId. A negative one rejects the call.
pure Wire(i: Integer): WireId
  rejects WireId.OutOfRange
{
  let wire: WireId = i
  return wire

  verify "lands or rejects" {
    (7) == 7
    (-1) rejects WireId.OutOfRange
  }
}

/// Handles the rejection in place.
pure WireOrZero(i: Integer): Integer
{
  return match WireId(i) {
    WireId.OutOfRange => 0
    w => w.Value
  }

  verify "each outcome reaches its own arm" {
    (7) == 7
    (-1) == 0
  }
}
```

**The landing gate** (#751). A landing whose rejection the function does not
carry, and that no `match Alias(value)` handles, would throw at run time. So
the value must be valid there, and `trulic compile` and the editor ask Z3 to
prove it from the facts in scope. The facts are the checks of an alias-typed
parameter, a field or a callee's result, the conditions of the `if` and
`match` arms that lead to the landing (an arm's pattern and its `when`), the
rows of a decision table above the row that holds the landing (which do not match
there), an earlier `return` or `reject` that leaves the path (also when the
`if` has an `else` that does not leave), and an earlier landing on the same
path. A name a `match` arm or a lambda binds is its own value, never an outer
name it shadows. A fact that code states, such as a callee's check or an
earlier landing, holds only where that code ran, so a branch whose condition
Z3 does not read gives no fact outside it. A guard that restates a check
proves it there, whatever Z3 reads of the check: under
`if (xs.all(x => x > 0))` the landing `let p: Positives = xs` passes
`check value.all(x => x > 0)`, because the guard is that check with `value`
read as `xs`. The guard may be one conjunct of an `&&`, the condition of an
`if` that leaves taken on its other side (`if (!xs.all(x => x > 0)) { return
0; }`), or one of the function's own `check` preconditions. It must read as
the check reads: a guard that only implies the check (`n > 5` for
`value >= 0`, `xs.any(…)` for `value.all(…)`) is left to Z3, and a name an
arm or a lambda rebinds restates nothing about the outer name. Each name the
check itself writes must name the same declaration at the guard: an imported
alias's `check Good(value)` calls its own module's `Good`, so a guard
`if (Good(n))` in a module with a `Good` of its own restates nothing, and Z3
reads the check's call as no function of the importing module, never as its
own `Good`. When Z3 cannot prove
that the value passes every check of the alias, the build fails with
**`TRULIC3020`** at the value. The message gives one of two reasons:

- Z3 found a counterexample: `` `i` may not be a valid WireId: Z3 found it can
  be -1, which fails `value >= 0` (WireId.OutOfRange). `` Z3 moves each input
  toward zero, so the counterexample is the nearest failing value it finds.
- Z3 cannot decide, because it does not read a fact the proof needs:
  `` cannot prove that `x` is a valid WireId: Z3 does not read what
  `xs.filter(x => x >= 0)` holds beyond its element type. ``
  Rational arithmetic remains exact; explicit bounded conversions owe their own representability checks.

A value that a redacting tag protects stays out of the message, the
counterexample and the help: `This value may not be a valid WireId`. A tag on
the parameter or the field that takes the value protects it, and so does a tag
on the result of the function that returns it. A check or a remedy that would
repeat the value shows `[redacted]` in its place.

The help line gives the remedies in the order the language prefers them: take
the value as an alias-typed parameter, so the caller lands it; guard the
landing with the check; handle the rejection with `match Alias(value)`; or
declare the rejection in the `rejects` clause (not in a lambda). The editor
shows the remedies on the lines after the message. `trulic explain
TRULIC3020` shows an example with its corrections. There is no
annotation that skips the gate, and the sampler does not answer a landing.
`TRULIC3020` is an error that `trulic.json` cannot lower. The editor offers
two quick fixes: one declares the rejection and adds the row from Z3's
counterexample, and one wraps the value in `match Alias(value)`.

`dotnet build` runs no solver, so the source generator judges only a
constant: a value the [Core-IR evaluator](../CONTEXT.md) computes with nothing in
scope, built from literals, operators, lists, options, records, enum members
and examples. The evaluator runs the alias's checks on the constant as the
runtime does. A list with an item that is no constant is no constant, so `[n]`
is not judged. Where the alias's base is an alias with checks, the base's
checks run first, as the host's landing runs them. A literal the slot types as
the alias itself (`let none: Items = []`, `let p: Present = None`) lands
there like any other value: the host builds the alias from it and runs its
checks, so it is judged, it rejects through a clause that carries the
rejection, and otherwise it owes the gate's proof. A constant that fails a
check of its alias fails on every path,
so it is **`TRULIC2173`**, an error, even when the function's clause carries
the rejection and whether or not a row reaches it: write `reject` for a
rejection the function means to raise. A check that calls a function leaves
the landing to the gate, like any other value; a call over constants, such as
`Minus(5)`, is no constant. Each result of a `?:` or a `match` is
judged alone. An operand of an operator is not a landing, because the host
compares and computes on the base value: `n > 1000` over `n: Small` builds no
`Small`. A verify row's expectation is not a landing either, because the
emitted row guards it and fails the row when its alias refuses it. A row
input is a landing at its parameter, or at the command parameter of a
transition row's call. One that fails the parameter's alias fails the row on
every run, before the function or the transition runs, so it is
`TRULIC2173` at that input even when the row expects a rejection: the build
reports a constant input, and the run reports a computed one. Only a row of
the alias's own `verify` block shows the values the alias rejects. The
diagnostic leaves out a value that a redacting tag protects, as `TRULIC3020`
does, and quotes no record that holds one.

A shape's or an entity's checks are judged the same way wherever a record is
built from values the build reads: a record literal, a `with` (over the fields
it sets; a field it keeps is unknown) and each record its nested or indexed
paths rebuild (`r with { Slots[0].Count: -2 }` rebuilds the first slot), an `example`, an `init { … }` seed, a
transition arrow's `with { … }` and a verify row's input. A record a `rejects`
row's input builds is judged too: no boundary refuses a record a row builds,
so it fails before the function runs. A record that fails a check there is
**`TRULIC2173`** at the value that builds it, naming the check and its
rejection (`` `Account { Balance: -5, Limit: 2 }` is not a valid Account: it
fails `Balance >= 0 - Limit` (Account.Overdrawn) ``). A check that reads a field
the build does not read, or calls a function, leaves the record to the gate.
A row's expectation is not judged, because the emitted row guards it. The `where`
and the rows of a `forall` claim are judged like a body.

**How the build checks examples and record seeds.** The
build computes an `example` or an `init { … }` seed made of constants. One it
cannot compute, most often because it calls a function (`Balance: Neg(5)`), is
normally read in the build's row run: the host builds it, and every check on the
way runs. That holds for a record without checks too, because the call can feed
an alias with a check (`Count: Zero()` where `Count: Positive`), an item of a
list, a payload, a nested record or the parameter of another call. One that
fails a check is **`TRULIC2173`** at the example or the seed (`` example
`ByCall` is not a valid Account: Not a valid Account: a balance is not
negative. ``, or `` example `Bad` holds no valid Positive ``), whether or not a
row reads it. One that throws anything else, such as an overflow, is
`TRULIC3020` there, since nothing shows it is valid. A value in a seed is a
landing too, so where the gate shows which one fails, its `TRULIC3020` at the
field is the one error.

A generic record has no `Initial` to run because the host supplies the type
arguments. For each seed field the build cannot compute, Z3 must prove that
the expression can run without a fault such as overflow. This applies even
when no `check` reads the field. Z3 must also prove each record check that
the build cannot decide. If Z3 cannot read a required expression or prove
it safe, the build reports `TRULIC3020` at the seed.

`trulic compile` reads these; `dotnet build` stays analysis-only, so it
judges only the examples and seeds built from constants.

**A record is a landing too.** A record literal or a `with` of a shape or an
entity that has checks builds the record, and its guard runs the checks
there, wherever it stands, a comparison included (§3.6). So it lands as an
alias value does: in a function whose `rejects` clause carries the rejection a
failed check names, the function returns it; the obligations count it, so the
clause owes a row for it (`TRULIC3002`). In other contexts, a failed check
throws `RecordValidationException`. A record built in a lambda keeps its throw, and
so does a record a nested or an indexed path rebuilds: `p with { Home.City: c }`
builds `p.Home with { City: c }`, `l with { Items[0].Balance: n }` rebuilds
the first item with a new balance, and a map entry's path (`m with { Named["a"].Count: n }`)
and a transition arrow's nested update build theirs the same way. Each re-runs
its record's checks where it is built, whether or not the outer record has
checks, so it is a landing of its own type whose clause never carries it: the
gate proves every check, the build judges a constant (`TRULIC2173`), and the
remedies are a guard over the value the path sets, the arrow's own `when` or
`check`, or setting the field to a whole record, which lands where it is built.
Z3 reads a nested path's record as the field's record with the one field set,
and no item of a list or entry of a map, so an indexed path's record is proven
by a guard that restates its check or is `TRULIC3020`. The outer record does
not read a field such a path rebuilds as the field it was.
The gate proves each check the clause does not carry. A check reads the
record's fields, so Z3 reads each one as the value the literal sets it to, or,
for a field a `with` keeps, as the base's own; and a record the function is
given passed its checks, since every construction runs them, a host entry
re-checks a record it is handed and an extern's wrapper re-checks a record its
host body returns, so they are facts about its fields. Each such fact is the
one the declaration the type names states, read in the module that writes
it: an imported record's `Amount: Signed` is its own module's `Signed`, never
an alias of the proving module spelled alike, and a member of a member reads
the field of the type the first member holds (`h.Owner.Age` over an imported
`Holder`'s `Owner: Person` is that module's `Person`'s `Age`), never the field
of the proving module's `Person`. A payload field or a type case of an
imported union holds its own module's alias the same way. A guard
that restates a check with the fields read as those values proves it:
`if (n >= 0) { return Account { Balance: n, Limit: 10 } }` proves
`Balance >= 0`. Where Z3 cannot prove a check, the build fails with
`TRULIC3020` at the literal or the `with`:
`` `Account { Balance: n, Limit: 10 }` may not be a valid Account: Z3 found
that for n = -1 it fails `Balance >= 0` (Account.Negative). `` The help line
names the remedies: guard the fields the failing check reads, take the record
as a parameter, so the caller builds it, or declare the rejection. A
transition arrow's update rebuilds its record too, and owes the same proof;
a landing anywhere in an arrow may assume what that proof does, and the
remedies are the arrow's own `when` or `check … rejects` (§3.6.1, item 16).

A landing whose rejection the clause carries owes no proof. But Z3 also asks
whether any value that the landing can take passes the alias's checks. When
the code reaches the landing and none does, as for
`let w: WireId = -Magnitude(i) - 1` where `Magnitude` never returns a
negative number, the landing fails on every path. That is `TRULIC2173` too,
at the value: write `reject` for a rejection the function means to raise. A
landing no input reaches, such as one under `if (i > 5)` and `if (i < 3)`,
fails nowhere and is no error.

A proven landing keeps its run-time check. If a row or a sample throws at a
landing the gate proved, the proof and the run disagree. The build then
reports **`TRULIC3021`**, an error that `trulic.json` cannot lower: it is a
soundness defect of the gate, to report rather than to work around. The alarm
needs a proof to accuse: the gate proved every landing of that alias in that
function. A record's guard throws as an alias does (`Not a valid Account: …`),
and the build reads its throw by the same rule. The command line and the
editor read a throw by the same rule.
Mutation analysis judges the landings of each variant. A counterexample
distinguishes the variant by analysis. A timeout or refusal gives no credit.
The rows can still distinguish the variant.
A variant of an alias, or of a shape or an entity with checks, is judged by
every landing its type reaches, in its module and in each module that imports
it; a variant of a shape or an entity also owes its transition arrows' proofs
(§3.6.1, item 16).

`AliasValidationException` is an `ArgumentException` subtype. Its `Error` holds
the `ValidationError` path, code, and message. `RejectionKind` holds the
rejection identity, `Rejection` holds the typed rejection (a member of
`Alias.Rejection`, or the declared error member), and `CheckLabel` holds the
optional check label. The exception message ends with the check's message. A
declared error member's identity includes its declaring module and error type.
The rejection identity and validation code are distinct: several rejection
identities can map to the same boundary code.
`Parse` and `ParseInput` retain their accumulating boundary-parser behavior.

A constrained alias whose base is a reference type rejects `null` before any
`check` predicate runs: `Validate(null)` returns `false`, `Create(null)`
returns `MissingRequired`, `new Alias(null!)` throws `AliasValidationException`
with `MissingRequired`, and boundary parsing reports `MissingRequired`. When
C# default-initializes a constrained alias (`default(T)`, `new T()`, or a
default array element), the compiler classifies the zero value statically
without a solver: if every check accepts the zero value, reads carry no extra
overhead; otherwise, reading `.Value`, deconstructing, comparing, converting,
or serializing a zero-initialized value throws `AliasValidationException` (or
`JsonException` on JSON write), while `ToString()` and debugger rendering
remain safe and never leak redacted values. The host Roslyn analyzer ships
transitively with `Trulic.Runtime` (so applications referencing a compiled
domain library receive the same diagnostics without `Trulic.SourceGenerator`)
and flags explicit C# defaults of constrained aliases with `TRULICA003` (error
when default is proven invalid) or `TRULICA004` (warning when default validity
cannot be proven).

An alias chain must end at a type that is not an alias. A chain that returns
to an alias it has passed, such as `type A: B` with `type B: A`, renames no
type, and the compiler refuses it at each alias on the cycle (TRULIC2127).
An alias must also have a finite inline value layout. `Option` and both
channels of `Result` store their values inline, so they cannot close a cycle
back to the alias; the compiler reports TRULIC2129. `List` and `Map` store
their elements behind references and can break such a cycle. An alias that
names itself inside an `Option`, a `Result` or another alias past such a
boundary (`type Pile: List<Result<Account, Pile>>`, or `type Stack:
List<Layer>` over `type Layer: Option<Stack>`) is a finite value; its
generated type keeps its value behind a reference, because the .NET runtime
does not load a value type whose field holds such an instantiation of itself.
It is still a value: `Equals`, `GetHashCode`, `Value` and `default` read as
for any alias.

A shape or an entity whose every value holds another value of the
same type has no finite value, so it is TRULIC2129 as well:
`shape Node { Next: Node }`. The message shows the cycle. Put the field that
holds it in an `Option`, a `List` or a `Map`.

An alias over a union also renames its variant values. If `type SA: Status`,
then `SA.Draft` denotes the same nullary value as `Status.Draft`. The compiler
lowers the alias-qualified spelling to the underlying union and applies the
same wrong-union diagnostic as it does to a union-qualified value.
Nested destructuring follows the same rule. A payload typed through an alias
matches its terminal union variant through the alias wrapper's `Value` field.

### 3.3.1 Coercion Lattice (Nominal Isolation)

A constrained alias is a **nominal** type: the name carries the meaning, so
the type system keeps aliases apart even when they share a base.

- **Alias → base widens implicitly.** An `Email` flows into any `String`
  position — an argument, a return, a base-annotated `let` — without
  ceremony. Widening loses the refinement, never validity.
- **Base → alias only through a validating landing position.** Within
  Trulic, a raw base value becomes an alias value only where the alias's
  validation runs: a constructor field (`User { Email: … }`), an alias-typed
  argument or field position, an annotated `let`, a `return`, an explicit
  `Alias(value)`, or a boundary parser. There is no unvalidated path into an
  alias. A landing is a call that can reject: it rejects the function where
  the function's `rejects` clause carries the rejection, and throws elsewhere
  (§3.3).
- **Distinct aliases keep their identities.** Two distinct aliases — even over the same
  base — are not comparable with `==`/`!=` (TRULIC2093), and a function-call
  argument whose alias differs from the parameter's declared alias is
  refused (TRULIC2093). `type A: B` is *not* a sibling of `B`: `A` widens
  along its own chain.
- **Alias `==` raw value requires an explicit unwrap.** `email == someString`
  and `q != 0` are TRULIC2094 — the raw operand has not passed the alias's
  validation. Numeric widening does not bypass this boundary: an Integer alias
  compared with a raw Decimal or Rational requires the same explicit unwrap. Spell the intent: `email.Value == someString`, or widen first
  (`let raw: String = email`).
- **The element of a container is judged too** (#1151). The element type of a
  `List`, the payload type of an `Option`, and the key and value types of a
  `Map`, and both payload types of a `Result` meet as two operands do, at any depth: `List<Price> == List<Money>`
  and `Some(p) == Some(m)` are TRULIC2093, and `Option<Price> ==
  Option<Decimal>` is TRULIC2094. Two containers of different kinds have no
  equality, at the top or at any depth, and through an alias over either:
  `xs == o` over a `List<Integer>` and an `Option<Integer>` is TRULIC2116, and
  so is `Result<List<Integer>, String> == Result<Option<Integer>, String>`
  (#1440); a constant builder of another kind counts too (`xs == Some(1)`),
  and so does a literal of another type inside one (`xs == ["x"]`). A row's
  expected value is judged the same way: `() == Some(1)` in a `List<Integer>`
  function is TRULIC2116. Two
  `Result` payloads of built-in types with no equality are TRULIC2116 in either
  arm: `List<Result<Integer, String>> == List<Result<String, String>>` (#1455).
  An alias over a container compared with a
  non-alias container of the same kind reports an element-level clash first.
  Otherwise it is TRULIC2094 naming the other operand's type: that
  operand has not passed the alias's own validation, even when its elements
  widen along the same alias chain. For `type Users: List<UserId>`, `List<OrderId>` gives
  TRULIC2093 for the sibling elements, and `List<Integer>` gives
  element-level TRULIC2094. The true base `List<UserId>` gives outer
  TRULIC2094, as does `List<SubUserId>` where `type SubUserId: UserId`.
  Explicitly unwrap the outer alias to compare the containers.
  A list literal, `List.Repeat(…)` and `Some(…)` take the type of
  the other operand, so against a declared operand each element they hold
  directly converts to its element type. Only a widening to an alias on the
  element's own chain, such as `Cheap` to `Price`, is legal. Two distinct
  aliases are TRULIC2093: `Some(m) == o` over an `Option<Price>`. A narrowing
  runs the target's check and can throw, so `Some(d) == o` with `d: Decimal`
  and `[p] == cs` over a `List<Cheap>` are TRULIC2094. A widening to the base
  crosses the boundary as `p == d` does, so `[p] == ds` over a `List<Decimal>`
  is TRULIC2094 too. A computed constant takes the element type and is not
  judged: `Some(p) == Some(1.0 + 0.5)` runs. A literal payload over a
  constrained element is judged as the bare literal is (§3.1), on either
  side: `o == Some(0)` over an `Option<Adult>` and `Some(a) == Some(0)` with
  `a: Adult` are TRULIC2094, as `a == 0` is. A declared container
  inside a builder is not converted, so `Some(xs) == o` with
  `xs: List<Price>` and `o: Option<List<Decimal>>` compares `Price` with
  `Decimal` (TRULIC2094). Unwrapped containers of two aliases on one chain
  compare at their common wider element type, recursively through `List`,
  `Option`, and `Map`.

The unwrap spelling is `.Value`: every constrained alias exposes its
validated base value as `Value`.

**Equality only.** Ordering comparisons against the base stay legal and
evaluate in the base domain — `q > 0` on a positive-only `Quantity` is an
ordinary guard, as `q >= 1`, `q < 10`, `q <= 10` are. Literal patterns over
an alias subject in `match` arms and decision-table cells likewise keep
implicit base-domain equality. Only `==`/`!=` demands the explicit unwrap.

**Enforcement scope.** TRULIC2093/2094 cover typed `==`/`!=` operands in every
expression root. A forall row reports TRULIC2094 for a nonliteral alias/base
pair (§6.9.1, §6.10). An operand the compiler cannot type stays silent.

A stored or contextual value lands at its target type element by element.
Equal types, raw or base values, aliases on one chain, a wider number (§4.8)
and the case of a union the element enters (§3.5.3) can land. A narrowing
runs the target alias's checks. Two sibling aliases cannot land at each other,
including inside List, Option, Map keys and values, either Result arm, and
nested containers. This applies to concrete expected values, fields, case
payloads, alias constructors, call arguments, row inputs, `rejects`/`emits`
payloads and function bodies. The rule reads the type arguments of a
user-declared generic as it reads a list's element type: `Box<UserId>` beside
`Box<OrderId>` is a sibling pair, at any depth and at `==` too. A field with a
fixed type takes no part. Apart from siblings, a stored instance of a
user-declared generic lands at another instance of its declaration by the rule
for type arguments (§3.9).

Sibling aliases reach the same fully bound base type, and neither occurs on
the other's alias chain. Aliases over different bases keep the ordinary
mismatch rules.

Where a contextual target types a branch or literal, each result lands
separately at that target. A union that lists both aliases as type cases
accepts each in its own case. The same rule applies inside containers and
at argument slots. A sibling of the target alias is refused at its slot.
The target is written at the merge: a `let` annotation, a parameter, field,
return or argument slot, an annotated container or union literal, or a row's
declared result type. The type an unannotated `let` takes from a later read
is not a target, so a sibling merge or repeated generic evidence typed at it
reports TRULIC2093, as does a merge whose operand a later read types
(`let us = []`). Nor is a type that one field of a construction or variant,
or one argument of a generic union's verify row, infers for another, or that a
fold's seed infers for its step: in
`Pair { A: Pair { A: 1, B: 1 }, B: Pair { A: u, B: o } }` the inner pair
reports TRULIC2093 at `o`, in either field order. A type written at an `add`
or `set` call (an annotated `let`, a parameter or return slot, a fixed field)
is the added item's target whenever the receiver's type equals it, whatever the
receiver is, and whenever the receiver of an `add` is a list written there. Without a written slot, the receiver is a target only when its
type is declared: a parameter, an annotated `let`, a function's return (called
as `F(x)` or `x.F()`), a field declared at a fixed type or read off a declared
value, or what an element-keeping or element-taking call (`filter`, `drop`,
`take`, `sort`, `add`, `set`, `reduce`, `get`, `max`), an unannotated `let`, a
`match` binder, a callback or a fold takes from one. Any other receiver is
typed by its own items and is no target: a literal or a chain on one, a `?:`
or `match` join, a `map` result, `List.Repeat`, an accumulator its seed infers,
a callback's element or a binder of such a value, or a field of an unannotated
construction. So, unread or read later,
`[Pair { A: 1, B: 1 }].filter(p => true).add(Pair { A: u, B: o })` and
`[1].fold([Pair { A: 1, B: 1 }], (acc, x) => acc.add(Pair { A: u, B: o }))`
report TRULIC2093 at `o`; under `let x: List<Pair<Integer>> = …`, or over a
parameter `ps: List<Pair<Integer>>` as `ps.filter(p => true).add(…)`, each
leaf lands.

Without a contextual target, an inference merge of sibling results has no
common type and reports TRULIC2093 at the branch or element expression.
This includes branches, inferred literal elements and bindings, repeated
generic evidence and fold results. Generic evidence is the type of each
argument at a type parameter: a field of a construction or variant, or an
argument of a generic union's verify row. After a row pins its instance, each
later row argument is typed at its instantiated slot, and a builder or a branch
there lands part by part and is no evidence. Each argument that holds a sibling
of an earlier, different evidence type reports TRULIC2093 once for each type
parameter and sibling pair. Any other argument is evidence in every argument
order. A type parameter with no sibling pair keeps its instance, so a value of
another type is still refused at its slot. Widen each source with a
base-annotated `let` before the merge; scalar aliases can also use `.Value`.

Where no slot types a list, `?:`, `match` or open map literal, a
construction refused for a sibling pair that is one of its results, or sits in
a list, `Some` or open map literal that is one, still takes part in the join at
the instance its own fields agree on. Its parameter with the sibling pair
matches any type there, at any depth of list, `Some` or map, and no result
gives another a slot. A
`[]` or `None` result, or one whose type is still open (`[[]]`), takes no type
from refused syntax: it lands at the other results' type only where they all
agree on one, and reports nothing of its own there, read or unread, and has
none where they do not, as in the control. So the merge
reports the join refusal that it reports with the later sibling replaced by the
earlier one, beside the TRULIC2093. A list, `Some` or branch result whose own
join is refused, such as a list of two refused constructions that disagree,
gives the outer join no type, as in the control: the other results type it, at
any depth, and the inner join keeps its own refusal. A read of the
`let` gives the merge its type, so a read merge has no join, also where its
results hold the refused construction in a list or `Some` and where the merge
sits in a list or `Some` that is the `let`'s value: its results are judged as
they stand, and no construction takes part at its agreeing instance. A join
refusal of
such a merge (TRULIC2121, TRULIC2157, or a branch refusal "The branches of this
…" coded TRULIC2146, TRULIC2147 or TRULIC2115) does not cause a refusal of a
value whose type and slot are both known, and is not caused by one, anywhere in
the same statement, so both report. Each result of a refused merge is judged
as it stands alone: an error of any kind in another result does not hide a
refusal in this one. A result that is a `?:` or `match` whose own
results disagree is that many results; a construction among them that is
refused for a sibling pair is judged at its agreeing instance. For example, with `shape Quad<K, V> { A: K, B: K, C: V, D: V }`,
`o: OrderId` and `f: FloorId`,
`let q = [Quad { A: o, B: o, C: 1, D: 2 }, Quad { A: o, B: o, C: "x", D: f }]`
reports TRULIC2121 at the list and TRULIC2115 at `f`. An unannotated `let`
whose value holds such a construction at any depth outside a map, in a list, a
`Some`, a branch or another construction, and that no slot reads, has no type,
as a `let` over the bare construction has:
`let q = [Quad { A: o, B: u, C: r, D: r }]; let z = [q, [Quad { A: o, B: o, C: f, D: f }]]`
reports the TRULIC2093 alone, and so does a `let` over its name. Its holder
is still known, so a member that the list, `Some`, construction or branch
of them does not declare, such as `m.Nope` after
`let m = [[Quad { A: o, B: u, C: r, D: r }]]`, is refused as on any value,
while one it declares, such as `m.Length`, reports nothing more. A map keeps
the type its parts have alone for a later use, so a `let` over a map that
holds one, or over a list, branch or map of such maps, keeps that type, and
`m.Nope` after `let m = Map { "a": [Quad { A: o, B: u, C: r, D: r }] }` is
refused as on any value. A `let` that
a slot reads, directly or through a `let` over its name, holds the instance
its value gives, where there is one, and a
refused construction that `add` adds to the value does not take that type
away: with `Gl(q: List<Quad<OrderId, RoomId>>)`,
`let q = [Quad { A: o, B: o, C: 1, D: 1 }].add(Quad { A: o, B: u, C: "a", D: "b" }); return Gl(q)`
reports TRULIC2146 for the `List<Quad<OrderId, Integer>>` at `q` beside the
diagnostics of the added construction.

An unread merge reports its control's output beside the TRULIC2093 also for
a `?:` or `match` with an empty result beside results that are all
refused, disagree, and are held in lists or `Some`s, and for a merge, with or
without such an empty result, held in one of these: a map value, alone or
beside another entry; a field of a generic shape or of a brace variant,
declared at `T`, or at a list, `Option` or map of `T` with results of that
container, bare or in a list, a
`Some`, a map or another construction, alone, or beside a bare refused
construction or an unrefused one held the same way, in either order; an element
of a list, a `Some` payload, or an element of a list of `Some`s, beside an
empty result; and a field of a construction in a list, a map or a `Some`.
With `R` for `Quad { A: o, B: u, C: r, D: r }` and `RF` for
`Quad { A: o, B: u, C: f, D: f }`, `Map { "a": b ? R : RF }`
reports TRULIC2157 at the conditional, `W { X: b ? R : RF }` and
`W { X: [match n { 1 => [R], 2 => [RF], _ => [] }] }` report TRULIC2157 at
`W`, `W2 { X: R, Y: b ? R : RF }` reports TRULIC2147 at each
`f`, `Opt2.Has { V: b ? R : RF }` reports TRULIC2157 at
`Opt2.Has`, `U2.Two { X: b ? R : RF, Y: OK }` over
`union U2<T> { Two(X: T, Y: T), None2 }`, with `OK` for
`Quad { A: o, B: o, C: r, D: r }`, reports TRULIC2147 at each `f`, and `match n { 1 => [b ? R : RF], _ => [] }` reports
TRULIC2157 at the conditional beside the TRULIC2121 at `[]`, as their controls do.
A slot that reads such a map in a list, a `Some` or a `match` result, or reads
it twice at one type, reports what its control reports:
`let m = [Map { "a": [R], "b": [RF] }]; return Gl(m)` reports TRULIC2157 at
the map.

**Known limits (#1473).** A value whose parts have no common type records no
partial type, so the member check of a later use is skipped. With `OK` for
`Quad { A: o, B: o, C: r, D: r }`, `m.Nope` after `let m = [R, OK]` reports
nothing, where its control reports TRULIC2123; the same holds for
`Map { "a": R }`, `[Some(R), Some(OK)]`, `b ? R : OK`,
`[[R], [OK]]` and `Map { "a": [R], "b": [OK] }`, and for a refused
construction alone, `let m = R; return m.Nope`, and for a member read off a
refused construction anywhere in a field beside an unread merge, also at a
written type, in a list, a `Some`, a map, a construction or a branch: with
`shape WN<T> { X: T, N: List<Quad<OrderId, RoomId>> }`,
`WN { X: b ? R : RF, N: [R.Nope] }` and
`WN { X: b ? R : RF, N: b ? [R.Nope] : [] }`
report the TRULIC2093s alone. A `let` over a list of one
refused construction, such as `[R]`, records `List<Quad>` and its member
check runs. A map whose values the control refuses is read as its control
only by one slot that reads its own `let`: through another `let`,
`let m = Map { "a": [R], "b": [RF] }; let c = m; return G(c)` also reports a
TRULIC2147 for a `Map<String, List<Quad>>` at `c`, and at two slots of
different types, `G(m) + Gml(m)` also reports one at the first. A `Some` of
a merge whose results include an empty one, beside `None`, in a `let` that
the root names elsewhere, as in
`let q = match n { 1 => Some(match n { 1 => [R], 2 => [RF], _ => [] }), _ => None }; let z = q`,
does not report the control's TRULIC2157 at that `None`. Where an earlier
field pins the instance, the TRULIC2147 at a list or `Some` result names the
construction's partial instance: in
`W2 { X: R, Y: match n { 1 => [R], 2 => [RF], _ => [] } }` it names
`List<Quad>` at both results, where the control names
`List<Quad<OrderId, RoomId>>` and `List<Quad<OrderId, FloorId>>`.

A field that holds a refused construction in a list, a `Some`, a map or a
construction has no type here, so it pins nothing: beside such a field, as in
`W2 { X: [b ? R : RF], Y: [R] }` or
`W2 { X: [R], Y: b ? [R] : [RF] }`, the TRULIC2093s stand alone,
where the control reports TRULIC2147 at each `f`. With
`shape WL<T> { X: T, L: List<T> }` and `shape WM<T> { X: T, M: Map<String, T> }`,
the same holds for a list or map that holds the merge after a field that pins
the instance, `WL { X: R, L: [b ? R : RF] }`, and for a map of
refused constructions there, `WM { X: R, M: Map { "a": R, "b": RF } }`; and
such a list or map before it, `WL { L: [b ? R : RF], X: R }`,
does not report the control's TRULIC2157 at `WL`, nor does a field at a list,
`Option` or map of `T` that holds a merge of such values in that container,
alone or first, as `WL { L: [b ? [R] : [RF]], X: [OK] }`. A
field at a list, `Option` or map of `T` that is a branch of values outside
that container joins as before and gives the TRULIC2093s alone, where the
control reports TRULIC2147 at each result. Each result counts by its type,
so a `let` name, a method result or a member read of that container counts
as one: with `let a = [OK]`, `WL { L: b ? a : [RF], X: OK }`
reports the control's TRULIC2157 at `WL`, and a result of another type, as in
`WL { L: b ? (b ? R : R) : [RF], X: OK }`, makes
the field one of these: `WL { L: b ? R : RF, X: OK }`,
`WL { X: OK, L: b ? R : RF }`, and a brace variant's such field
in either order, as `U3.Three { X: OK, L: b ? R : RF }` over
`union U3<T> { Three(X: T, L: List<T>), None3 }`. A brace variant around a
merge, as a field before the one that pins the instance, reports TRULIC2157
at the merge ("the branches of this `? :` conditional share no type"), where the control
reports it at the construction:
`WU { U: U5.Five { L: b ? [R] : [RF] }, X: OK }` over
`shape WU<T> { X: T, U: U5<T> }` and `union U5<T> { Five(L: List<T>), None5 }`.
That `WU` declaration also reports TRULIC2052 at `U` on its own, since no
boundary parser is generated for a field at `U5<T>`; the limit is the
TRULIC2157.
A merge whose results are generic constructions around refused ones, as
`b ? W { X: R } : W { X: RF }`, `[W { X: R }, W { X: RF }]` or
`Map { "a": W { X: R }, "b": W { X: RF } }`, reports the TRULIC2093s alone,
where the control reports TRULIC2146, TRULIC2121 or TRULIC2157. A refused
merge that is both in a construction's field and in another merge's result
joins as it did before: the TRULIC2093s stand alone, or beside TRULIC2157 at
an empty result with no slot, where the control reports TRULIC2157 at the
construction. So `W { X: b ? [b ? R : RF] : [] }`
reports TRULIC2157 at `[]`, and
`match n { 1 => [W { X: b ? R : RF }], _ => [] }`,
`b ? Some(W { X: b ? R : RF }) : None` and
`match n { 1 => W { X: b ? R : RF }, _ => W { X: R } }` report
the TRULIC2093s alone. So does a field around a merge whose result is a merge,
a list of two disagreeing refused constructions or a map of them:
`W { X: b ? (b ? [R] : [RF]) : [] }` reports
TRULIC2157 at `[]` alone, and `W { X: [R, RF] }` and
`W { X: b ? Map { "a": R, "b": RF } : Map { } }` report the
TRULIC2093s alone. A construction with such a field, or with any field that
has no type for a sibling refusal in it, or a type that leaves a parameter
open, as `b ? [R] : []`, joins as before also beside a field
whose join its control refuses, where the control reports TRULIC2157 at the
construction or TRULIC2121 at the list: with `IL` for
`b ? [R] : [RF]` and `NL` for
`b ? [b ? R : RF] : []`, `W2 { X: NL, Y: IL }`
reports TRULIC2157 at `[]`, `W2 { X: IL, Y: NL }` and
`W2 { X: IL, Y: b ? [R, RF] : [] }` report the TRULIC2093s
alone, and `W2 { X: b ? [R, RF] : [], Y: IL }` reports
TRULIC2157 at `[]`. Other merges in the statement still give their control's
output: `Map { "a": b ? R : RF, "b": b ? W { X: b ? R : RF } : W { X: R } }`
reports the control's TRULIC2157 at the first conditional and misses the one at the
nested merge's `W`. A member read
straight off a merge, or off a construction or a map that holds one in a field
or an entry, bare or in a list, a `Some`, a map or another construction, takes
the merge, and its results and what they hold, as read, and so does one off a
map of refused constructions held there: `W { X: b ? R : RF }.X` and
`W { X: Map { "a": R, "b": RF } }.X` report nothing where the control reports
TRULIC2123 at `X`, `W { X: b ? R : RF }.X.C` reports it at `C`,
and `W2 { X: R, Y: b ? R : RF }.X.C` reports TRULIC2123 at `C`,
where the control reports TRULIC2147 at each `f`. Such a read also misses
the refusal of an empty result: `(match n { 1 => [R], 2 => [RF], _ => [] }).Length`
reports the TRULIC2146 alone, where the control also reports TRULIC2157 at
`[]`. A map's own type also stands where a callback over it reads its parts:
`Map { "a": b ? R : RF }.filter(kv => true)` reports TRULIC2157
at the conditional and misses the control's TRULIC2157 at `kv`, and so does a list
callback over a merge of lists that holds a refused merge beside an empty
result: `(NL).map(x => 1)` and `[NL].map(x => 1)` report the control's
TRULIC2157 at the inner conditional and at `[]`, and miss its TRULIC2157 at `x`. A holder in a list,
in a callback or at a method's receiver is not read straight off and reports
what its control reports: `[W { X: b ? R : RF }].Length` reports
TRULIC2157 at `W`.

A construction is under a reader's pin when it is refused for a sibling pair,
a later read types its unannotated `let`, and the construction is the `let`'s
value or is reached from it through fields of generic constructions and
results of lists, `?:`, `match` and open map literals. Its peers are
the other fields and results along that path, each with the type it has where
no `let` is pinned yet. The other results of a list, `?:`, `match` or
open map literal give a slot only when all of them that have such a type have
the same one; if none has one or they differ, they give none, so their order
never matters. No field of such a construction is refused at a slot that only
the read gives. Each field whose type parameters agree is judged at the slot
that a peer's own type gives, whatever the read gives, and otherwise at the
instance that the construction's own fields agree on. Other holders, such as a
call-form variant of a generic union, are not covered: a construction under
them can still be refused at the reader's slot.

A generic construction whose evidence at a type parameter is an unannotated
`let`, as a field or as an element, `Some` payload or result that a field
holds, is judged as if the type a read gives that `let` were written on it,
where that type makes the construction a sibling refusal: when the read comes
before the construction, and when the other evidence is also a `let` that a
read types. A `let` that gives the construction no evidence at a type
parameter with a sibling pair, such as one read only in a call argument, is
not typed this way. So with
`Gu(e: List<UserId>)`,
`let e = []; let x = Gu(e); let q = Quad { A: [o], B: e, C: 1, D: "s" }`
reports what it reports with `let e: List<UserId> = []`: the TRULIC2093 at
`e`, naming `OrderId` and `UserId` in that order, beside the TRULIC2115 at
`"s"`, and a later read of `q` is judged as above. The `let`'s own value is the
exception: it keeps the diagnostics it has with no type written, so
`let e = [o, u]` there reports TRULIC2093 at `u`, where `let e: List<UserId> = [o, u]` reports TRULIC2147 at
`o`. A read whose type forms no sibling pair with a slot the construction's
peers give types nothing this way. A construction that infers its instance
only once a read has pinned an unannotated `let` it holds is judged in the
same way, also where it has no sibling pair, so a read of its own `let` does
not give it the reader's instance first: with `Gu(e: List<UserId>)`,
`let e = []; let x = Gu(e); let q = W { X: e }` read as a
`W<List<OrderId>>` reports the TRULIC2146 at that read that
`let e: List<UserId> = []` reports, not a TRULIC2147 at `e`. Where the
construction holds the `let` before the read, the construction types it and
the read is refused.

A join of an alias with its base or a raw value widens to the base. A later
landing of that base value into any alias validates it and runs the target's
checks. For example, `UserId(c ? o : 2)` is legal when
`o: OrderId` and both aliases have base `Integer`: the branch produces an
`Integer`, then `UserId` validates it. Only a join of two different sibling
aliases is refused by the sibling rule. Equal types and aliases on one chain
keep their widening rules.

Each refused sibling pair has one diagnostic owner. Joins, a row's own comparison and
direct function arguments report TRULIC2093. Slots and separately typed builder
elements report TRULIC2147. A child refusal blocks the enclosing conversion
without another diagnostic. Ordinary alias/base equality keeps TRULIC2094.
These rules do not define the field comparison emitted by an `is { … }` row.

If an alias check refuses a concrete expected value, the verification row
compares the raw written value instead of treating the refusal as an execution
failure. This applies through the expected value's alias chains and to
alias-typed fields in a construct expectation, so a false claim reports
`Failed` with both raw values.

## 3.4 Standard Library and Boundary Types

The standard library ships as ordinary `.trulic` modules under the `Standard.` namespace (§10), imported explicitly. It is deliberately small: a type or function earns a place in stdlib only when **all** of the following hold.

1. **Cross-domain invariant** — its definition is identical in every domain because a published standard or algorithm *is* the definition.
2. **Error-prone enough** to justify one verified shared implementation rather than a one-line `check` at the call site.
3. **Not a liability** — wrapping the data as a blessed type does not normalize an anti-pattern.
4. **Not a mutable external dataset** — stdlib does not own data that drifts from reality between releases.

Boundary types for common formats — email, URL, percentage, and the like — are **not** stdlib. Their "right" definition varies by domain, so you define them yourself. Trulic is built to make this a one-liner:

```trulic
type Email: String
  check value.contains("@") rejects InvalidEmail("Invalid email format")

type Rate: Decimal
  check value >= 0.0 && value <= 1.0 rejects InvalidRate("Rate must be 0..1")
```

The convention is yours: `Rate` is `0.0..1.0`, but the same concept expressed as a percentage over `0..100` is an equally valid choice for a different domain — which is exactly why neither ships as a fixed stdlib type. See the `examples/` corpus for more boundary-type patterns, and §10 for the modules stdlib does ship.

## 3.5 Unions (Sum Types)

A union is a closed set of mutually exclusive cases. Each case is either
declared inline, as a **variant** with its own payload, or **named by an
existing type**, whose values are the case's values (§3.5.3). One union can
mix both.

- **Syntax**: `union <Name> { Variant1, Variant2(Field: Type), ... }` for
  inline cases, `union <Name>(Type1, Type2, ...)` for type cases, and
  `union <Name>(Type1, ...) { Variant1, ... }` for both.
- **Naming**: Union payload field names are PascalCase (C#-style properties).
  A type case is named by its type as written, less a module qualifier:
  `Card`, `List<Money>`. A union may not take the name of a member of the
  type it emits as (`union Equals { … }`), and a payload field follows the
  rule for a field of a positional record (`TRULIC2169`, §2.3).
- **State machine**: a union may declare a `transitions { … }` block after its inline cases. The whole union value is then the state (§3.6.1).
- **Host Mapping**: a union of inline cases emits as a C# 15 `closed record`
  hierarchy (or `closed class` when governed by a `transitions` block so no
  record copy constructor is synthesized), requiring .NET 11 / C# 15; a union
  with a type case emits as a wrapper (§3.5.3).

```trulic ignore
union PaymentMethod {
  Cash
  Card(Info: CardInfo)
}

union Payment(Card, Invoice)

union Tender(Card, Invoice) {
  Cash(Amount: Money)
}
```

### 3.5.1 Variant Construction and Patterns (ADR-0013)

How a variant is constructed follows from its payload **arity**:

- **Zero or one payload field → positional** (`Pending`, `InvalidZipCode("…")`).
  Nothing can be misordered, so naming would be ceremony.
- **Two or more payload fields → named-record required**
  (`TooManyItems { Count: n, Max: 10 }`). Positional construction is the error
  `TRULIC2067` — two same-typed fields could otherwise be silently swapped. Its
  message names the case and its fields in prose. Where a record literal in the
  place of the call or positional pattern builds the same case of the same
  instance, the diagnostic's help writes that literal, keeping the call's
  qualifier: for `Pair(1, 2)` it writes `Pair { X: 1, Y: 2 }`, and for
  `L.Fig.Rect(n, n)` it writes `L.Fig.Rect { W: n, H: n }`. Beside `shape Rect`
  a bare literal is the shape, so for a bare `Rect(n, n)` at a `Fig` slot it
  writes `Fig.Rect { W: n, H: n }`. Elsewhere the message's field names are the guide.
- The same arity rule governs **patterns**: destructuring a multi-field variant in
  `match` names each field, closing the mirror-image swap bug. Each field's
  pattern is read by case, as every pattern is (§4.7.6,
  [ADR-0040](adr/0040-one-pattern-grammar-read-by-case.md)): `{ Count: c }`
  binds, and `{ State: Draft }` matches the case `Draft`. A field the pattern
  does not read is written `Field: _`. A by-name pattern that leaves a field
  out is `TRULIC2070`, and its message names the pattern and that spelling:
  `` Pattern 'Shape.Rect' does not name field 'H'. Write `H: _` to ignore it. ``
  A pattern over a shape, an entity or a type case reads only the fields it
  names.

**A bare variant takes its union from the slot it fills.** A variant written
without its union (`Pending`, `InvalidZipCode("…")`,
`TooManyItems { Count: n, Max: 10 }`) is a value wherever the position gives
one union. The positions are the slots `TRULIC2099` reads (§4.7.6): a
`return`, an annotated `let`, a field, a parameter, a variant payload, a
transition `with` update, a verify input, an `example` field, a field of a
block's `init { … }` record, and a value that flows to one of them through `match` or `?:`,
or as an element of a `List<T>` or a `Some(x)`. An intrinsic's
argument is a slot where §3.12 gives its type (a list's element in `contains`),
and a `fold` seed fills the position the fold's result fills. Two more positions
take the union of the other side: an operand of `==` or `!=` whose other
operand's declared type is a union, and the expected side of a verify row
(`== value`, `is { Field: value }`, a `rejects` payload). A `forall`
row reads the same slots in the scope its `forall` binds. The
compiler writes the union in, so `return Nothing` in a function that returns
`Holder` is `return Holder.Nothing`. With no slot, the one visible union that
declares the name gives it ([§3.15.4](#3154-a-bare-variant-with-no-slot)).

```trulic emit
module Docs.BareVariant

union Holder {
  Holds(Slot: Integer)
  Nothing
}

pure Clear(h: Holder): Holder
{
  return match h {
    Holds(_) => Nothing
    _ => h
  }

  verify "a holding value is cleared" {
    (Holder.Holds(3)) == Nothing
    (Nothing) == Nothing
  }
}

pure IsEmpty(h: Holder): Boolean
{
  return h == Nothing

  verify "only Nothing is empty" {
    (Nothing) == true
    (Holds(3)) == false
  }
}
```

A name bound at the position (a parameter, a `let`, a lambda parameter, an arm
binding, a `forall` binding, or a subject member in an `is { … }` predicate) is
that value, and in a call, a function or a transition entry of the same name
is that function or entry. A slot whose union does not declare the variant refuses it
with `TRULIC2099`, as it refuses the qualified spelling. A position that gives
no single union refuses it with `TRULIC2133` (error, non-overridable): an
un-annotated `let`, a lambda body, an `Integer` position, a comparison with no
union-typed operand, or a slot whose type is undetermined. The message names the
unions that declare the variant; write the union qualifier.

A shape of the same name leaves the slot's case in place. Beside
`shape Rect`, the call `Rect(n, n)` at a `Fig` slot is the inline case
`Fig.Rect`, so the only error is `TRULIC2067`, for its two payload fields:

```trulic fails TRULIC2067
module Docs.SlotCasePositional

shape Rect { W: Integer, H: Integer }
union Fig { Rect(W: Integer, H: Integer), Dot }

pure Square(n: Integer): Fig
{
  // error TRULIC2067: Variant 'Fig.Rect' has 2 payload fields
  return Rect(n, n)

  verify "a square" {
    (1) == Fig.Rect { W: 1, H: 1 }
  }
}
```

The bare record `Rect { … }` builds the shape, so write the case under its
union:

```trulic emit
module Docs.SlotCaseNamed

shape Rect { W: Integer, H: Integer }
union Fig { Rect(W: Integer, H: Integer), Dot }

pure Square(n: Integer): Fig
{
  return Fig.Rect { W: n, H: n }

  verify "a square" {
    (1) == Fig.Rect { W: 1, H: 1 }
  }
}
```

A call to a type's constructor gives a value of that type, which fills the
type case of it: `Instant("…")` at a slot whose union lists `Instant` builds
that case (§3.5.3).

The named record form is legal at any arity, and construction
(`{ Field: value }`), immutable update (`with { Field: value }`), and verification
expectations (`is { Field: expectation }`, §6.3.1) share one
fields-bind-by-colon surface. Reject sites (`reject E.Kind { … }`) carry the most
ceremony deliberately: that payload feeds structured error data and generated
docs, where field names are the point.

**A construction is total; an expectation is not.** A construction and a `with`
update build a value, so every declared field must end up set: a named record
that omits one is `TRULIC2070`, because the emitted code fills the payload by
declared field order and a gap would misalign it. An EXPECTATION builds nothing.
It states which fields must match, so it names the ones it compares and says
nothing about the rest — the rule a `rejects` payload (§6.1.3) and an `emits`
event (§7.5) both follow. A PATTERN over a variant builds nothing either, but it is
not partial: it names each field, and writes `Field: _` for a field it does not
read (`TRULIC2070` names the pattern and that spelling), so adding a field to the
variant flags every by-name pattern over it. What being partial does NOT license, on either
surface: a plain field the variant does not declare is `TRULIC2070`, in the same
words, and a field named twice is `TRULIC2036`, as in every list of field names
(§5.6), because the run pairs each written field with one declared field — a
condition it cannot pair would be dropped in silence while the row still
reported a verdict. A path through a field (`Info.Code: 7`), a comparison
(`Code: > 7`) or a nested block in those braces is an `is { … }` item, which the
row checks on the case it holds (§6.1.3).

**A type and a function or an entry of one name.** A `type`, `shape`,
`entity`, `union`, `error` or `enum` may share its name with a function or a
transition entry of its module: types and callables are two namespaces. A name
written as a type, a case, an example, a record, a pattern or a rejection
(`X.Spare`, `X.One`, `X.B(1)`, `X { N: 1 }`, `X x =>`) is the type. A call
`X(a)` is the function, so beside `pure X` an alias `X` is reached by
assignment or annotation (`let v: X = a`), not by its call form. A transition
row's head is its entry. A transition named after a union is `TRULIC2003`,
because that name heads the union's facts (§3.6.1).

No name the generated code uses for one declaration restricts the name of
another: only the own-name table of "Names the host type holds" (§2.3) does.
These compile: an `error Parse` that an alias's check names, an
`enum Format`, an `error Value` among the owners of a `rejects` clause, an
enum named like a shape's field or example and read in that shape's
example, a `shape Card` that the case `Card(C: Card)` holds, and a
`shape Unexpected` that a case of an error holds where an `extern` adds
`Unexpected` to that error. What a name means in Trulic does not change: in
a check of a shape or an entity, a head that names a field of that record is
the field ("Qualified names"), so `rejects Kind.Bad` beside a field `Kind`
reads the field and is `TRULIC2123`. A transition rejects with that value
where its type is a declared error.

### 3.5.2 Enums (Closed Constant Sets)

An `enum` is a closed set of named constants. It is the union whose variants
carry nothing, given its own keyword so that the host mapping can be a real
host `enum` (a C# `enum` here) rather than a hierarchy of payload-less classes
(#353). A `match` over an enum is exhaustive exactly as a `match` over a union
is. A member value is written `Channel.Web`; the bare spelling `Web` is a
`match` pattern, and a value where the slot it fills is typed `Channel`
(a `return`, a field, an argument), as a bare union variant is.

```trulic ignore
/// Where an order was placed.
enum Channel {
  Web
  Store = 5
  Phone as "call_center"
}
```

- **Syntax**: `enum <Name> { Member [= <integer>] [as "<alias>"] ... }`, one
  member per line, each with an optional `///` doc comment.
- **Discriminant** (`= <integer>`): the host value of the member, a
  non-negative integer no larger than `2147483647` (a C# `int`). Numbering
  follows the host: the first member is `0` unless written, and every later
  member is the previous member's value plus one. Writing a value that another
  member already holds, written or implied, is `TRULIC2135`; a value above the
  bound, written or implied by the previous member plus one, is `TRULIC2137`.
- **Alias** (`as "<alias>"`): the wire string for the member. The boundary
  accepts it, `.Text` renders it, and the generated documentation lists it
  under "Wire string". A member without an alias uses its own name. An alias
  that collides with another member's name or alias, or is empty, is
  `TRULIC2136`; a member declared twice is `TRULIC2134`.
- **No payload.** A member followed by `(` is `TRULIC1011`: a case that carries
  data is a union variant, so the fix is to declare a `union`. A member is a
  constant, so applying it as a call or a record, `Channel.Web()` or
  `Channel.Web {}`, is `TRULIC2138`; the value is written `Channel.Web`.
- **Not self-named.** A member with the enum's own name is `TRULIC2061`, as a
  union variant named after its union is, and a union that lists itself as a
  type case (`union Loop(Item, Loop)`).
- **No `Variants` holder.** A member written through one, `Channel.Variants.Web`,
  is `TRULIC2002`; write `Channel.Web`. A member may be named `Variants`: it is
  then a value, and `Channel.Variants.Web` reads a member `Web` of that value,
  which it does not carry (`TRULIC2123`).
- **Not orderable.** `<` and `>` over enum values are refused as they are over
  unions; compare with `==` or `match`.
- **Not a transition subject.** A `transitions on Field` block (§3.6.1) still
  keys on a union-typed status field.

**Host mapping and the boundary.** Each enum compiles to a C# `enum` of the
same name whose members carry the declared discriminants. A static companion
`<Name>Boundary` supplies text conversions even for a private enum. For an
enum at the [host boundary](#2-file-structure--modules), it also supplies
`Parse`, `ParseInput` and `ParseAt`. The parser accepts a
JSON string holding the member name or its alias, or a JSON integer holding a
declared discriminant, and nothing else: an unrecognised string or integer is
the structural parse code `UnknownEnumValue`, whose `Meta.availableValues`
lists every accepted name and alias; a value of any other JSON kind is
`InvalidFormat`. Inside Trulic, `value.Text` renders the alias where one is
declared and the member name otherwise. A [typed .NET call](#46-typed-net-calls) throws
`ArgumentOutOfRangeException` for an undeclared discriminant. This includes
`default(T)` unless the enum declares zero.


### 3.5.3 Cases Named by a Type

A union can list existing types as its cases (#1241, D8). Any type can be
a case: a shape, an entity, an alias, a trait, another union, an enum, a
built-in and a container such as `List<Money>`. The value a type case
holds is a value of that type, so nothing is wrapped by hand.

**A value of a case type fills a slot of the union as it is.** The case
is chosen by the value's type: the case whose type is the value's own type
wins, otherwise the one case the value converts to in one step of the
lattice (§3.15.1): a widening, a walk along an alias chain to its base or
to an alias (however many hops), or a trait. Two steps fill no case, so a
`Count` (`type Count: Integer`) fills an `Integer` case and no `Decimal`
case. A literal's own type is its literal type, so `"a@b"` at
a `Mail` slot below is the `String` case, and an `Email` value is the
`Email` case. `Mail.Email(e)` spells the case explicitly; its argument must
be a value of the case type.

```trulic emit
module Docs.Mail

type Email: String

union Mail(Email, String)

pure Kind(m: Mail): Integer
{
  return match m {
    Email => 1
    String => 2
  }

  verify "a literal is the String case" {
    ("a@b") == 2
  }
}

pure FromEmail(e: Email): Integer
{
  return Kind(e) + Kind(Mail.Email(e)) - 1

  verify "an Email value is the Email case" {
    ("a@b") == 1
  }
}
```

A value that is neither case and converts to two of them leaves nothing to
pick, and the use is **`TRULIC2168`** (error, non-overridable). The message
names both cases; spell the one meant, as `Tally.Count(5)`:

```trulic fails TRULIC2168
module Docs.Tally

type Count: Integer

type Age: Integer

union Tally(Count, Age)

pure F(): Integer
{
  // error TRULIC2168: `5` converts to both `Count` and `Age`
  let t: Tally = 5
  return 1

  verify "one" {
    () == 1
  }
}
```

A value converts one step only. A `Card` fills a `Payment` slot, and does
not fill the slot of a union `All(Payment, Coupon)` unless `All` also lists
`Card`. A stored `List`, `Option`, `Map` or `Result` of a case fills the
same container of the union element by element (§3.6): each element enters
the case of its own type, or the case it reaches down its alias chain, so a
`List<Card>` fills a `List<Payment>`. An element enters a case by no other
step, so a stored `List<Integer>` does not fill a `List<Tally>` above, and an
element that enters no case, such as a `String` at a `Tally`, is
**`TRULIC2147`** at the value. The message names why: the element converts to
two cases, reaches its case by another step, or meets an alias over the union.
The scalar payload of a stored `Option` converts as a whole value does
(§3.15.1), so with `union Amount(Decimal, String)` an `Option<Integer>` fills an
`Option<Amount>` as the `Decimal` case. A written `Some(c)` checks `c` as a
bare value at the union slot, including under checked aliases over the
`Option`. If the union refuses `c`, the diagnostic points at `c`. A value that enters a case through an
alias with a check, as an `Integer` enters `Qty` in `union Pick(Qty, String)`,
is a landing of that alias (§3.3): it rejects on a clause that carries the
check's rejection, and otherwise owes the proof (**`TRULIC3020`**), as a whole
value and as an option's payload. A stored container of a case and one of its
union compare the same way, in either order: `cards == payments` compares each `Card` as the `Card` case.
An equality converts neither operand, so an option's payload compares only
as an element does: `Option<Integer> == Option<Amount>` is **`TRULIC2147`**,
as `Integer == Amount` is. A stored `List`, `Map` or `Option` of a shape
and one of its trait are also **`TRULIC2147`**, at the trait container in
either operand order. The same holds for two stored `Result` values whose
arms hold the pair, inside or around those containers, where each other
part compares from the shape's operand toward the trait's, as a `Card` arm
does toward a `Choice` arm over `union Choice(Card, String)`.
`Option<Result<Totalled, String>> == Option<Result<Bill, String>>` is
refused at the left operand. Outside a container a union and a value of one of its cases (`payment == card`,
`card == payment`) are **`TRULIC2147`** in either order, as two declarations are:
compare the union with `Payment.Card(card)`. A slot whose type is an alias
over such a union, `type Pick: Payment`, is a slot of the alias: it takes
a `Payment`, which the alias then checks, so `Payment.Card(card)` fills it
and `card` alone is **`TRULIC2147`**.

An executable function verify row gives its whole expected value the
function's result slot. If `Make` returns `Payment`, `() == Card { … }`
uses the same case conversion as `return card`.
The row compares the resulting union values, including their case and payload.

```trulic emit
module Docs.CaseList

type UserId: Integer

union Choice(UserId, Integer)

pure Kind(c: Choice): Integer
{
  return match c {
    UserId => 1
    Integer => 2
  }

  verify "each case" {
    (UserId(2)) == 1
    (2) == 2
  }
}

pure Kinds(ids: List<UserId>): Integer
{
  let choices: List<Choice> = ids
  return choices.fold(0, (acc, c) => acc + Kind(c))

  verify "each element enters the UserId case" {
    ([2, 3]) == 2
  }
}
```

**A `match` names a type case as it names every case** (§4.7.6): `Card c`
binds the value, `Card` matches it, and `Card { Number: n }` destructures
it through the case type's fields, also when spelled through its union
(`Payment.Card { Number: n }`). A type case holds one value and no payload
of its own, so it has no positional pattern: `Card(c)` and
`Card(Card { … })` are **`TRULIC2096`** wherever the pattern stands, an
unreachable arm included, and the message names `Card c`, `Card { … }` and
`Card c when …`. A case written with type arguments has none either:
`Pair<Integer> p(i)` over `union Hold(Box, Pair<Integer>)` is the same
error. Analysis reads
`Card(c)` as `Card c`. A construction builds the case from a value of its
type, as above, so `Payment.Card { Number: 5 }` is **`TRULIC2070`**: write
`Card { Number: 5 }` or `Payment.Card(card)`. A case with type arguments is written
with them: `List<Money> xs`. In a generic union, a case over a type
parameter is filled and matched at the instantiation the slot or subject
has: with `union Loaded<T>(List<T>, Card)`, `[n, n]` at a `Loaded<Integer>`
slot is the `List<T>` case, and over a `Loaded<Integer>` the arm
`List<Integer> xs` matches it, as `Map<String, T>`, `Option<T>` and
`List<List<T>>` cases are spelled for their instantiation. An arm spelled
for another instantiation, `List<String> xs` there, names no case of the
subject and is **`TRULIC2100`**. An arm matches by the type of the value
the union holds, which the declaration rules below keep from fitting two
cases: with `union Pay(Totalled, Invoice)`, a card held by the `Totalled`
case matches `Totalled t`. Exhaustiveness,
reachability and the redundant-arm rule read a type case, a container case
among them, as they read a variant, so a match over every case needs no
`_`, and a second arm for one case is **`TRULIC2086`**:

```trulic emit
module Docs.Tender

shape Card {
  Number: Integer
}

shape Invoice {
  Total: Integer
}

union Tender(Card, Invoice) {
  Cash(Amount: Integer)
}

pure Amount(t: Tender): Integer
{
  return match t {
    Card c => c.Number
    Invoice { Total: total } => total
    Cash(amount) => amount
  }

  verify "each case" {
    (Card { Number: 3 }) == 3
    (Invoice { Total: 40 }) == 40
    (Cash(5)) == 5
  }
}
```

**The declaration refuses cases it could not tell apart.** Two cases that
one value could fill alike are **`TRULIC2166`** (error, non-overridable) at
the second: a type listed twice, an inline case named like a type case, two
cases that an instantiation of the union's type parameters could make one
type (`union Pair<T>(List<T>, List<Integer>)`, and
`union Held<T>(Map<String, T>, Map<String, Integer>)`, whose keys agree;
`Map<String, T>` beside `Map<Integer, T>` is legal, and so is
`union Held<T>(Map<T, T>, Map<Integer, String>)`, since a parameter written
twice stands for one type, while `Map<T, T>` beside `Map<Integer, Integer>` is
refused; no parameter stands for a type that contains it, so
`union Knot<T, U>(Map<T, List<T>>, Map<List<U>, U>)` is legal), and two cases one of which
is a subtype of the other. The subtypes are a shape or an entity beside a
trait it declares (`union Pay(Card, Totalled)` with
`shape Card : Totalled`, in either order, and `Box<Integer>` beside
`Totalled` with `shape Box<T> : Totalled`), and two traits that one shape
or entity declares both of. The shapes read are those of every module
compiled together: one in the union's module or in a module it imports is
reported at the union, and one in any other module, which the union cannot
see, at that shape, at the second of the two traits it declares, naming the
union. A trait beside a type that does not declare it is legal,
`union Pay(Totalled, Invoice)`, and so are two traits no shape declares
both of. A trait declares no other trait, an alias over a shape is a type of
its own that declares nothing, and a container is invariant on the host, so
`union Hand(List<Card>, List<Totalled>)` is legal. A host type that
implements both traits' interfaces outside Trulic is held as whichever case
filled it and matched as the first of the two cases listed. An alias beside its base
is no overlap, since every value has its own type and that case wins:
`union Mail(Email, String)` is legal. A bare type parameter as a case is
**`TRULIC2167`** (error, non-overridable), because an instantiation could
make it any other case; a container over it, as `List<T>`, is a case:

```trulic fails TRULIC2167
module Docs.Loaded

shape Failure {
  Why: String
}

// error TRULIC2167: `T` is a type parameter of `Loaded`
union Loaded<T>(T, Failure)
```

An inline case may not take the name of a member of the struct the union
emits as (below): `Value`, `Case`, `Equals`, `GetHashCode` and `ToString`,
and, without a payload, `TryGet`, `Parse`, `ParseInput` or `ParseAt`. The
case's factory would sit beside that member, so the declaration is
**`TRULIC2169`** (error, non-overridable) at the case. With a payload the
factory overloads the struct's `TryGet` and parsers, as a plain union's case
overloads its parsers, so the case may take those names. As in any union, a
case may not take `GetType`, `MemberwiseClone` or `ReferenceEquals` (§2.3). The struct implements `CompareTo` explicitly,
so a case may take that name. The case's own record holds the members every
record declares, so a case named `PrintMembers` or `EqualityContract`, or
`Deconstruct` with a payload, is `TRULIC2169` too (§2.3). The union itself may not take the name of a
member its struct declares, nor `Variants`: `Value`, `Case`, `TryGet`,
`Equals`, `GetHashCode`, `ToString`, `Parse`, `ParseInput`, `ParseAt` and
`Variants`. Inside the struct the member would share the type's own name,
so `union Value(Card)` is `TRULIC2169` at the union. A member the struct
inherits from `object`, such as `GetType`, is free: the generated code names
the union from `global::` where that member could hide it. A union that lists no
type emits no such struct, and its inline cases keep those names; the
union's own name follows the table for a union of inline cases (§2.3).

A union with type cases declares a `transitions` block as any union does
(§3.6.1), and a shape's block may govern a field of its type. Each case is
a state, a type case named by its type: an arrow enters it with a value of
that type, and a transition that lists no arrow from it refuses it with
`NotAllowed`. The value may be computed: a parameter or a name a source
binds (`Park(c: Card): Idle => c`), a function's result, bare or through a
module qualifier (`Idle => Build()`, `Idle => Cards.Deal(n)`), or a `?:`
or a `match` whose branches give one
(`Idle => (n > 0 ? Pick(n) : Build())`). The typed value says
which case it enters, so a function's name in a target is not read as a
state's, and such a target carries a payload: it is no plain arrow, and
owes its row (§3.6.1). A target can call a function directly
(`Idle => ToCard(n)`) or inside arithmetic.
A contextual function it calls needs the block's capability, and a fact
holds none (`TRULIC2119`); a capability it reads is a name only where the
block holds it (`TRULIC2002`); and a constant past an `Integer` case it
enters is `TRULIC2142`. A bare head that names a state builds that state,
whatever function of the same name is in scope, local or imported
(`Idle => Held(1)` is `State.Held(1)`): its payload fills the state's
fields, and only the payload's own calls are code. A call through a
module's qualifier, an import's or the module's own name
(`Idle => Lib.Held(1)`), is the function's whatever state its last segment
names: it enters the type case its result fills, and on a union with none
it is `TRULIC2006`. As a block's fact union, each type case is a member of its
group, named by its type and bound to the value it holds (§3.6.1, "Type
cases").

**Branches of two cases join at the union** (§3.15.6): with no slot,
`p ? card : invoice` is a `Payment` when `Payment` is the one
visible union that lists both types as cases.

**Host form and wire form.** A non-generic union with only inline cases
reads and writes its `$type` tag beside the payload fields. For example,
`{"$type":"North"}` has no payload and `{"$type":"Ahead","Steps":3}` has
one field. The host's `JsonSerializer` raises `JsonException` if `Parse`
refuses the tag or payload. A required Trulic field whose declared type is
an inline union refuses JSON `null` with `JsonException`; for a
non-generic inline union, non-null values still delegate to the union's
converter or a registered `JsonConverter<TUnion>`. An `Option` field of
that union still reads absent or `null` as `None`, and host positions
(root values, nullable host DTO properties, and host list elements) keep
their host null rules. An `error` has the same form and the same parsers, with
the `Unexpected` case of an extern (§4.1) as one of its tags, so a value that
holds one round-trips.

When a resolver sets `PolymorphismOptions` for the union, the serializer
raises `InvalidOperationException`. To keep a custom wire form, remove that assignment.
Register a `JsonConverter<TUnion>` in `JsonSerializerOptions.Converters`.

A union with a type case emits as a
`readonly struct` that holds the case's value: an implicit conversion and a
constructor per type case, `TryGet(out T)` for each, `Value` and `Case`,
and the inline cases under `Variants` as for any union, each with an
implicit conversion from its record, so an inline case a pattern narrowed
fills its union (`Cash c => Worth(c)` with `Worth` taking the union). Its
JSON form is
tagged, because JSON cannot tell the cases of `Mail` apart: `{ "case":
"Card", "value": { "Number": 5 } }`, where the tag is the case's name and
an inline case's value is the map of its payload fields. The value is in
the form its own type's parser reads, at any depth: an alias as its base
value (`{ "case": "Email", "value": "a@b" }`), a shape or an entity as the
map of its fields, an enum as its wire string, an inline union tagged with
`$type` beside its payload fields, and a union with type cases tagged with
`case` again; a map key that is a shape or a union is the JSON text of
its form (§3.9.6). An `Option` reads absent or `null` as `None`, whether
it is an inline case's field or a type case's type. `Parse`, `ParseInput` and
the host's `JsonSerializer` read this form, and `JsonSerializer` writes
it, so a value round-trips through either. A tag the union does not list
is the parse error `UnknownUnionTag`, which names the cases. A case over
a type parameter is tagged as the union declares it, so a `Loaded<Integer>`
holding a list is `{ "case": "List<T>", "value": [1, 2] }` and every
instantiation reads the same tags (the host's default encoder writes `<`
and `>` as `\u003C` and `\u003E`, which read the same). A generic union
with type cases, as `Loaded<T>`, reads its tagged form through `Parse`
with a parser for each type argument, and round-trips the same tagged
form through `JsonSerializer` at concrete arguments (directly and
through `List`, `Option`, `Map`, a generic record argument, or a union
case field). A concrete case record can use `JsonSerializer` for its
fields (§3.9.6). A case whose type is a trait has no JSON form of its own:
its parser takes only a host value of the trait, and its writer writes the
value as the host does.

A case's boundary parser follows the field rule (§3.9.5). In
`union Loaded<T>(Pair<T>, Card)`, the parser for `Pair<T>` receives the
union's own parser for `T`. It can receive that parser through another
parseable named type, or inside a structurally parsed collection such as
`List<Pair<T>>`. A generic argument that itself needs a parser but has none,
such as `List<Integer>` in `Pair<List<Integer>>`, reports `TRULIC2052` at the
case. The message names the innermost unsupported argument.

## 3.6 Shapes (Domain Records)

Shapes define invariants via `check` statements that establish domain constraints. Validation is deep, recursive, and fail-fast in the domain core.
The typing pass ([§3.15](#315-type-inference)) types every shape value; a shape fills a slot of another declaration only through the conversion lattice ([§3.15.1](#3151-the-conversion-lattice)), and two shapes with no slot join as [§3.15.6](#3156-branches-of-two-shapes) states.

- **Equality**: Structural — two shapes are equal when all fields are equal, each field compared by its own declared equality (an entity-typed field by identity; see §3.7.5 for the full composition algebra).
- **Fail-Fast Validation**: Checks execute in order and stop at the first failure. Only one error is reported. This design choice reflects that domain types answer "is this valid?" rather than "what are all the things wrong with it?" Accumulating multiple failures is a UX concern for form validation, not a domain guarantee.
- **Naming**: Shape property names are PascalCase (C#-style properties). A shape may not take the name of a member of the record it emits as (`Equals`, `GetHashCode`, `ToString`, `PrintMembers`, `EqualityContract`, `Deconstruct`, `Parse`, `ParseInput`, `ParseAt`, `Create`), nor may one of its fields (whose whole rule is in §2.3), nor a field the shape's own name, nor `Command` when its `transitions` block generates the nested `Command` union; each is `TRULIC2169` (§2.3). The same holds for an entity (§3.7).
- **Host Mapping**: Shapes and entities emit as host records. The host's
  `JsonSerializer` reads `String`, `Uuid`, `Integer` and `Boolean` fields
  by the boundary rules of `Parse`. It normalizes text to NFC and accepts
  compact UUIDs and string forms of integers and Booleans. A constrained
  scalar alias with a boundary reader uses its base value as JSON, at its
  own root and as a field.
  Invalid input to these converters raises `JsonException`. See §3.9.6 for
  containers, time values and generic arguments.
- **Validation**: Tooling is expected to provide deep recursive validation and optional accumulated validation helpers for host UX.
- **The run-time guard**. A shape or entity with checks has a private constructor.
  A host uses `Create` or `With` for an atomic update ([ADR-0053](adr/0053-domain-governance-explicit-restoration-and-living-docs.md)).
  Each returns the record or the first rejection. A Trulic update runs every
  applicable check. A [typed .NET call](#46-typed-net-calls) checks the structure
  first, then rechecks the declared invariants of each argument and the state.
  A generic owner's entries (`BoxTransitions.Clear<Account>`) walk what its type argument holds as the host's instantiation has it: each generated value whose type holds a record with checks implements `Trulic.Runtime.Internal.IRechecked`, and the entry walks the state and each argument of the type parameter through it at run time. A function whose `rejects` clause carries the failing check's rejection returns it; any other entry throws `RecordValidationException`. An extern's result is a host entry too: the host body may build it with a C# `with`, so the extern's wrapper re-checks every record the result holds, as deep, before Trulic reads it, and a failed check becomes the extern's `Unexpected` fault (§4.1). A record runs its own checks before the walk reaches its fields. The same walk re-checks [constrained aliases](#33-constrained-aliases-validated-types). A call from Trulic skips the re-check because Trulic uses checked construction. The record has no `Validate()`.
- **Valid by Construction**: Shapes represent canonical domain states. When multiple lifecycle states are needed, model them explicitly (distinct shapes or a state union field with `transitions`).
- **Nominal**: A value of a declared type fills only a slot of that declaration. A shape, entity, union, enum, error or trait value at a slot of a different shape, entity, union, enum or error is `TRULIC2147`, even when the fields match: an argument, a verify-row input, a return, a field, a `fold` step against its seed (each result of a `?:` or `match` step, read in its own scope; a literal seed is taken at the slot the fold fills), and inside an `Option` or a `List` on both sides at any depth (`Some(a)` at an `Option<B>`, a `List<A>` at a `List<B>`, a `List<Option<A>>` at a `List<Option<B>>`, and each result of a `?:` or `match` inside a `Some` or a list literal in one, or in a `map` callback). A fold nested in a fold's step accumulates at the slot the outer fold fills. An `==` between two such values is the same refusal, and an operand that branches is each of its results, also when both operands branch. An alias over the slot's type fills it in both directions, and a variant fills its own union; a variant of another union written by its qualified name at a union, enum or error slot is `TRULIC2099`, and any other qualified value, such as an enum member at a shape slot or an imported call named like a variant, takes this rule. An alias that names itself through a list, directly or through another alias, fills its own slot. A slot declared in another module is judged against the declaration it names there (§3.15.5): an imported function's `Item` parameter, where the caller declares its own `Item`, takes only the imported `Item`, and the message names both by module (`Lib.Items.Item` and `App.Cross.Item`). The same holds for the value an imported function returns.
- **Branches no slot types**: Where a slot types a `?:` or `match`, each result is judged at that slot, so two shapes that declare one trait join at a slot of the trait. A function row's expected value after `==` or `!=` is written at the function's result type, so a stored `List` or `Map` it holds as a branch result, a list literal element, a map literal value, a `Some` payload, a `List.Repeat` item or a `map` callback result is judged there as a `return` of it is: `() == (p ? texts : ints)` for a `List<Integer>` function is `TRULIC2115` at `texts` (#1465). An expected value that types as a whole, such as `texts` alone, is judged by the comparison instead, as two operands are (§3.3.1). Where nothing does (the value of a `let` that states no type, an operand of `==` or `!=` beside one that types as nothing, the receiver of an intrinsic member such as `.Length`, and a branch inside a `Some`, a list literal, a `List.Repeat` item or a `map` callback there), the results must share a type (#1216). Two results of different declarations are `TRULIC2147` at the first result that disagrees, naming both types; two instantiations of one generic shape, entity or union are `TRULIC2146`; and two shapes of one trait are `TRULIC2147` too, until a slot of the trait is stated (`let v: Totalled = p ? bill : card`) or a result is a value of the trait: the results are judged as one set, so `bill`, `card` and a `t: Totalled` join at `Totalled` in any order and at any depth of nested `?:`. A list, an option or a map of a shape beside one of its trait (`[bill]` beside `[t]`) has no common type, since a join converts no container of a shape to one of its trait. An alias over a shape, entity, union, enum or error and the declaration it names agree at any depth of `Option`, `List` and `Map` (as a key or a value) and join at that declaration, so `let v = p ? ba : b` is a `B` and `v.Total` reads; sibling aliases follow [§3.3.1](#331-coercion-lattice-nominal-isolation), and a stored `List<BA>`, `Option<BA>` or `Map<String, BA>` lands at `List<B>`, `Option<B>` or `Map<String, B>` element by element or entry by entry, there and at any slot of the base's container, in either direction. The direction into an alias with checks lands only where each element's checks are proved; the encoder refuses that landing with `TRULIC3020` (§3.10), for a map as for a list. A slot of an alias over the container is a landing of the whole value too (§3.3). Built-in results that the host joins to no one type are `TRULIC2115` at the first result that disagrees: two scalar kinds (`p ? 1 : "s"`), or a `List`, `Option` or `Map` of two such kinds (`ints` beside `texts`, `Some(1)` beside `Some("s")`; two maps part at the key where the keys have no join, else at the value), at any of those positions. Numeric scalars meet at their exact numeric join (§4.8). LocalDateTime and Instant remain distinct; no host conversion invents a zone. Otherwise the results join at one type that every result lands at, layer by layer, and the compiler lands each one there: a list literal, `Some`, `List.Repeat` or added item lands each part at the element, so `[n]` beside `decs` is a `List<Decimal>`, and a map literal lands each key and value, so `Map { "a": 1 }` beside `Map { "a": 1.5 }` is a `Map<String, Rational>`; a stored `List`, `Option`, `Map` or `Result` converts element by element, entry by entry or arm by arm, and lands at the same container of a wider number when each element widens (a `List<Integer>` beside a `List<Decimal>` joins at `List<Decimal>`, and so does `Some(ints)` beside `Some(decs)`; where the numbers widen in different directions the join takes the wider number at each layer, so a `Map<Integer, Decimal>` beside a `Map<Decimal, Integer>` joins at `Map<Decimal, Decimal>`), and at the same container of a union when each element enters a case of it as the case's own type or down its alias chain (a `List<UserId>` beside a `List<Choice>` over `union Choice(UserId, Integer)` joins at `List<Choice>`). Nothing narrows, and an element enters a case by no other step. A constant takes part by its own type, so `Some(1.5)` beside `Some(n)` is an `Option<Rational>` that keeps `1.5`, and `[Some(1.5)]` beside a stored `List<Option<Integer>>` joins at `List<Option<Rational>>` and keeps `1.5`, since the stored list widens; nothing is cut. An alias and its base join at the base at any depth: over a built-in (a `Count` beside an `Integer`, which also widens to a `Decimal`; a `List<Money>` beside a `List<Decimal>`), over an instantiation (`type IB: Box<Integer>` beside a `Box<Integer>`), and over a list or an option itself (`type Bs: List<BA>` beside a `List<B>`). The variants of one union, `None` beside `Some(x)`, an empty list beside a list that types (also as a `let` value), and a shape beside a trait it declares agree as before. An item added to a list that types is that list's element, so each result of a branching item that does not fit it is `TRULIC2132`; a constant result fits only an element it spells, as an integer literal does a `Decimal`. A receiver that a slot types, such as `[p ? bill : card].add(t)` returned as a `List<Totalled>`, takes that slot. A refusal of a value inside a result whose type and slot are both known reports beside the branches' refusal, as each would alone ([§3.3.1](#331-coercion-lattice-nominal-isolation)).

```trulic ignore
// A canonical shape with strict invariants
shape Order {
  Id: Uuid
  Items: List<LineItem>

  check Items.Length > 0 rejects EmptyOrder
}
```

### 3.6.1 Declarative State Transitions (`transitions` block)

A `transitions` block declares a state machine on the type whose value is the state. It replaces imperative `match` logic with a list of the allowed changes, so tooling can check the graph, draw it and generate the host API.

A block sits on one of two owners:

- a **union**: the whole union value is the state (`transitions { … }` inside the union);
- a **shape or entity with `on Field`**: the field is the state, and the record's other fields are in scope (`transitions on Status { … }`);
- a **shape or entity with no field**: the whole record is the state (`transitions { … }` inside the shape), the form a read model takes.

A **command** is a named transition. A state can refuse it by omission.
A **fact** is a variant of the union that names a group. Every state must handle it.
A handler can reject it explicitly with a check.

| | Command | Fact |
|---|---|---|
| Written as | a transition the block names, with its own parameters: `Pay(amount: Money): Draft => Paid` | a variant of another union, in the group its union's name heads: `PaymentEvent { Captured c: Draft => Paid }` |
| Coverage | partial: a state it lists no arrow from refuses it (`NotAllowed`) | every state needs an unguarded handler for each variant (`TRULIC2029`) |
| Refusal | a `check … rejects E.Member`, or a state with no arrow | only its own `check … rejects E.Member` |
| Host API | `Pay(state, amount)`, `CanPay`, the `Command` union and `Apply(state, command)` | `Apply(state, event)` and `Replay(events)` over the fact's union |
| Rows | `Pay(Draft, 10) == Paid` | `[PaymentEvent.Captured(10)] == Paid`, folded from the seed |

**A union machine**

The host often owns the status column and needs only the rules. The union declares them, and no carrier shape is needed:

```trulic emit
module Docs.UnionMachine

union PostStatus {
  Draft
  Review
  Published
  Archived

  transitions {
    Write: init => Draft
    Submit: Draft => Review
    Approve: Review => Published
    Archive: [Draft, Review, Published] => Archived
    Touch: [Draft, Review] => unchanged

    never Published => Draft because "a published post keeps its history"
    never ever Archived => Published because "an archive is final"

    verify "the review path" {
      Submit(Draft) == PostStatus.Review
      Approve(Review) == Published
    }

    verify "refusals" {
      Approve(Draft) rejects NotAllowed
      Submit(Archived) rejects NotAllowed
    }
  }
}
```

The compiler generates a static class `PostStatusTransitions` with one method per transition (`Submit(PostStatus self)`), a creation method for `Write`, and `IsTerminal(PostStatus self)`.

**A field machine**

A shape or an entity that holds the state and the data the rules read uses `on Field`:

```trulic ignore
entity Order {
  Id: Uuid
  Status: OrderStatus
  Total: Money
  PaidAt: Option<Instant>

  transitions on Status {
    using [Moment]

    Submit(user: User): Draft => Submitted
      check user.IsActive rejects OrderError.Unauthorized

    Pay(amount: Money) {
      [Draft, Submitted] => Paid
        check amount == Total rejects OrderError.WrongAmount
        with { PaidAt: Some(Moment) }
    }

    Ship: Paid => Shipped
    Cancel(reason: String): [Draft, Submitted, Paid] => Cancelled(reason)

    never Shipped => Draft because "audit trail"
  }
}
```

Each transition arrow has at most one `with` clause. It updates the record on success, even on the same line as `rejects`. In `=> with { … }`, put all updates in that clause. A `with` inside an error argument updates only that argument.

**One graph, shared by shapes and entities**

Declare the graph once on the union. Any number of shapes and entities can extend it, also called *decoration*.
Each record names its state field in `transitions on Field`. Its block can add parameters, checks and updates to the union's commands.
A call runs the union's rules and then only the rules of the record it receives. It does not update other records.
A field alone stores the status without adding commands. The union's documentation lists the records that extend its graph. Each record's diagram and table cite examples from the union and that record.

```trulic emit
module Docs.DecoratedMachine

error OrderError {
  WrongAmount
  BadReference
}

union OrderStatus {
  Draft
  Paid
  Shipped

  transitions {
    init Draft
    Pay(reference: Integer): Draft => Paid
      check reference > 0 rejects OrderError.BadReference
    Ship: Paid => Shipped

    verify "lifecycle" {
      Pay(Draft, 7) == Paid
      Pay(Draft, 0) rejects OrderError.BadReference
      Ship(Paid) == Shipped
    }
  }
}

shape Order {
  Status: OrderStatus
  Total: Integer
  PaidAmount: Integer

  transitions on Status {
    Pay(amount: Integer)
      check amount == Total rejects OrderError.WrongAmount
      with { PaidAmount: amount }

    verify "payment" {
      Pay(Order { Status: OrderStatus.Draft, Total: 5, PaidAmount: 0 }, 7, 5) is { Status: OrderStatus.Paid, PaidAmount: 5 }
      Pay(Order { Status: OrderStatus.Draft, Total: 5, PaidAmount: 0 }, 7, 4) rejects OrderError.WrongAmount
    }
  }
}
```

- **The shape's machine.** The shape gets every transition of the union except the creation ones, since a record is built by construction. Each takes the union's parameters first and then the shape's, so `Pay` above is `Pay(order, reference, amount)`. Its graph is the union's. The shape's entry calls the union's entry, which reads the union's guards, checks and `otherwise` and passes on the union's rejection or its `NotAllowed`; when the union's entry succeeds, the shape's `check` clauses run, and its `with` updates set fields beside the new state. A transition the shape does not name runs the union's entry alone. When the governed field holds an instance of a generic union (`Content: Box<Integer>` over `union Box<T>`), the union's parameters are taken at that instance, so `Fill(v: T)` takes an `Integer`. When the union overloads a name, the shape's clauses for that name decorate every overload, and each of the shape's transitions calls the overload it was taken from. A block that names none (`transitions on Status { }`) still gives the shape every transition. The graph keeps the union's entry, its `init` or its creation transitions, even when every transition of the union creates and the shape takes none, so the shape's `IsTerminal` and "Final states" are the union's, and the shape's page opens with the union it decorates. Its matrix and diagram show the union's arrows, with the shape's clauses after the union's, and the diagram starts where the union's entry enters. The shape has no `Replay(commands)` because the union supplies no initial record.
- **One error union.** The shape's clauses reject the error union the union's transitions reject, as `OrderError` does above, or one error union per record when the union's transitions reject none: a union block of plain arrows may be decorated by `check amount == Total rejects OrderError.WrongAmount`. Clauses that name a different one are `TRULIC2056` at the clause, naming both.
- **Another module.** The shape may live in another module than the union. The union's guards, checks and `otherwise` are read in the union's module only, so they may call a function or name a variant that only the union's module sees. The shape's entries take the union's parameters and pass on its rejections, so the types its parameters and rejection payloads name must be imported there too: a type that is not is `TRULIC2001` at the shape's block, naming the module to import it from. A union's rejection that reads a value ("Qualified names") passes on the declared error the value's type is, which the shape's entries spell from the module that declares it, so it needs no import; a type of that name in the shape's module would read as it, so a type of the same name declared or imported there is `TRULIC2001` at the block, as for a rejection that names its owner. The shape's entry calls the union's entry, which is internal, so a decorating shape must compile in the same assembly as its union.
- **What the block may hold.** A record can add `check`, `with` and `fulfills` clauses and `verify` blocks. An arrow, `init` or `never` would declare the graph again (`TRULIC2003`). This includes a fact that enters a state because the union's `never` claims, reachability checks and diagram would miss that arrow. A fact can keep the state (`=> unchanged` or `=> with { … }`). A parameter that repeats a union parameter on the same command also gives `TRULIC2003`. A name that is no transition of the union is `TRULIC2002`, and so is a clauses-only transition over a field whose union has no graph of its own. Clauses on a creation transition are `TRULIC2163`. A block with any of these errors is left out of the program, so its rows report nothing further.
- **Rows.** The shape's rows are owed for the shape's own clauses (a `check` owes a `rejects` row, a `with` a happy-path row). The union's clauses and chains are owed, and proven, in the union's block once, and the mutation step edits them there. A shape's clause stands on every arrow of its transition and on every overload of it, and it is still one clause: its label is declared once, a fault in it is reported once, a table or `match` in it owes one obligation (and one more for each overload that types a name the clause reads otherwise, named by that overload, as `vc.table.coverage.Door.Bump@1.…`), and the mutation step edits every copy at once, so a row through any one arrow tells the edit apart.
- **The union keeps the questions.** The union's `CanPay`, `IsTerminal`, diagram and matrix stay, and its own verify rows still run. The union keeps its command entries internal. It has no `Command`, `Apply(state, command)` or `Replay(commands)`. Each record gets its own entries and `Can` questions. Eligible records also get `Command` and `Apply(state, command)`. Fact groups keep their own `Apply` and `Replay` methods.


**Facts**

A group headed by a union's name, `Union { … }`, lists the facts of that union. A member `Name { … }` is a group when the members inside are facts (a head and a colon, `Variant:`, `Variant c:` or `Variant(x):`, or `Variant {`); a transition's block holds bare arrows (`Ship { Paid => Shipped }`), so the two never read alike. A transition named after a union in scope is `TRULIC2003`, since that name heads the union's facts. A group names the union itself: an alias of one is `TRULIC2004`, naming the union to write (and, when an import lists only the alias, the import that brings the union's name in), as `transitions on` names a field declared with the union (`TRULIC2065`). The head is the union's bare name: a qualified head (`Lib.Ev { … }`) is a parse error that names the head to write. A block names a union's group once: a second group of the same union is `TRULIC2003` at the second group, naming where the first stands, with the help to merge its members into the first group. A union's own block and a shape's or entity's block that decorates it are two blocks, and each may name the union's group once. Each member's head names a variant and holds arrows, and only arrows: a fact takes no parameters, no `otherwise` and no capabilities (`Variant: arrow`, or `Variant { arrows }` for several). The arrows of one variant are read top down, across every member that names it, and the first whose source matches and whose `when` holds is taken. The source `_` matches every state, so `Restored: _ => unchanged` is the one-line no-op.

```trulic emit
module Docs.Facts

union LockResult {
  Locked(Id: Integer)
  LockFailed
}

union Booking {
  AwaitingFlightLock
  AwaitingHotel(LockId: Integer)
  Failed

  transitions {
    init AwaitingFlightLock
    Cancel: [AwaitingFlightLock, AwaitingHotel] => Failed

    LockResult {
      Locked lock: AwaitingFlightLock => AwaitingHotel(lock.Id)
      Locked: _ => unchanged
      LockFailed {
        AwaitingFlightLock => Failed
        _ => unchanged
      }
    }

    verify "locks" {
      [LockResult.Locked(7)] == AwaitingHotel(7)
      [LockResult.Locked(7), LockResult.LockFailed] == AwaitingHotel(7)
      [LockResult.LockFailed] == Failed
    }
    verify "cancel" {
      Cancel(AwaitingHotel(7)) == Failed
    }
  }
}
```

The rules of a fact:

1. **Head**: a member's head is a pattern of the `match` grammar (§4.7.6, #1241 D16), read by the same parser and binder as a `match` arm over the group's union. `Variant` names the case alone. `Variant name` binds the whole value, as a projection handler bound its event: `Locked lock` above, and `lock.Id` reads its payload. `Variant(x)` binds a payload field by position, its arity checked as a `match` arm's is (`TRULIC2096`), and a case of two or more fields is bound by name (`TRULIC2067`). `Variant { Field: x, Other: _ }` binds by field and writes every field, `_` for one it does not bind, as a `match` arm's record pattern does. A type case is named by its type (`PaymentCaptured c`, `PaymentCaptured { Amount: a }`), and a closed generic one with its arguments (`List<Money> xs`). The names are the member's own, in scope on its arrows, and shadow a field of the same name; another member, and every command, does not see them. Two members of one variant may bind different names, or one name in different shapes: each member is its own scope, so `Captured c` beside `Captured(c)`, or beside a sibling's source `Hold(c)`, is the whole fact in its member and the amount or the state's payload in the other. A head binds and tests nothing: a literal or a comparison in it is `TRULIC1014`, whose help points at the `when` guard (see item 14 of the rules below). A read under a lambda parameter or a `match` arm that rebinds the name is that binder's, not the head's (`Items.map(c => c.Amount)`).
2. **Coverage**: every state needs an arrow without a `when` guard for each variant. Naming one variant owes them all: a state some variant has no such arrow from is `TRULIC2029`, naming the variant and the states. `Variant: _ => unchanged` covers what the fact does not change, and the editor's quick fix on `TRULIC2029` adds it as the group's last member. The fix is not a `compile fix` rewrite, since whether a fact changes nothing in a state is the author's decision; it is not offered where the line would be refused, as when the variant is named like a command of the block.
3. **Rejection**: a fact is refused only through its own `check … rejects Err.Member`, which opts its group into `Err`: `Apply` and `Replay` then return a `Result` whose error is `Err`, and a fact with no check is never refused. A check may instead reject with a value, as a command's may ("Qualified names"): a field's member (`rejects Kind.Bad` beside a field `Kind` whose `Bad` holds a `Fault`), a member of the fact's binding (`rejects e.Bad` under `Hit e`), a field itself, or a payload field the head binds (`rejects w` under `Hit(w)`). The value's type decides the error, through any alias chain and in the module that declares it, whatever else is named like the head, and the generated code spells it from that module. A value of a built-in error is `TRULIC2059`, and a value of any other type that is no declared error is `TRULIC2103`. A bare member that no value binds names no error and is `TRULIC2095`. The group's error is the one its first check rejects with, and the other checks reject into it: a member of another error is `TRULIC3004`, and so is a value of another error. `Replay` stops at the first rejection and returns it.
4. **Names**: a variant the union does not declare is `TRULIC2006` (a type case is named by its type; see "Type cases" below), and a fact named like a command of the block is `TRULIC2003`: a command can omit a state and a fact must cover it. Only a keyed group can use `init` for an absent recipient.
5. **Graph**: fact arrows are arrows of the graph. `never` and `never ever` see them, and reachability walks them. The arrows of a variant are read top down across every member that names it, so an arrow an earlier unguarded arrow takes first from a state is never taken from there: it is a `TRULIC2049` warning, as a command's is, `Apply` has no arm for it, and the diagram, the fact table and `docs.json` leave it out. A `_` arrow is never taken only when the arrows above it take every state. A fact's guarded chain gets the proof a command's does (see "The proof answers the guards" under Guarded arrows): from each state it leaves, each arrow is taken for some input the arrows above it do not take, where the input is the host's fields and the names the fact's head and the arrow's source bind; a shadowed arrow is a Failed claim, the field-machine assumptions hold, and a guard the solver does not encode leaves the chain uncertified, named once under `TRULIC3006` at the fact and marked "(uncertified)" in the fact table. Every state has an unguarded arrow for the fact, so there is no `otherwise` to reach. The selected arrow can still reject through a check.
6. **Rows**: a row of facts folds a sequence from the block's seed, `[LockResult.Locked(7)] == AwaitingHotel(7)`, and a row whose fact rejects reads `rejects Err.Member`. The seed is a union block's `init State`, or a shape's `init { … }` record; a row in a block with no seed is `TRULIC2006`. A row may name the state it folds from instead, `[Ev.Refund] from Paid == Refunded`, with any of `==`, `is { … }` and `rejects`: a union block's row starts in that state, seed or not, and a field machine's starts from its `init { … }` record with the governed field set to it. The state is one of the block's union (`TRULIC2002` names one it does not declare). It is a value of that union, as a transition row's state is, so a value of another type there is refused as it is at a transition row's state, the host's own record (`from Desk { … }` on a block `on Spot`) among them. A row's expected value is a value of its result in the same way, for a row of facts and a row that calls a transition alike: `== value` is one of the union on a union's block and of the record on a field machine, a decorating block or a whole record (never the governed field's type alone), and each field an `is { … }` pattern names takes that field's type. A whole record is its one state, so `from` there is `TRULIC2006`.
7. **Obligations**: facts use the [outcome-owner rule](#outcome-owners-and-entry-domains). A sequence credits every arm it reaches before a rejection stops the fold.

**Type cases**

A union with type cases (§3.5.3) takes part in a block on both sides, and on both a type case is named by its type.

As the union of a fact group, each type case is a member: `PaymentCaptured c: Submitted => Paid when c.Amount > 0` takes a `PaymentCaptured` that a `PaymentEvent` holds, and `c` is the value it holds, typed as `PaymentCaptured`, so `c.Amount` reads its field. A group owes its type cases as it owes its inline cases (`TRULIC2029` names the type case, and the quick fix writes `PaymentCaptured: _ => unchanged`), and `Apply` takes the event through the value the union holds. A row writes a type-case fact as the value itself, `[PaymentCaptured { Amount: 10 }]`: the row's sequence is a list of the group's union, so the value converts to the union at that slot as any value of a type case does (§3.5.3). In a block with several groups, a row folds through the group its first fact names, and a type-case value names the one group whose union holds its type; where two groups' unions hold it, write an inline fact of the intended group first.

As the union of a block's states, each type case is a state, named by its type in a source, a source list, `never` and `never ever` (`Resume: Hold => Submitted`, `never Paid => Hold`). It holds a value, so an arrow enters it with one: a target of the type case's type, whether a parameter (`Park(h: Hold): Submitted => h`), a fact's binding or a construction (`=> Hold { Until: 3 }`), converts to the union at the target and enters that type case. The graph, the diagram, the "Commands by state" table, `docs.json` and `IsTerminal` read the state it enters. `init` cannot name a type case, since nothing names the value it would hold (`TRULIC2006`). A command with no arrow from a type-case state refuses it with `NotAllowed`, and `Can` answers false there. A fact owes an arrow from every state, type-case states included, so `Apply` takes every state the union can hold. A row writes a type-case state as a value, `Resume(Hold { Until: 3 }) == Submitted`. A `forall` claim may start from a type case, leave one and enter one (§6.9.6).

```trulic emit
module Docs.TypeCases

shape PaymentCaptured {
  Amount: Integer
}

shape Hold {
  Until: Integer
}

union PaymentEvent(PaymentCaptured) {
  Voided
}

union Order(Hold) {
  Submitted
  Paid
  Cancelled

  transitions {
    init Submitted
    Park(h: Hold): Submitted => h
    Resume: Hold => Submitted
    never Paid => Hold

    PaymentEvent {
      PaymentCaptured c: Submitted => Paid when c.Amount > 0
      PaymentCaptured: _ => unchanged
      Voided: [Submitted, Hold] => Cancelled
      Voided: _ => unchanged
    }

    verify "holds" {
      Park(Submitted, Hold { Until: 3 }) == Hold { Until: 3 }
      Resume(Hold { Until: 3 }) == Submitted
      Resume(Submitted) rejects NotAllowed
    }
    verify "payments" {
      [PaymentCaptured { Amount: 10 }] == Paid
      [PaymentCaptured { Amount: 0 }] == Submitted
      [PaymentCaptured { Amount: 10 }, PaymentEvent.Voided] == Paid
    }
  }
}
```

**A read model**

A shape's block with no field governs the whole record. Its one state is the record, so every arrow starts from `_` and names no target: `=> with { … }` sets fields, `=> unchanged` keeps them. It takes commands and facts, has no diagram and no "Commands by state" table, and every field is governed (`TRULIC2092` outside it). `Can` answers whether the checks hold. Its page lists each command's arrows as written instead, and `docs.json` carries them as the graph's `commands`. The [outcome-owner rule](#outcome-owners-and-entry-domains) also applies to the whole record.

```trulic emit
module Docs.ReadModel

union OrderEvent {
  OrderSubmitted
  PaymentCaptured(Amount: Integer)
  InventoryReserved
}

shape CustomerDashboard {
  OrdersSubmitted: Integer
  TotalPaid: Integer

  transitions {
    init { OrdersSubmitted: 0, TotalPaid: 0 }
    Reset: _ => with { OrdersSubmitted: 0, TotalPaid: 0 }

    OrderEvent {
      OrderSubmitted: _ => with { OrdersSubmitted: OrdersSubmitted + 1 }
      PaymentCaptured evt: _ => with { TotalPaid: TotalPaid + evt.Amount }
      InventoryReserved: _ => unchanged
    }

    verify "a day of orders" {
      [OrderEvent.OrderSubmitted, OrderEvent.PaymentCaptured(20)] is { OrdersSubmitted: 1, TotalPaid: 20 }
    }
    verify "reset" {
      Reset(CustomerDashboard { OrdersSubmitted: 3, TotalPaid: 9 }) is { OrdersSubmitted: 0, TotalPaid: 0 }
    }
  }
}
```

#### Keyed facts and transactions

A fact group on a non-generic entity can name a key, as in `PaymentEvent by OrderId { … }`.
Name one distinct event field for each part of the recipient's identity, in identity order.
For example, `by ShopId, OrderId` can select `Order(Shop, Id)`. Every case must supply each field with the corresponding type (`TRULIC2006`).
Use a named payload field or a field on the shape, entity or trait that a type case holds.
A computed property such as `Date.Year` or a field behind an alias cannot supply the key.
Groups without `by` take facts from the host.

On an existing instance the usual arrows apply. `_` never selects an absent instance.
For an absent instance only a matching `init` arrow applies. The key supplies the identity.
Set the state and every other field from the event or a value independent of the absent instance.
`Cancelled: init => unchanged` permits absence and creates nothing. Without a matching `init` arrow, delivery fails.

A fact arrow can append `emits` clauses in order. If a group can emit or handle absence, live `Apply` returns a `DomainOutcome` on success.
Its result holds the new state, or null for a permitted absence. Otherwise success gives the state alone.
A group with checks wraps that success in `Result`. A rejection supplies no events.
A concrete row such as `[Counted.Count(2)] is { N: 2 } emits [Notice.Added(2)]` checks live `Apply`.
It checks all events from the list in order. A fact row without `emits` checks replay.
`Replay` folds the facts into state without evaluation or delivery of the outgoing events.

Use `Flow.Run(initial, command, commit, limit)` with the result of an entity command that returns events.
Each project puts `Flow` in the reserved `__Trulic` namespace under the first module with a keyed group or a transaction history, in qualified name order.
For example, `Commerce.Fulfilment` supplies `Commerce.Fulfilment.__Trulic.Flow`. Referenced projects have separate queues.
If a folder or `namespace_prefix` puts a module in the namespace of the generated flow type or below it, the compiler reports `TRULIC2194`.
If two projects generate the same flow type, the compiler reports `TRULIC2045`. Give the projects distinct namespace prefixes.
Supply a consistent snapshot of the other instances. The command supplies its own result.
The generated queue takes each event in emission order, visits all keyed recipients in the compiled project in qualified name order,
and appends each new event at the end. Each delivery sees the changes of earlier steps.
Duplicate events stay in the queue. An existing shipment with the same identity uses its existing-state arrow.

The host owns storage and concurrency control. The domain calls `commit` once with the final instances and all outgoing events.
Persist them atomically. A rejection, a missing required recipient or exhaustion of the delivery limit (default 1024) stops the run before that call.
The result lists attempted deliveries and any failure. The transaction covers one host. See [ADR-0092](adr/0092-one-transaction-for-keyed-facts.md).

In a concrete `verify` block, add `given [instances] expect [instances]` after a successful command expectation.
The command row checks its own result and can check its direct events. Supply the other starting instances in `given`.
Each instance in `given` or `expect` must be a non-generic entity of this project. Supply it directly, without an alias wrapper.
Do not repeat the command subject in `given`. List each other final instance once in `expect`, including new instances.
If delivery changes the subject again, include its final state in `expect`. Otherwise the command result must match its final state.
Order does not matter.
The verifier selects by identity and compares the fields. An omitted new instance fails the history.
The transaction ends the row. This example gives no proof over all reachable states.
See [Fulfilment](../examples/Fulfilment.trulic).

**The record seed**

`init { Field: value, … }` seeds a shape's or entity's block with a record. It sets every field (`TRULIC2153` names one it leaves unset), and its values are built from nothing, so no field is in scope. On a field machine the case its governed field's value enters is the start node, for the graph, the diagram, the docs and the rows of facts: a state's name (`Draft`, `Status.Draft`), a case with its payload (`Status.Held(1)`, `Held { Amount: 1 }`), or a type case's value (`Card { Number: 1 }`). A value that enters no case of the field's union, such as a function's result, is `TRULIC2006`; `init State` there names the start node only, and seeds nothing. A field machine with any fact group without `by` needs a record seed for replay. If all groups use [keys](#keyed-facts-and-transactions), the transaction supplies the records and `init State` suffices. For a group without `by`, a state name alone or no `init` gives `TRULIC2006`, which names the record to write (`init { Status: Draft, ... }`). A union's block starts in a state, so its `init` names one.

**Guarded arrows**

An arrow may carry a `when` guard, a `Boolean` expression over the transition's parameters, the host's fields and the block's capabilities; a guard of another type is `TRULIC2004` at the guard. The arrows of one transition are read top down, and the first whose source matches and whose guard holds is taken:

```trulic emit
module Docs.GuardedArrows

union FailureReason {
  Transient
  Permanent
}

error DeletionError {
  GaveUp
}

union DeletionStatus {
  DeletionCandidate
  Deleted
  Failed
  NeedsManualDeletion

  transitions {
    Succeed: DeletionCandidate => Deleted
    Fail(reason: FailureReason, attempts: Integer) {
      DeletionCandidate => NeedsManualDeletion when reason == Permanent || attempts >= 3
      DeletionCandidate => Failed
    }
    Retry(attempts: Integer) {
      Failed => DeletionCandidate when attempts < 3
      otherwise rejects DeletionError.GaveUp
    }

    verify "failures" {
      Fail(DeletionCandidate, FailureReason.Permanent, 1) == NeedsManualDeletion
      Fail(DeletionCandidate, FailureReason.Transient, 2) == Failed
      Retry(Failed, 2) == DeletionCandidate
      Retry(Failed, 3) rejects DeletionError.GaveUp
    }
    verify "three attempts need a person" forall (reason, attempts) where attempts >= 3 {
      Fail(DeletionCandidate, reason, attempts) == NeedsManualDeletion
    }
  }
}
```

- **The chain closes.** The arrows that list a state form that state's chain. A chain closes on an unguarded arrow, or on the transition's `otherwise rejects E.Member`, the last member of its block, taken when the state is listed and no guard holds. A chain that does neither is `TRULIC2097`, the error a `match` whose guarded arms nothing closes reports. So `NotAllowed` stays the refusal of a state the transition does not list, and a listed state whose guards all fail is the `otherwise` rejection, which joins the block's channel like a `check … rejects` member.
- **A dead arrow is reported.** An arrow after an unguarded arrow of the same state is never taken (`TRULIC2049`, a warning), and so is an `otherwise` that every chain closes before. The host code leaves both out.
- **The proof answers the guards.** `trulic compile` asks the solver, for each guarded chain, whether each arrow is taken for some input that the arrows above it do not take. An arrow the earlier guards already cover (`attempts >= 5` after `attempts >= 3`) is a shadowed arrow, a Failed claim. On a field machine the proof assumes that the governed field holds the chain's state and that the host's own `check` invariants hold, so a guard that contradicts either (`Status == Draft` on an arrow from `Review`, `Count < 0` under `check Count >= 0`) is a shadowed arrow too. For a chain closed by `otherwise` it reports the inputs that fall through, with a witness (`e.g. reason = Transient, attempts = 2`, printed with `-v`), and an `otherwise` that no input reaches is a Failed claim. A guard outside what the solver encodes, such as one that orders two `String` values, leaves the chain uncertified: its claims are not proven, and the transition is named once under `TRULIC3006`.
- **A creation transition** may hold a guarded chain too: `init => High when priority > 5` then `init => Low`. The guards choose the start state.
- **Rows.** Commands use the [outcome-owner rule](#outcome-owners-and-entry-domains). Two arrows with the same target remain separate outcomes.
- **Claims.** Each `verify … forall` block states a claim about one transition (§6.9.6). A row checks the result, requires a rejection of a specified kind or requires success.
- **Mutation.** The mutation step (§6.12) edits arrows too: it steps an arrow's target to the next state, drops or negates a guard, and swaps an arrow with the next arrow that shares a state with it. It does not step the target of a plain arrow outside a guarded chain, which owes no row and whose target is the spec itself, and it does not swap two plain arrows, since the swap leaves one never taken from the state they share, which `TRULIC2049` reports. An edit that no row distinguishes survives and is `TRULIC3017`, like any other survivor.

**Key Semantics:**

1. **One-line and block forms**: `Name(params): From => To` is one arrow, and the clauses (`when`, `because`, `check`, `with`, `emits`, `fulfills`) follow on the next lines. `Name(params) { … }` holds several arrows. A transition with no parameters omits the parentheses: `Ship: Paid => Shipped`, never `Ship()`.
2. **Source lists**: `[Draft, Submitted] => Paid` allows the arrow from each listed state. A state listed twice is `TRULIC2003`.
3. **`unchanged`**: `From => unchanged` accepts the command and keeps the state. On a field machine its `with { … }` updates still apply. The arrow adds no edge to the graph.
4. **`init`**: the entry and creation rule. Declare it as a value (`init Draft`), a state without a payload (`TRULIC2006`), or use it as the source of creation arrows (`Write: init => Draft`), never both in one block (`TRULIC2161`). A creation transition takes no state, so it lists no other source, and it has one arrow, `init => State`, or a guarded chain of them (see **Guarded arrows**); a creation chain that an unguarded arrow closes before its last arrow, so that the arrows after it are never taken, and `init => unchanged`, which keeps nothing, are `TRULIC2163`. Only a union can create its state from nothing; on a field machine the record is built by construction, so `init =>` is `TRULIC2163` there too. When a governed record declares `init State`, omitting the governed field in a record literal supplies `State`, an explicit `State` is accepted, and any other, null, or dynamic value is refused (`TRULIC2200`). When a governed record or standalone union declares no `init` (and no creation arrows on a union), direct public construction is refused (`TRULIC2201`). Direct construction of a non-initial state on a governed union is also `TRULIC2200`. `init` gives the diagram its start node and reachability its entry. Without `init`, a state is unreachable when it is neither a source nor a target of an arrow.
5. **Capabilities**: `using [...]` lets the arrows read capabilities (such as `Moment` or `CauseId`) without host arguments in the domain signature.
6. **Updates**: on a field machine, `with { … }` lists the other fields the arrow updates. An empty `with { }` is refused; leave the clause out. The target sets the governed field, so that field in the `with` is `TRULIC2010`. A union's own block has no fields, so a `with` there is `TRULIC2010`; put the data in the target state's payload.
7. **Validation**: `check … rejects` adds a business rule to an arrow. The rejection type must be a declared `error` union (`TRULIC2103`; a built-in error is `TRULIC2059`), and one block rejects with one union (`TRULIC2056`). A `check` or an `otherwise` that rejects with a value, such as a field's member, rejects with the value's type ("Qualified names"): a value of another type is `TRULIC2103` at the rejection, and the value's error counts toward the one union, in a decorating block's clause and in the union's block a decorating block takes over. A target whose union names nothing in scope is `TRULIC2001`. An `error` cannot declare type parameters, so the channel is free of them.
8. **The channel**: each block owns its rejection channel, `TransitionRejection<State, E>`. It has two members: `NotAllowed(State, Command)`, the refusal of a state the transition lists no arrow from, and `Rejected(E)`, the member a `check … rejects` clause or an `otherwise rejects` names. `E` is the author's error union, unchanged: nothing is added to it. A block with neither a `check … rejects` clause nor an `otherwise rejects` has `E = NoRejection`, so it refuses only with `NotAllowed`. A verify row asserts the refusal by name, `Approve(Draft) rejects NotAllowed`, and the docs read "`Approve` is not allowed while `Draft`". A row that names a member of an `error` the block does not reject with is `TRULIC3004`. The name `NotAllowed` is the block's, so an `E` that declares a member of that name declares it twice (`TRULIC2003`).
9. **Verify blocks**: a block declares any number of named `verify` blocks. On a union machine the row subject is a bare state of that union (`Submit(Draft)`), and a bare state on the right of `==` names a state of the same union. On a field machine the subject is an example of the record. A row passes the state (none for a creation transition), one argument for each parameter, then optional labelled capabilities (§6.1.2). A wrong argument count gives `TRULIC2128`. For an overloaded transition, the number of inputs and then their types select the overload. Each input must fit its parameter. If several overloads fit, the row calls the closest one: each input fits it at least as well as it fits the others, and one input fits it better. Closeness follows C#. An input fits best at a parameter of its own type, then at a type that C# converts it to without a cast, then at a type that needs a cast in a host call, such as an alias. So `Pay(Draft, 1)` calls `Pay(n: Integer)` before `Pay(n: Decimal)`, and `Pay(n: Decimal)` before `Pay(cents: Cents)`, in either order of declaration. When one overload takes each input without a cast, an overload that needs a cast is no candidate. On a generic union, the type arguments of the state give the type of each parameter: the step before gives them in a history, and the payload gives them in a state such as `Held(1)`. When no overload fits those types, the inputs give them. A row that no overload fits is `TRULIC2115`. A row that two overloads fit equally well is `TRULIC2157`: pass a constant that has the type of its parameter. For migration, an exact positional count takes precedence over a match with trailing capabilities. See [ADR-0122](adr/0122-the-input-types-select-the-overload.md). A verify row of a generic union's block runs the instantiation its values pin, by the inference a construction has (§3.15): in `Fill(Empty, 1) == Full(1)` over `union Box<T>` the `1` passed at `v: T` makes `T` an `Integer`, so the state and the expected value are `Box<Integer>`, and the host calls `BoxTransitions.Fill<long>(…)`. A value at a slot built over `T` pins it as well (`[1]` at `xs: List<T>`), a creation transition's argument does (`MakeWith(1) == Full(1)` calls `BoxTransitions.MakeWith<long>(1)`), and so does a state whose payload holds a value (`Fill(Full(3), 4)`, `Reset(Full { V: 2 })`). A payload the pinned instance does not hold (`Fill(Empty, 1) == Full("x")`) is `TRULIC2115`. A row that nothing pins, such as `Make() == Empty` for a creation transition with no parameter or `Reset(Empty) == Empty` from a state with no payload, is `TRULIC2145` at the row, naming each parameter still unpinned, and a bare state that only the row could pin adds nothing beside it; pass a value of that parameter to fix it.

    **Histories.** In a concrete `verify` block, continue a row with one or more steps. A new row without a continuation starts an independent example.

    - `then Command(args)` passes the previous state first. Omit the parentheses for a command without arguments. A creation command can only start a history.
    - `then [Fact1, Fact2]` folds a list of facts from the previous state. Supply no `from` clause.
    - `and Query(args)` checks a pure or contextual function in the module. Its first parameter takes the machine. The query leaves the state unchanged.
    - Write an expectation after each step. An expected rejection keeps the state from before the command or the whole list of facts. A rejected creation must end the history.
    - Name capabilities on the step that uses them. Each step has its own verification defaults.

    `TRULIC2002` identifies a missing query or one that cannot take the machine. `TRULIC2128` identifies a creation that cannot take or supply the carried state.
    If a command or fact list succeeds instead of the expected rejection, or rejects instead of success, later steps stay unverified.

    The guide numbers the steps and shows the verdict of each one. On failure, the CLI lists the steps through the failed assertion.
    A history gives evidence for one example. It cannot establish a guarantee for every reachable state.
    See [Orders](../examples/Orders.trulic) and [ADR-0091](adr/0091-verify-histories.md).

10. **Reserved Names**: the generated entry method reads members off two types. It reaches the state machine through the state type. It returns rejections through the channel above. A transition parameter, or a type parameter of the host, must not take either name (`TRULIC2104`). The name would otherwise refer to the parameter. A parameter declared with that same type stays legal, because the member access still resolves against the type. An alias of it does not, because it emits as a different type. Rename the type parameter to fix it on the host. A field declared with that name then no longer refers to the parameter.

    A transition that takes an existing state reserves `self` for that state. `TRULIC2192` points to a parameter named `self` and asks you to rename it. A creation transition takes no state, and its parameter named `self` is refused all the same, as any binder named `self` is (`TRULIC2197`, §2.3).

    The generated method also takes each parameter by its name and each capability of the block by its camel-cased name. A parameter named twice, `Move(reason: String, reason: String)`, is `TRULIC2003` at the second. A parameter named like a capability of the block, `Move(moment: String)` beside `using [Moment]`, is `TRULIC2003` at the parameter; a creation transition is no exception. A shape's or an entity's block over a union also takes the union's capabilities, so its parameter is checked against those too. Without the capability, `moment` is an ordinary parameter name.
11. **Never claims**: `never A => B` claims that no arrow goes from `A` to `B`; an arrow that does is an error (`TRULIC2020`). `never ever A => B` claims that no route of any length goes from `A` to `B`; a route that does is `TRULIC2026`, an error that prints the route. A `never` claim that holds while a route exists gets a hint (`TRULIC2162`) to write `never ever` if the route is the claim. Both take a source list (`never [Shipped, Cancelled] => Draft`) and an optional `because`. Neither takes a guard or a payload pattern: a conditional ban is a `check` on the arrow. Both walk the arrow graph with `init` as a node and the `when` guards and `check` clauses ignored. The docs render `never ever` as "never, by any route".
12. **Whole-Value Governance**: `transitions` reserves mutation of the entire governed record for its transition arrows. Any `with` update on a governed record outside its `transitions` block — whether it updates the governed status field or any other field — is a compile-time error (`TRULIC2092`) whenever the compiler can attribute the updated value to the governed declaration (through parameters, fields, deep paths such as `with { Items[0].Status: ... }`, `let` bindings, function-call results, match-arm payload bindings, `Option`/`Result` `.Value` unwraps and typed collection callback or result positions). To update non-status fields while keeping the state, declare an arrow with `=> unchanged` and `with { ... }` inside the `transitions` block. Construction of a governed record or union must satisfy `init` (`TRULIC2200` / `TRULIC2201`; item 4). A block that only adds clauses to a union's graph governs its record the same way. A shape or an entity field that holds a union with a graph of its own, where no block governs the field and no other shape decorates the union, gets the hint `TRULIC2164`: a `with` update can set that field to any state until a `transitions on Field` block governs it. The hint is an Info diagnostic, which the editor shows and `trulic compile` does not print. It reads the field's declared type, so a field of type `Option<X>` or `List<X>` gets none, and so does a field whose union's graph a shape declares rather than the union.
13. **Target Payload**: a target may carry a payload: `[Draft, Paid] => Cancelled(reason)`. Its arguments are ordinary expressions, and the arrow's scope binds four things, each written bare: the transition's parameters, the host's fields, the block's capabilities, and the module's functions; the names a source pattern or a fact's head binds (item 14, Facts rule 1) are in scope too, and shadow a field of the same name. On a field machine, `self.Note` reads a field of the host. A transition parameter or capability that shadows the name prevents that read. A union machine has no such fields. A field takes no arguments. `self.Summarize()` gives `TRULIC2230`. There is no automatic edit because bare `self` cannot be an argument (`TRULIC2002`). If the helper reads only `Note`, change it to take that field and call `Summarize(self.Note)`. A call on a field such as `self.Note.Normalize()` can migrate to `Normalize(self.Note)`. An argument that names nothing is a compile-time error (`TRULIC2002`), the same error the name gets in any other position. The call form and a case's record literal carry a payload; any other target enters its variant with none. A variant with two or more payload fields is entered by its record literal, `Booking(rid) => Checking { Rid: rid, Nights: n }` (or `Room.Checking { … }`), since ADR-0013 requires the named form for those: `TRULIC2067` refuses the positional one. Its field values take the same scope as a call's arguments and are typed at the case's payload fields as they are: a value of another type is `TRULIC2115` at the value, and a field the case does not declare, or one left out, is `TRULIC2070`.
14. **Source patterns**: a source is a pattern of the `match` grammar as well (§4.7.6, #1241 D16), over the block's state union, so the state it names is matched as a `match` arm matches it. `Hold h => Booked(guest) when h.Until >= now` binds the whole state, `Booked(g) => Staying(g)` binds a payload field by position, `Hold { Until: u } => Free when u < 3` binds one by field, and a type-case state is named by its type. The names are in scope on the arrow's guard, target, `check` and `with`, and shadow a field of the same name. In a source list each pattern binds the same names at the same types, `[Booked(g), Staying { Guest: g }] => Free when g > 0`, since the arrow reads one `g` whichever state it leaves: a list whose patterns bind different names, or one name at two types, is `TRULIC2174`, and its message names each source and what it binds. A source binds no name the arrow already binds: a parameter of its transition (`Bump(u: Integer): Hold(u) => …`), the binder of its fact's head (`Captured(a) { Hold(a) => … }`) or the fact's whole-value binding (`Captured c { Hold(c) => … }`) is `TRULIC2003` at the source's binder, since the arrow reads each name as one value. Nor does a head or a source bind a name the transition already takes: `self`, the host, `event`, the fact a group's `Apply` takes, or a capability of the block under its own or its camel-cased name (`moment` beside `using [Moment]`) is `TRULIC2003` at the binder too. A qualifier in a source or a head names the union it resolves to, as in a `match` arm, whether or not the pattern binds: `Go: Other.Off => On` in `State`'s block, where both unions declare `Off`, is `TRULIC2098`, and a qualifier that names nothing (`Nope.Off`) is `TRULIC2157`; the block's own union may qualify its states (`State.Off`). A `never` or `never ever` claim names states, with no pattern; a pattern there is refused.
    **Conditions live on arrows as guards** (the design rule of 2026-10-22): a head or a source names a case and binds names, and what a value must be is the arrow's `when`. A literal or a comparison in a head or a source (`Waiting(7)`, `Hold(< 3)`) tests a value, so it is `TRULIC1014`, and the help writes the guard: bind the value to a name and test the name in `when`. The arrows of a transition or a fact are then still read top down by their guards alone, and the guard is where the proof, the diagram and the docs read the condition.
15. **Any source**: `_` as a source is a fact's, or a whole-record block's; on a command of a union or field machine it is reserved (`TRULIC1014`). A whole-record command whose arrows all carry a `when` falls through to its `otherwise`, or is `TRULIC2097`, as any other chain.
16. **The record's checks**: an arrow's update rebuilds the record, so a shape's or an entity's `check`s (§3.6) hold of the record the arrow leaves too (#751). A check the update or the target can break owes a proof, as a landing does (§3.3): it may assume that the record before the update is valid and in a state the arrow leaves, that the arrow's `when` and its own `check`s passed and the guards of the earlier arrows from that state did not, and that each name the arrow reads and each value it sets is a value of its type; so a check can depend on the state: `check At == Stage.Draft || Total > 0` holds of `Open => Closed`, since an `Open` record has a positive `Total`; each field after the update is the value the update sets, the target for the governed field, or the field as it was. A check that the arrow's `when` or one of its own `check`s restates over the updated fields holds without the proof: `when Balance + amount <= Cap` proves `check Balance <= Cap` for `with { Balance: Balance + amount }`. A field the arrow rebuilds with no value of its own, one a nested path sets (`with { Home.City: city }`) or the state an inherited arrow enters, is no updated field a guard can spell, so a check that reads it is restated by no guard, `when Home.City != ""` included: that guard reads the field before the update. The record such a path rebuilds re-runs its own checks (`Home with { City: city }` is an `Address`), and owes the gate's proof as a landing of its type does (§3.3), whether or not the host has checks: `TRULIC3020` at the update, or `TRULIC2173` for a constant, with the arrow's own `when` or `check` as remedies. An arrow the proof does not cover is `TRULIC3020` at its `with`, naming the values Z3 found, or what it does not read; the remedies are the arrow's own `when`, or its own `check <condition> rejects E.Member` against the block's error union, which refuses the command (or the fact, Facts rule 3) before the update. A command and a fact follow this one rule: a record check never refuses an arrow by itself, and the channel stays `TransitionRejection<State, E>` (item 8). A check that reads no field the arrow sets is not read.

**Terminal states**

The language has no terminal-state syntax. A final state is one that an arrow or the entry enters and that no arrow leaves for another state, inferred from the graph ([#936](https://github.com/trulic/trulic/issues/936)). An arrow `State => unchanged` from one state enters that state, as a self-arrow does. When the block has an entry, a state that no route from it reaches is not final. A state without outgoing arrows is therefore not an error. The generated `IsTerminal(state)` answers true for exactly the final states, and the docs print them under "Final states" beside "Starts as". A forgotten state is caught when it is also unreachable (`TRULIC2021`).

**Graph checks:**

- **Unreachable States** (`TRULIC2021`): with `init`, a state no route from `init` enters. Without it, a variant that is neither a source nor a target of an arrow.
- **States that cannot occur** (`TRULIC3028`): a state that an arrow enters and that no history from `init` does, because of the guards, checks and updates. `trulic compile` finds it. See [States that can occur](#states-that-can-occur).
- **Never claims** (`TRULIC2020`, `TRULIC2026`, `TRULIC2162`): see item 11.
- **Direct State Writes** (`TRULIC2092`): a `with` update that assigns the governed state field outside the transitions block.
- **Ungoverned State Fields** (`TRULIC2164`): a field holding a union with its own graph that no block governs; see item 12.

**Documentation:** tooling emits a **Mermaid.js** flowchart beside the generated documentation: one node per state, a start node when the block has an entry, one labelled edge per arrow (a guarded arrow's label carries its guard, `Fail when attempts >= 3`), and a dashed red edge per `never` claim. The "Commands by state" table has one row per state and one column per command signature. An `init` row comes first when a command creates an instance. For overloads, the diagram and table show parameter types and mark creation with `init`. The cell and edge list the events of each successful arrow in order (§7.3). Each column cites only the examples for that signature and source state. Each cell says what the command does from that state: `→ Paid when amount >= 10` for an arrow, `keeps Open` for `=> unchanged`, the arrows of a guarded chain in order followed by `otherwise rejects E.Member`, `not allowed` where the command lists no arrow from the state, and `—` where the command takes no part in the row (a creation command on a state). A cell is marked `(uncertified)` when the solver could not state the guards of its chain (`TRULIC3006`). `docs.json` carries the same cells as `transitionCoverage`.

**Generated host API:** a block generates a static class `<Type>Transitions` that holds, for each transition:

- the entry, `Pay(state, params…)`, which returns the new state, with events if the command declares them (§7.3), or the block’s rejection. A creation transition takes no state;
- `CanPay(state, params…)`, a Boolean that tests whether the command can succeed without constructing events;

and, for the block as a whole:

- `IsTerminal(state)`, true for the final states;
- `Apply(state, command)`, which runs the named command. If any command emits, every success holds a `DomainOutcome<State>`, with an empty list for commands that emit nothing. A creation command gives `NotAllowed`;
- `Replay(commands)`, on a union block, and on a shape's or entity's block seeded by `init { … }`. With a declared `init State` (a union's) or a record seed, it applies the commands in order from the seed. Without one, the first command must be a creation one, which makes the first state, and the rest apply from there; a list that starts with any other command, or an empty list, is `NotAllowed` with no state. It discards the events and returns the state or the first rejection. A union block with neither has no `Replay` and no start node, and a field machine with only `init State` has none;
- `Initial`, the record a shape's or entity's `init { … }` seeds, so such a block's transition named `Initial` is `TRULIC2104`, as one named `Apply`, `Replay`, `IsTerminal` or `Command` is;
- for each group of facts over `E`, `Apply(state, E)`, which takes one fact and returns the new state (or, when a fact's `check` rejects into `Err`, a `Result` whose error is `Err`), and `Replay(state, facts)` and, with a seed, `Replay(facts)`, which fold a sequence and stop at the first rejection.

A whole-record block has no `IsTerminal`: its one state is never final.

A C# test can run `Apply` beside the host that uses it and compare the two after each step ([Check a host against its rules](guide/integration/README.md#158-check-a-host-against-its-rules)).

The type itself gains `Command` (`DeletionStatus.Command`, `Order.Command`), a nested record union with one record per transition, creation ones included, carrying its parameters as properties (`amount` becomes `Amount`), for a host that queues or stores commands. A union whose block generates it may not have a variant named `Command`, and a shape or entity may not have a field named `Command`: both are `TRULIC2058`. For a union whose graph records extend, see **One graph, shared by shapes and entities**.

A generic block keeps its entries, the `Can` questions and `IsTerminal`; its type arguments are the host's to name per call, so it has no `Initial`, `Command`, `Apply` or `Replay`. For the same reason a group of facts on a generic owner is `TRULIC2006` at the group: a row of facts names no type argument, so there would be no fold to run. An `init { … }` there without facts stays legal. Neither does a block that declares two transitions under one name, which compile as host overloads. Two commands with the same name must differ in input types (`TRULIC2003`). Count the state first except for a creation command. Parameter names do not distinguish overloads. A rejection emits nothing. A transition named after a member its block emits beside its entries is `TRULIC2104`: `Can` followed by another transition's name, the `{Name}Transitions` class the entries sit in, `IsTerminal` unless the block is a whole record, `Initial` where it seeds a record, `Apply` where it generates commands or has facts, `Replay` where it has facts or replays its commands from a seed or a creation transition, and `Command` where it generates commands. So a generic block, or one whose transitions overload a name and that has no facts, may name a transition `Command`, `Apply` or `Replay`. A declaration named `Command` beside a block that generates it is `TRULIC2169` (§2.3).

A payload-free union whose states a graph governs, its own or a shape's, is a status column: it also generates `Name`, the state's name as a column stores it, and `Parse(string)`, which reads a stored name back and fails on a name that is not a state. A variant named `Name` or `Parse` in such a union is `TRULIC2058`, and such a union named `Name` or `Parse` is `TRULIC2169` (§2.3). A union with type cases (§3.5.3) is no status column, since a type case holds a value; its block generates the rest of this API, each state read through the value the union holds.

**C# host governance and restoration (#1764–#1766):** Governed shapes, entities, read models, and standalone unions emit with private constructors, get-only properties, and no synthesized C# copy constructor, so neither same-assembly nor external hosts can bypass creation or transition rules with `new` or C# `with`. Creation factories, `Parse`, `Input<T>`, and default `JsonSerializer.Deserialize` enforce `init` recursively across the value graph (rejecting violations with `InvalidInitialState` or `CreationNotAllowed` while accepting already-valid child instances without re-creating them). To load persisted values that already sit in non-initial states, hosts use an explicit `DomainRestorer` (`restorer.Restore<T>(raw)` or `restorer.CreateJsonOptions(...)`). Checked shapes and entities without transitions likewise emit with private constructors and expose an atomic validated `With(FieldUpdate<T> ...)` method returning `Result<Self, ValidationError>`.

**Host Usage (Illustrative):**

```csharp
var result = OrderTransitions.Pay(order, amount, moment);
if (result.IsOk) Save(result.Value);
else if (result.Error.IsNotAllowed) /* the order is not in a state Pay accepts */;
else /* result.Error.RejectedError is the OrderError a check named */;
```

For a complete example, see `examples/Core.trulic`.

### 3.6.2 Separators: Statements and Item Lists

Trulic has two separator rules ([ADR-0056](adr/0056-statement-and-item-list-separators.md)):
one for the statements of a block, and one for item lists.

**Statements.** Each statement in a function body, an `if` branch, or a
`match` arm block starts with a keyword: `let`, `return`,
`reject`, `emit`, `if`, or `match`. A bare expression is not a statement, and a
function gives its value with `return`. Inside a statement, a line break is
whitespace, so a long expression wraps before or after an operator, `.`, `(`,
`[`, `?`, `:`, `with`, or `rounded`. `;` is optional. Two statements on one line
need `;` between them, except after the `}` that ends an `if` or `match`
statement. `trulic compile fix` removes each `;` that ends a
line, and it joins a wrapped expression onto one line.

```trulic emit
module Docs.Wrapping

pure Eligible(age: Integer, scores: List<Integer>): Boolean
{
  let adult = age >= 18
    && age < 120
  let best = scores
    .take(1)
    .sum(s => s)
  return adult && best > 50

  verify "eligible" {
    (21, [90]) == true
    (17, [90]) == false
  }
}
```

**Item lists.** In `match` arms and rows, and braced field lists
(`Order { … }`, `with { … }`, `init { … }`, `is { … }`, `example { … }`), a
line break or a comma separates two items, and a trailing comma is allowed.
Inside an item, a line break continues the item only after a trailing operator
(`,`, `=>`, `?`, `:`, `+`, `&&`, `.`, or another binary operator). A line that
starts with an operator, `(`, `[`, or `.` starts a new item, so a line that
starts with `&&` or `.` is an error. Inside `( … )` and
`[ … ]`, a line break is whitespace and commas separate the items.

`trulic compile fix` keeps a braced field list on one line with commas, or puts
one field on each line without commas, as its author wrote it:

```trulic ignore
let line = Line { Sku: sku, Quantity: 1 }
let order = Order {
  Id: someId
  Items: [line]
  Status: OrderStatus.Draft
}
return order with {
  Status: OrderStatus.Paid
  PaidAt: Some(Moment)
}
```

It writes a list in brackets on one line when it fits. A list of several elements
that holds a record, or another braced value, puts one element on each line when
it does not fit or when a braced value is written over lines. A list of plain
values stays on one line. A trailing comma keeps any list over lines:

```trulic ignore
let lines = [
  Line { Sku: "A-100", Quantity: 1 },
  Line { Sku: "B-200", Quantity: 2 },
]
```

A comment at the end of a line stays with the code that it follows. When a
comment has no place in the new layout, such as one in the middle of an expression
that joins onto one line, `trulic compile fix` leaves the file as it is and lists
it as skipped.

Definitions (shape fields, union variants, error variants, and enum members)
put one item on each line, as before.

### 3.6.3 Inline Rationale (`because` Clauses)

The optional `because` keyword attaches a human-readable micro-rationale directly to a `check` statement or a transition, explaining *why* the constraint exists. This closes the gap between *what* the rule enforces and the business policy that motivated it—making generated documentation self-explanatory and making AI-generated thresholds traceable to an explicit requirement.

**Syntax:**

```
check <condition> rejects <error> because "<rationale string>"
```

```
<TransitionName>(<params>) because "<rationale string>" { ... }
```

```
<Source> => <Target> [when <guard>]
  because "<rationale string>"
```

**Attaching to `check` statements:**

```trulic
error OrderError {
  Underage
}

shape Order {
  BuyerAge: Integer

  check BuyerAge >= 21 rejects OrderError.Underage
    because "US regulatory compliance for restricted goods (Policy #402)"
}
```

```trulic
type ZipCode: String
  check value.Length == 5 rejects InvalidFormat("Zip must be 5 chars")
    because "USPS standard ZIP format requirement"
```

**Attaching to transitions:**

```trulic ignore
transitions on Status {
  Submit(user: User) because "Orders must be explicitly activated by a verified user (Policy #5)" {
    Draft => Submitted
      check user.IsActive rejects OrderError.Unauthorized
        because "Inactive accounts may have unpaid balances or pending review"
  }
  Remind: [Draft, Submitted] => unchanged
    because "a reminder never changes the order"
}
```

**Rules:**

- `because` takes a single **string literal**.
- It is **optional**. Omitting it is valid; adding it strengthens documentation.
- Multiple `check` statements in the same block can each carry their own independent `because` clause.
- `because` clauses on transitions document the *purpose* of the transition; `because` clauses on `check` statements document the *reason for a specific guard*.
- A transition states its rationale on its header, `Submit because "…" { … }`, which opens a block of arrows: `Submit because "…": Draft => Submitted` is a parse error, and the formatter keeps such a block even when it holds one arrow. An arrow states its own on the line right after the arrow and its `when`, before its `check` clauses, as `Remind` does above; that is how a one-line transition states one. A `because` after a `check` is that check's, and one after `with` or `fulfills` is a parse error that says where it goes. A fact's arrow takes one the same way.
- A transition's or an arrow's rationale changes leave the Logic Hash unchanged, so the build can reuse current verification and mutation evidence.

**Documentation output:**

The `because` string is surfaced in generated documentation alongside each constraint, providing a direct link from code to business policy without requiring the reader to trace external documents. A transitions block's page lists each transition's and arrow's rationale under **Transition rationale**, beside the arrow as the requirements list shows a `fulfills`: `- **Remind: Draft|Submitted -> unchanged** — a reminder never changes the order`. In `docs.json` an edge carries its arrow's `because` and its transition's `transitionBecause`, and a whole record's command and its arrows carry `because`.

### 3.6.4 Check Labels

A `check` clause may carry an **optional label**: a single string literal placed between `check` and the condition. A label gives the check a stable identity that survives refactors—generated docs anchor on it (`#/types/Age/check/at-least-18`), diagnostics name it, and localization keys reference it—where a line number would not.

**Syntax:**

```
check "<label>" <condition> rejects <error> [because "<rationale>"]
```

```trulic
type Age: Integer
  check "at-least-18" value >= 18 rejects InvalidAge
```

Labels apply uniformly to all four check surfaces (type aliases, shape/entity invariants, function preconditions, and transition arrows).

**Rules:**

- **Optional everywhere.** Omitting a label is never a diagnostic; unlabelled checks fall back to a positional documentation anchor.
- **Unique within the containing declaration** (a type alias, a shape/entity's invariants, a function's preconditions, or a transitions block as one scope). A duplicate is **`TRULIC2074`**.
- **Format**: `[a-zA-Z][a-zA-Z0-9_-]*`, 1–48 characters, so a label works as an anchor fragment and a localization key. A malformed label is **`TRULIC2075`**.
- **Which leading string is the label.** A condition can itself begin with a string, so one question decides: does the language define an expression that *continues* from a `String` through the next token? A `String` joins with `+`, orders, compares with `==` and `!=`, and takes the `.` and `[` postfixes (§3.1.2). So `check "US" == country` and `check "x".Length > 0` each read the string as the condition's left operand. The question is asked of an *operator*, not of a token whose text spells one: after `check "lbl"`, a second string literal `"+"` leaves the label alone. Every other token makes the string the **label**, and that includes a condition in parentheses — nothing is callable through a string literal, so a `(` never continues one:

```trulic
type Age: Integer
  check "at-least-18" (value >= 18) rejects InvalidAge
```

- **One token is held against that rule.** A `-` keeps the string as the condition, although no expression continues a `String` through it: `check "x" - 1` is `String - Integer`, which **`TRULIC2117`** refuses. The rule was set while a `check` condition could hold a non-`Boolean`, when reading the string as a label would have accepted `check "high" - 1`, whose emitted guard negated a number. A condition is now a `Boolean`, and a condition of another type is **`TRULIC2004`** at the condition. To label a condition that opens with a minus, write the parenthesized form: `check "in-range" (-value < 0) rejects InvalidAge`.
- **A label with no condition is a parse error.** `check "at-least-18" rejects InvalidAge` names the check and states nothing, and the parser reports the missing condition at `rejects`.
- **The `[` continuation has no compiling program behind it.** A `String` takes an index in the grammar and in analysis, and the emitted C# does not resolve it, so `check "ABC"[0] == value` passes analysis and reaches the host compiler. The label rule reads `[` as a continuation because the *parser* accepts that reading; use `.contains` or a comparison until the index has a lowering.

---

## 3.7 Entities (Identity-Bearing Records)

An `entity` declaration is a shape that has **identity**: two entity instances are considered equal when their identity field(s) match, regardless of other field values. This models domain aggregates and consistency boundaries (e.g., `Order`, `Customer`).

Use `shape` for value objects whose equality is entirely structural (e.g., `LineItem`, `Money`, `Flags`). Use `entity` when the declaration represents something that must be tracked, stored, and differentiated by a stable identifier.

### 3.7.1 Conventional identity

When the entity has a field named `Id` or `{EntityName}Id`, the compiler infers the identity automatically — no parenthesized clause is needed.

```trulic ignore
// Convention: field named "Id"
entity Order {
  Id: Uuid
  Status: OrderStatus
  Total: Money
}

// Convention: field named "{EntityName}Id" (UserId)
entity User {
  UserId: Uuid
  Email: Email
}
```

### 3.7.2 Explicit identity

Use a parenthesized clause after the entity name when:
- The identity field has a non-conventional name.
- The identity is composite (multiple fields).

```trulic
type Email: String

// Non-conventional identity field
entity Customer(Email) {
  Email: Email
  Name: String
}

// Composite key — always explicit
entity Enrollment(StudentId, CourseId) {
  StudentId: Uuid
  CourseId: Uuid
  Grade: Option<String>
}
```

### 3.7.3 Identity resolution algorithm

```
Given: entity Name { fields... }  (optionally with (F1, F2, ...) identity clause)

1. If an identity clause (F1, F2, ...) is present — validate each field exists.
2. Otherwise:
   - candidates = { f | f.Name == "Id"  or  f.Name == Name + "Id" }
   - If 0 candidates → error: no identity field found.
   - If 1 candidate  → use it.
   - If 2+ candidates → error: ambiguous identity.
3. Identity fields must be non-optional and not a collection type.
```

Convention matching is **case-sensitive and exact**: only `Id` and `{EntityName}Id` qualify. Substrings (`HybridId` for entity `Hybrid`) do not match.

### 3.7.4 Semantics

- **Equality and hashing** are based on the identity field(s), not the full set of fields. Identity equality is the entity's *declared* equality, and it is what every containing composite uses (§3.7.5).
- All other syntax — trait implementation, generic type parameters, fields, checks, transitions, verify blocks, examples — is identical to `shape`.
- Generated documentation groups entities and value objects in distinct sections and always displays the canonical `Name(IdField...)` identity header.

### 3.7.5 Equality Under Composition

Most types have a **declared equality**. It is structural for shapes, identity
for entities, value-based for `Decimal` (§3.1.3). It is ordinal for `String`
(§3.1.2), content-based for `Bytes` (§10.1), underlying-value for constrained
aliases.
A trait declares none, and a trait-typed operand does not compile (TRULIC2079,
below).
Composition follows one recursion rule: **a composite compares each field or
element by that field's declared equality**. Equality never changes with
position. A value answers alike inside a declared type and as a bare
operand.

- **Entity inside a shape.** A shape's structural equality compares an
  entity-typed field by the entity's identity. Given
  `entity Customer { Id, Name }` and `shape Order { Buyer: Customer, Qty }`,
  two orders whose buyers share an `Id` but differ in `Name` are equal when
  the remaining fields match — the entity's own equality decides, and it says
  `Name` is irrelevant. Non-entity fields still compare structurally.
- **Collections.** `List` equality is element-wise by the element's declared
  equality; `contains` follows the same rule, so a list containing
  one representation of an entity contains every identity-equal
  representation. `Map` equality requires the same key set and compares each
  value by the value type's declared equality.
- **Map keys.** Keys follow their declared equality — `String` ordinal,
  `Decimal` value-based (inserting under `0.5` then `0.50` updates one
  entry), aliases by underlying value. Map keys must be comparable (§3.9.3);
  an entity is not comparable and cannot key a `Map` — key by the identity
  field instead (`Map<Uuid, Order>`, not `Map<Order, _>`).
- **Generic envelopes.** `Option`, `Result`, and user-defined envelopes
  (§3.9.5) derive equality from their type arguments' declared equality:
  `Some(a) == Some(b)` exactly when `a == b` under `a`'s declared equality;
  `None == None`. Two stored results compare their payloads the same way
  when both hold successes or both hold errors. A success never equals an error. `Some(e)` of a value has the type `Option<T>`, where `T` is the
  type of `e`, so `let o = Some(xs.LastOrNone)` over a `List<Option<Integer>>` is an
  `Option<Option<Integer>>`, and `o == Some(Some(4))` compiles (#1131). A
  constant payload, as in `Some(4)`, takes its type from the other operand,
  and a literal payload over a constrained alias element is judged as a bare
  literal is (§3.1).
  An envelope is no value of its payload type: `xs.FirstOrNone == 1` over a
  `List<Integer>` compares an `Option<Integer>` with an `Integer` and is
  `TRULIC2116` (§3.1). Write `xs.FirstOrNone == Some(1)`. This is the same opacity that makes `==` the one operation a bare type
  parameter supports (§3.9.5): the envelope delegates, it does not redefine.
- **Two lists of constants.** When both operands of `==` or `!=` hold only
  constants, as in `[None] == [Some(1)]`, the element types of both sides
  join. A declared operand gives its type instead, as a slot does (§3.9.8).
  `[None] == [Some(1)]` compares as `List<Option<Integer>>`. A part that no
  element gives a type takes `Integer`: `[] == []` compares as
  `List<Integer>`, and `[None] == [None]` as `List<Option<Integer>>`. Both
  are `true`. A branch of a `?:` or an arm of a `match` operand joins with
  the others. Two numbers join only when their types are the same, as for
  scalars (`1 == 1.5` is `TRULIC2116`). Two lists of constants whose element
  types do not join, as in `[1] == [Some(1)]` or `[1] == [1.5]`, are
  `TRULIC2116`. `None` can compare only at an `Option` position, including
  inside a branch result or a list builder. Thus `[0] == [None]`,
  `List.Repeat(None, 1) == [0]`, and `a == None` are `TRULIC2116` too.
- **Alias values.** `x == A(v)` over an `x` of the alias `A` compares two
  values of `A`, at the top level and inside a callback such as
  `o.count(x => x == Mode(Status.Draft))`.
- **Union variants.** Two values of the same payload-free variant are equal
  (`Draft == Draft`). Payload-bearing variants compare per payload field by
  its declared equality — `Paid(x) == Paid(y)` exactly when `x` equals `y`
  under the payload's declared equality, so an entity payload compares by
  identity. Values of different variants are never equal.
- **Binary content.** Every composite carrying a `Bytes` compares it by
  content — a shape field, a payload of a union variant, an element of a
  `List`, the value of a `Map`, the contents of an `Option`, and an alias over
  `Bytes` however deep the chain. The host type a `Bytes` lowers to has no
  value equality of its own, so this is the one place the language supplies an
  equality the host does not.
  Two BARE `Bytes` operands (`a == b` where both are typed `Bytes`) answer by
  content too (#723). That comparison reaches no emitted record, so `==`
  routes through the same runtime helper the records use.
- **One `==` everywhere.** Verify-row expectations (§6.1), `check`
  predicates, and `match` value comparisons all apply declared equality
  through the same recursion — a verify row expecting an `Order` passes for
  any identity-equal `Buyer`, and asserts nothing about the buyer's
  non-identity fields.
- **Hashing follows equality.** Equal values hash equal at every level of
  the recursion, so entity keys and elements behave consistently wherever
  the host relies on hash-based identity.

**Trait-typed operands do not compile.** A trait is a structural view, not a
type with a declared equality: it names a subset of fields and says nothing
about which of them decide identity. `==` / `!=` on a trait-typed operand is
therefore rejected at compile time as **TRULIC2079**, naming the trait.
Allowing it would introduce a third equality — neither the implementing
entity's identity nor the implementing shape's structural equality — so the
language fails closed rather than inventing one. Compare the implementing
declaration instead; its `Equals` remains available to host code.

```trulic ignore
trait Named {
  Name: String
}

pure SameParty(a: Named, b: Named): Boolean {
  return a == b   // TRULIC2079 — `Named` is a trait
}
```

The restriction is on a directly-written comparison of trait-typed *operands*,
not on holding a trait-typed field. Composition and envelopes compare normally,
each trait-typed position dispatching to the concrete value's declared equality:

```trulic
trait Named {
  Name: String
}

shape Pair {
  Left: Named
  Right: Named
}

/// Legal — `Pair`'s structural equality compares each field by the
/// concrete value's declared equality.
pure SamePair(p: Pair, q: Pair): Boolean {
  return p == q
}

/// Legal — the envelope delegates to its payload's declared equality.
pure SameView(a: Option<Named>, b: Option<Named>): Boolean {
  return a == b
}
```

**Enforcement scope.** TRULIC2079 covers every position lowered to an
executable comparison: function bodies and `check` conditions, `rejects`
payloads, `match` guards and arm bodies, decision-table rows, transition-arrow
checks, target payloads and `with` updates (a fact's among them), a block's
`init { … }` record, constrained-alias checks, and whole-value `verify` row expectations on a trait-returning function. A `let` propagates
its initializer's type, so aliasing a trait-typed value does not evade it; a
lambda parameter, match-arm binding or decision-table row binding that shadows
an outer name does not falsely trigger it, and a trait-typed constructor or
named-record payload binding in an arm or a row is flagged. For `Some(x)` over an option of a trait,
this check misses `x == x`
([#1121](https://github.com/trulic/trulic/issues/1121)).

**Proof-tier encoding.** The SMT tier discharges `==` against the same
algebra. It expands an equality to the operand type's declared equality: a
shape to the conjunction of its fields' equalities, an entity to its
**identity projection** — `eq(a, b) ⇔ id(a) = id(b)` over uninterpreted
projections of the identity fields — recursing through nesting, so a `forall` claim
over an entity inside a shape means what §3.7.5 says it means. Primitives,
`String`, `Uuid`, and the other opaque scalars compare exactly; a constrained
alias compares by its underlying value.

Two consequences are worth stating. Entity equality does **not** imply field
equality: from `a == b` a proof may conclude the identity fields agree and
nothing more, so a claim that two equal customers share a `Name` is correctly
refuted. And a position with no expandable declared equality is **refused**
(TRULIC3006, reason `EqualityInexpressible`) rather than discharged against an
opaque sort. A shape carrying such a field refuses as a whole, naming the
field. Refused positions are:

- a `List` or `Map`, an `Option` / `Result` / user envelope, a union value
  with a payload-bearing variant, a trait-typed view, or a bare type
  parameter — no fields to expand. A union whose variants carry no payload
  fields compares by which variant each value is, and a type case
  (`union Held(Integer, String)`) is not payload-free: two values are equal
  when they are the same case and the values they hold are equal under the
  held type's declared equality, so a claim that any two `Held` values are
  equal is refuted, and a held type whose equality is refused refuses the
  comparison. A
  trait-typed view reaches the encoder only nested inside a composite, since a
  direct comparison of two trait-typed operands does not compile (TRULIC2079
  above);
- a type whose declaration this module cannot see, including one hidden behind
  a selective `import B { … }` — importing it makes the equality expandable.
  The *name* alone never settles this: a hidden `entity Date` is rejected by
  `TRULIC2003`, but remains bound for stable downstream diagnostics and differs
  from the built-in `Date` scalar. The encoder therefore decides on the
  declaration, never on the spelling;
- a name two visible modules declare with differing structure — differing field
  *types* count, not just differing field names;
- a type graph whose expansion exceeds the encoder's comparison budget (a
  diamond of nested shapes is exponential in its depth), which refuses rather
  than degrading into a solver timeout.

Executable `verify` rows are unaffected throughout: they run the real declared
equality.

---

## 3.8 Traits (Polymorphic Contracts)

A `trait` defines a read-only data contract — a subset of fields that a shape must possess. Traits enable safe polymorphism: write one function that works on any shape implementing the contract, without code duplication or structural guessing.

Shapes must **explicitly** declare conformance using the `:` syntax. This rejects implicit structural typing ("Duck Typing") to ensure refactoring safety, semantic intent, and predictable host code generation.

The rule is checked wherever a trait fills a slot: a function argument, in a body or a verify row, a return, a field, and the payload of a `Some` at an `Option` of the trait or of a list of it. A value whose type carries the trait's fields but does not name the trait after `:` is `TRULIC2144`, which names the declaration to extend; a union, enum or error declares no traits, so there it asks for a conforming value instead. A value typed by an alias fills the trait when the alias's base declares it (#698). A declaring shape or entity is also an element of a list of the trait, so `[t].add(bill)` and `[t].contains(bill)` take a `Bill : Totalled`, or a value of an alias over `Bill` (#1200). A stored `List<Bill>` or `Option<Bill>` fills a `List<Totalled>` or `Option<Totalled>` slot, bare or inside a `Some`, and converts element by element (#1220); a stored `Map<String, Bill>` fills a `Map<String, Totalled>` slot and converts entry by entry. The other direction does not hold: a trait value at a slot of a type that declares the trait is `TRULIC2147` (§3.6).

### 3.8.1 Defining a Trait

A trait is a pure data contract with no implementation logic.

```trulic
/// Represents any entity that has a monetary value and a country.
trait Taxable {
    Total: Decimal
    Country: String
}
```

- Traits follow the same field declaration syntax as shapes (newline-separated, PascalCase names).
- Traits cannot contain `check` blocks, `transitions`, `example` blocks, or logic of any kind.

### 3.8.2 Explicit Implementation

Shapes declare conformance in their definition header:

```trulic ignore
shape Invoice : Taxable {
    Id: Uuid
    Total: Money         // Satisfies Taxable.Total
    Country: CountryCode // Satisfies Taxable.Country
    DueAt: Instant
}
```

A shape implementing a trait must contain every field the trait requires, with matching names and types. Failure to satisfy the contract is a compile-time error at the shape definition site.

Only a `trait` can follow `:`. Any other type there is `TRULIC2151`, a tag is `TRULIC2150`, and a trait listed twice is `TRULIC2003`. A tag written twice on one field is `TRULIC2003` too.

A shape can implement multiple traits:

```trulic ignore
shape Invoice : Taxable, Auditable {
    // Must satisfy both Taxable and Auditable contracts
}
```

### 3.8.3 Field Aliasing (`implement` block)

When a shape's domain-specific field names differ from the trait contract, an `implement` block provides explicit mapping:

```trulic ignore
shape Order : Taxable {
    Id: Uuid
    OrderTotal: Money
    ShipTo: Address

    implement Taxable {
        Total = OrderTotal
        Country = ShipTo.Country
    }
}
```

A path can read a field of a nested record, as `ShipTo.Country` does. It reads fields only: a member of a built-in value, such as `Label.Length`, is not one. Without an `implement` block, field matching is by name and type.

`TRULIC2015` refuses a path that reads no field, a mapping for a field that the trait does not declare, a second block for one trait, and a block for a trait that the shape does not list after `:`.

### 3.8.4 Usage in Functions

Traits can be used as parameter types. Because the concrete type is unknown at compile time, trait parameters are **read-only views** — the `with` update operator cannot be used on them.

```trulic ignore
pure CalculateTax(item: Taxable): Money {
    match item.Country {
        "SE" => return item.Total * 0.25
        _    => return item.Total * 0.10
    }
}
```

### 3.8.5 C# interfaces for traits

Each trait generates a C# interface, even when no Trulic function uses it. For example, the trait `Taxable` generates `ITaxable`.

**Generated C# (Illustrative):**

```csharp
public interface ITaxable {
    Money Total { get; }
    CountryCode Country { get; }
}

public sealed record Invoice : ITaxable {
    public Money Total { get; init; }
    public CountryCode Country { get; init; }
    // ...
}
```

### 3.8.6 Limitations

- **No `with` updates**: Traits are read-only views. Functions accepting traits are calculators or validators, not mutators.
- **No `check` blocks**: Validity is guaranteed by the implementing shape, not the trait.
- **No `==` / `!=`**: A trait declares no equality of its own, so comparing two trait-typed operands is rejected as **TRULIC2079** (§3.7.5). Compare the implementing shape or entity instead. Holding a trait-typed *field* is unaffected — the containing shape compares it by the concrete value's declared equality.
- **Serialization**: The host cannot deserialize directly into a trait type — the concrete type must be resolved by the host before passing data to Trulic.

## 3.9 Generic Types

Trulic supports generic types through two mechanisms: **standard library containers** (`List<T>`, `Set<T>`, `Option<T>`, `Result<T, E>`, `Map<K, V>`, `MapEntry<K, V>`) and **user-defined generic envelopes** (generic `shape` and `union` definitions). Both are instantiated with concrete domain types, preserving narrative readability.

### 3.9.1 Design Philosophy: Data Envelopes, Not Generic Logic

**Generic data structures are allowed. Generic functions are not.**

This constraint enforces a clear separation between structure and logic:

- **Standard Library**: Provides generic containers as **language intrinsics** (`List<T>`, `Set<T>`, `Option<T>`, `Result<T, E>`, `Map<K, V>`, `MapEntry<K, V>`)
- **User-Defined Envelopes**: Users can define generic `shape` and `union` types for reusable structural patterns (`Page<T>`, `Range<T>`, `AsyncState<T>`)
- **Functions**: Must always operate on **concrete types**. Generic functions are not allowed.

**Why allow generic data but forbid generic logic?**

1. **Prevents "Generic Hell"**: Domain logic stays concrete and readable. A signature like `pure Search(): Page<Product>` is clear, while `pure Process<T>(item: T): T` obscures business intent.

2. **Maintains Verification Determinism**: Functions operate on concrete types, so verification remains deterministic and fast. No abstract constraint solving is required.

3. **Eliminates Structural Duplication**: Without generic envelopes, every paginated, ranged, or wrapped type requires a separate shape definition—violating DRY at the type level.

4. **Envelopes Are Just Containers**: Like `List<T>` or `Option<T>`, user-defined envelopes are structural templates. They carry no side effects and don't modify the execution model.

### 3.9.2 Generic Instantiation Syntax

**Syntax**: `<BaseType><TypeArg>` or `<BaseType><TypeArg1, TypeArg2>`

```trulic ignore
// ✅ Valid: Instantiating standard library generics with domain types
type OrderList: List<Order>
type MaybeEmail: Option<Email>
type ValidationResult: Result<Order, OrderError>
type ProductCatalog: Map<Sku, Product>

// ✅ Valid: Using generic types directly in shapes
shape Customer {
  Id: Uuid
  Orders: List<Order>
  PrimaryEmail: Option<Email>
  Preferences: Map<String, String>
}

// ✅ Valid: Generic types in function signatures
pure ProcessOrders(orders: List<Order>): Receipt rejects OrderError

// ✅ Valid: Concrete usage of user-defined generic envelopes
pure GetOrders(userId: Uuid): Page<Order>

// ❌ Invalid: Generic functions (not allowed)
// pure Process<T>(item: T): T  // Compile error: Generic functions not allowed
```

### 3.9.3 Standard Library Generic Types (Language Intrinsics)

The following generic types are provided as **language intrinsics**:

| Generic Type   | Purpose                                | Variants/Methods                         |
| :------------- | :------------------------------------- | :--------------------------------------- |
| `Option<T>`    | Represents optional values (no `null`) | `Some(T)`, `None`                        |
| `Result<T, E>` | A stored success or error | See [§4.1](#extern-functions) for extern returns |
| `List<T>`      | Immutable sequence of values           | `.get()`, `.map()`, `.filter()`, `.fold()`, etc. |
| `MapEntry<K, V>` | One key and its value | `.Key`, `.Value` |
| `Set<T>`       | Distinct values in ascending order     | `.contains()`, `.union()`, `.except()`, `.Values` |
| `Map<K, V>`    | Immutable key-value dictionary         | `.get()`, `.containsKey()`, `.set()`, `.Keys`, `.Values` |

**Type Parameter Constraints:**

- Generic type arguments must be concrete Trulic types (aliases, shapes, unions, or primitives)
- Type aliases cannot introduce type parameters (e.g., `type MyList<T>: List<T>` is refused)—use generic `shape` or `union` instead. Concrete nested generics like `List<Option<Email>>` are valid.
- Type arguments must satisfy any constraints imposed by the generic type (e.g., `Map` keys must be comparable)

### 3.9.4 Examples of Generic Usage

**Type Aliases:**

```trulic ignore
// Creating semantic aliases for commonly-used generic types
type EmailList: List<Email>
type OrderResult: Result<Order, OrderError>
type StockLevels: Map<Sku, Integer>
```

**In Shapes:**

```trulic ignore
shape ShoppingCart {
  Id: Uuid
  Items: List<LineItem>              // Generic field
  Coupon: Option<CouponCode>         // Optional field (no null)
  Metadata: Map<String, String>      // Key-value store
}
```

**In Functions:**

```trulic ignore
/// Finds a product by SKU in the catalog.
/// Returns None if product doesn't exist.
pure FindProduct(
  catalog: Map<Sku, Product>,
  sku: Sku
): Option<Product> {
  return catalog.get(sku)
}

```

**Nested Generics (Concrete):**

```trulic ignore
// ✅ Valid: Concrete nested generics
shape OrderBatch {
  Orders: List<Order>
  Results: List<Result<Receipt, OrderError>>
  Metadata: Option<Map<String, String>>
}
```

### 3.9.5 User-Defined Generic Envelopes

A generic union passes its parameter's parser to a type case by the rule
in [§3.5.3](#353-cases-named-by-a-type).

Users can define generic `shape` and `union` types to create reusable structural templates for common domain patterns.

**Syntax**: `shape Name<T> { ... }` or `union Name<T> { ... }`

```trulic
// Generic shape: reusable pagination envelope
shape Page<T> {
  Items: List<T>
  PageNumber: Integer
  PageSize: Integer
  TotalCount: Integer
}

// Generic shape: bounded range
shape Range<T> {
  Start: T
  End: T
}

// Generic union: async loading state
union AsyncState<T> {
  Idle
  Loading
  Loaded(Data: T)
  Failed(Reason: String)
}
```

**Concrete Consumption Only:** Functions must instantiate envelopes with concrete types. Generic functions remain not allowed.

```trulic ignore
// ✅ Valid: Functions use concrete instantiations
pure SearchProducts(query: String): Page<Product>
pure GetPriceRange(category: Category): Range<Decimal>

// ✅ Valid: Type alias for a concrete instantiation
type OrderState: AsyncState<Order>

// ❌ Invalid: Generic function (not allowed)
// pure GetPage<T>(items: List<T>): Page<T>
```

**Instantiation Syntax:** Construct envelope values by specifying the concrete type argument.

```trulic ignore
pure FirstPage(products: List<Product>): Page<Product> {
  return Page<Product> {
    Items: products
    PageNumber: 1
    PageSize: 50
    TotalCount: products.Length
  }
}
```

Field names remain part of the generated public contract. A field may therefore
use the same source name as one of its declaration's type parameters, as in
`shape Box<T> { T: T }`. The field remains `T`; the generated host uses a
collision-free spelling for the type parameter throughout its members and
boundary parser. Documentation continues to show the source type parameter.
A type parameter with the name of its declaration (`shape Pair<Pair>`), or with
the name of a variant of its union, is `TRULIC2003`.
Another declaration can have the name of a type parameter, such as `enum T`
beside `shape Box<T>`. Inside `Box`, `T` is the parameter.

**Semantic rules for generic envelopes.** Because a generic envelope is data, not logic, a type parameter `T` is *opaque* — the envelope is defined for every instantiation, so it may not assume any capability a particular `T` might have:

- **Type parameters are opaque in `check` clauses.** A value of type parameter
  `T` may appear in a check only through type-agnostic operations. Two qualify:
  equality (`==` / `!=`, per §3.7.5), and container operations whose result is
  `T`-free. `Items.Length` is one, because its receiver is `List<T>` rather than
  a bare `T`. Ordering, arithmetic, member access, and indexing on a bare-`T`
  value are rejected as **TRULIC2089**. A field of a map entry over a type
  parameter is such a value: `kv.Value + 1` over a `Map<String, T>` is
  TRULIC2089, in a callback at any depth and in a `Some(e)` arm (#1149).
  So `Page<T>`'s `PageNumber >= 1` and
  `Items.Length <= PageSize` are legal. `Range<T>`'s `Start <= End` is not,
  because `Start` and `End` are `T`. There is no constraint system
  (`T: Comparable`). Equality on a bare `T` emits a call to the runtime
  equality helper. C# gives an unconstrained type parameter no `==` of its own
  (#738).

- **A generic type may not be an entity's identity.** Identity must be a scalar or an alias key; a type-argument-bearing identity field such as `Id: Wrapper<Uuid>` is rejected as **TRULIC2090**. A bare type parameter (`Id: T`) and a plain alias are permitted.

- **Generic functions are not allowed.** Type parameters are introduced only by `shape` / `union` / `entity` declarations; a function signature may mention only concrete instantiations. `pure Process<T>(...)` is rejected at parse time as **TRULIC2091**.

- **Recursive generic types are allowed when their type arguments come from a finite set.** The boundary writer generates one method per closed type it reaches. Unchanged parameters (`Node<T>`), swapped parameters (`Pair<B, A>`), and fixed arguments (`Node<String>`) keep the set finite. In `Node<T>`, `Left: Option<Node<Wrap<T>>>` reaches `Node<Wrap<Wrap<T>>>` and the argument keeps growing. Analysis reports **TRULIC2193** at each field or union case that grows an argument. This also applies when recursion passes through other declarations or when the growing union has no holder. A field may pass the declaration's own type parameter to a generic declaration, as `Left: Option<TreeNode<T>>` and `Kids: List<Tree<T>>` do: the declaration's boundary parser takes a parser for `T` and hands it to the field's, so a recursive envelope parses from boundary input at every depth. A container or other non-composable type argument at such a field is still **TRULIC2052**. The proof tier refuses a recursive envelope. A claim can still receive a [bounded sample](#structural-folds).

Because type parameters are opaque in checks, a generic envelope's check contributes its verification obligations **once per declaration** (with `T` encoded as a single uninterpreted sort), not once per instantiation — the parametric-check rule and the once-per-declaration obligation rule are two sides of the same guarantee.

### 3.9.6 Working with Generic Types

A generic value takes its type arguments from its slot, its contents or a
later use ([§3.15](#315-type-inference)): `None` and `[]` need no annotation
where something pins them ([§3.15.3](#3153-let-bindings-typed-by-their-uses)).

A stored container can land at a generic case's resolved payload field under
the [coercion rules](#331-coercion-lattice-nominal-isolation). A payload
incompatibility can report `TRULIC2146`. This added stored-container admission follows aliases and declared traits;
it adds no width, case or Result-arm conversion. An unchanged Result element can remain inside
a List, Option or Map conversion; existing direct conversions still apply.
A list literal, a `List.Repeat` or a `Some(…)` written at the payload is no stored container: each
value in it lands on its own, so over an `Integer` `n`, `Bag.Of([n])` builds a `Bag<Decimal>`.
Checks on the target alias still
require proof or a clause that carries their rejection. Stored declared
instances follow [their type-argument rules](#398-constructing-generic-values).

A resolved `Integer` payload field is an `Integer` slot, so a plain integer
literal outside its range there is `TRULIC2054` at the literal
([§3.1](#31-primitives)). This holds when the construction spells the type
arguments, takes them from its slot or infers them, and in the positional and
the named form, a transition target included:
`Box<Integer>.Full(9223372036854775808)` and
`Box.Full { V: 9223372036854775808 }` are each one error, as at any other
`Integer` slot. A dropped match arm or table row is judged, as its other
checks are. The error does not hide a type error in the same statement.

**Host JSON.** At the [host boundary](#2-file-structure--modules), each Trulic
shape, entity, union, error, and standalone union or error case record ships a type-level boundary `JsonConverter` so default
`System.Text.Json.JsonSerializer` deserialization accepts exactly what the
boundary creation parser (`Parse`) accepts, raising `JsonException` with the
exact failing field path (`JsonException.Path`) on missing required fields,
`null` required fields, malformed values, or failed checks. This includes plain
shapes, generic records instantiated by the host (e.g. `Box<Line>`), and
standalone `Variants.<Case>` records of unions and errors. Host-owned DTO
members and host positions (root `null` on reference unions, nullable host DTO
properties, host `List<T>` elements, and generic record arguments closed to a
host DTO like `Box<HostDto>`) keep host JSON rules.

When `trulic.json` configures `{ "boundary": { "casing": "camel" } }`, both
boundary parsers and `JsonSerializer` use camelCase wire keys and camelCase
`ParseError.Path` segments (`TRULIC2198` rejects normalized collisions at both
fields; `TRULIC4022` rejects invalid config). Under the default `"pascal"`
setting, a host `JsonSerializerOptions.PropertyNamingPolicy` still applies to
direct record fields, and a host `JsonConverter<TUnion>` registered in
`JsonSerializerOptions.Converters` still overrides union fields while enforcing
non-nullness and exact error paths.

For a direct `Integer` field, the CLR `long` type's `NumberHandling` setting
takes precedence over the host options. For a `List<Integer>` field or a field
of nested lists over `Integer`, the innermost `TrulicList<long>` type's setting
takes precedence over the host options. `WriteAsString` quotes the decimal
digits. Integer values in map wire forms remain JSON numbers. Because records
now own type-level converters, customize integer formatting via
`JsonSerializerOptions.NumberHandling`, `DefaultJsonTypeInfoResolver` metadata
on `typeof(long)` / `typeof(TrulicList<long>)`, or a converter registered for
the record type.

A field whose parser reads a time value uses the same text rule in
`JsonSerializer`. This applies in a shape, an entity, an inline case, an
error case or a transition's `Command` record. An alias whose parser reads
its time base also uses the JSON form of that base. An `Instant` needs an
offset and writes in UTC. A generic case's bare `T` uses the time rule for
time arguments and the host's options for other arguments. Host-owned DTO
members follow the host's JSON rules. A host argument of `DateOnly` or
`TimeOnly` reads the text that a `Date` or a `Time` field reads
([§3.1](#31-primitives)). A legacy argument that holds a
civil time and an `Instant` still requires an offset for the instant.
Joined host work that inherits the generated JSON operation's context
uses the same civil-time rule until that operation returns.

Generated JSON support requires System.Text.Json 9.0.4 or later.
`Trulic.Runtime` owns the shared converters and stores up to two frozen
copies of each host `JsonSerializerOptions` instance. The copies preserve
host settings and share across generated modules. One adds exact number
converters. The other also adds time converters for arguments that use
the boundary's time rules.

An alias over an `Option`, such as `type MaybeAt: Option<Instant>`, writes
the inner value for `Some` or `null` for `None` and reads both forms back
through its checks in `Parse` and `JsonSerializer`. See
`TimeTextJsonBoundaryGridTests` for the host outcomes in other positions.

**Option<T> (Null Safety):** consumed by `match` — there is no `null`.

```trulic ignore
let maybeEmail: Option<Email> = Some("user@example.com")

match maybeEmail {
  Some(email) => // Use email here
  None => // Handle missing case
}
```

**Stored results and rejections.** A field, parameter or alias can hold an
existing `Result<T, E>`. A container such as `List<Result<T, E>>` can carry
those values, including as a function return. A stored result passes on
whole (§3.10). A Trulic body has no `Ok` or `Error` constructor.

A function with a body declares its success type and names its rejections
with `rejects`. Its `return` gives the success value. Use `reject` or a
`check … rejects` clause for a rejection. A call in a `map` callback must
handle a rejection there (§4.2). It does not collect results automatically.
See [§4.6](#46-typed-net-calls) for a rule and its .NET caller.

**List<T> (Collections):** the operations are the intrinsic members of §3.12.
`sum`, `count`, `min` and `max` are the aggregates; `fold` is the general form
for an accumulator none of them names.

A list literal preserves one owned element type when all elements agree.
An `Integer` and a `Decimal` infer `Decimal` in either order. Other known
different types require compatible elements or a compatible direct `List<T>`
target. For example, `[1, q]` where `q: Quantity` accepts `List<Quantity>` or
`List<Integer>`; that target selects alias validation or base unwrapping.
`TRULIC2121` names those exact choices only when all elements fit them. Unknown
elements remain untyped, and nested containers do not widen recursively.
The empty literal `[]` takes its element type from the slot it fills; where
no slot types it (§3.9.8), the typed empty list `List<T> { }` spells the
element, as `Map<K, V> { }` does for a map.

```trulic ignore
let orders: List<Order> = [Order.Draft, Order.Confirmed]
let emails = orders.map(o => o.CustomerEmail)
let draftOrders = orders.filter(o => o.Status == OrderStatus.Draft)
let totalItems = orders.sum(o => o.Items.Length)
let largeOrders = orders.count(o => o.Items.Length > 10)
let newest = orders.max(o => o.PlacedAt)   // Returns Option<Order> — None when empty
let totalWeight = weights.fold(0.0, (acc, w) => acc + w)  // the general form: a seed and a step over the accumulator and an element

// Accessing elements
let first = orders.FirstOrNone   // Returns Option<Order>
let second = orders.get(1)  // Returns Option<Order> — None when out of range
```

A list lookup uses a zero-based index. Like a map lookup, it gives `Some(value)`
for a hit and `None` for a miss. An empty list, a negative index and an index
at or above `Length` all give `None`. See §3.12 for the change from `xs[i]`.

**Set<T> (Sets)**

Write the element type even for an empty set, as in `Set<Integer> { }`.
A set keeps each value once. Two sets of the same type are equal if they
have the same members. Input order and duplicates do not affect equality.
A set keeps its element type. Operations on two sets require the same element
type. See §3.12 for the members.

`Set<String> { "x", "x", "a" }.Values` gives the list `["a", "x"]`.
Use this list to iterate or apply a selector. The C# type `TrulicSet<T>`
enumerates in the same order. A set field reads a JSON array, discards
duplicates and writes an array in ascending order. The proof model bounds the
`Length` of a set input from zero to 2,147,483,647. It does not describe
the elements or how an operation changes them. The sampler cannot draw a
set for a `forall` binding. Use concrete examples to check results.

**Map<K, V> (Dictionaries):** a map arrives from the host boundary or is
written in source as a literal, `Map<K, V> { "a": 1 }`. The empty literal
`Map<K, V> { }` seeds a `fold`. `get`/`containsKey` read a map, `set` returns a
copy with one key replaced or inserted, and `Keys`/`Values` read it back as a
`List` each, in ascending key order (§3.12). `Keys` and `Values` share one
order, so a key and its value stay aligned when read as two projections.
At the boundary a map is a JSON object, whose property names are text: a
key that is a scalar, or an alias over one, is its own text, and a key
that is a shape or a union is the JSON text of its own form (§3.5.3), so
a `Map<Point, String>` key is `{"X":1,"Y":2}`. `Parse` and `ParseInput`
read that text, a text in no such form is the parse error
`InvalidFormat` at the entry, and the JSON form of a union with type
cases writes that text, so such a map round-trips through it. A shape's
or an entity's field whose type holds a map (`Map<String, Integer>`,
`List<Map<…>>`, `Option<Map<…>>`) is written by the host's
`JsonSerializer` in that same form, an object keyed by each key's text with
each value in the form its parser reads, and read back through the field's
parser, so `JsonSerializer` and `Parse` agree on it. A generic shape's or
entity's map field is written in the same form: a value of a type parameter
(`Map<String, T>`) is written and read as the host's `JsonSerializer` writes
and reads the type argument, as it does a field of type `T`, except that a
number is read exactly and a type argument that is a time value, or an
`Option`, a `List` or a `Map` of time values and plain scalars, by the text rule
of `Parse`; a host type keeps the host's rule for the times it holds; `Parse` reads
it with the parser the caller passes for `T`. A type parameter is never a key,
since it orders nothing (`TRULIC2125`).

Use `m.containsKey(k)` for a key or `m.Entries.contains(row)` for an entry.
A map has no `contains` member (`TRULIC2122`).

Every set element, map key, `groupBy` key and one-argument `sort` key must be orderable.
Built-in runtime scalars are orderable except
`Bytes`; `Locale`, `DayOfWeek`, `Zone`, `CalendarDuration`, `Collation`, and
`ExternFault` are also orderless. A shape orders its fields lexicographically
in declaration order. A union orders its variants in declaration order, then
its payload fields recursively. Every nested field must be orderable. Entities,
traits, `List`, `Option`, `Map`, `Set`, a map's entry (§3.12), and `Result` are not
orderable. An `Option` takes the relational operators over a payload that
orders (§3.10), but it is not a map key or a `sort` key. Analysis reports
TRULIC2125 at the set element type, the map key or the `sort`, `min` or `max` selector and names the
first unsupported leaf. A generic type is judged with its concrete arguments; a bare type
parameter has no ordering constraint and is refused. A map literal accepts a
key expression because the explicit `Map<K, V>` constructor resolves it as a
key, not a shape field.

```trulic ignore
// `inventory` is a Map<Sku, Integer> parameter supplied by the host
let widgetStock = inventory.get("WIDGET-001")        // Returns Option<Integer>
let hasGadget = inventory.containsKey("GADGET-999")  // Returns Boolean
```

### 3.9.8 Constructing Generic Values

Generic values are constructed by their **variant constructors** and **literals**,
not by method-style factories:

- `Option<T>` — `Some(value)` and `None`.
- `List<T>` — the `[...]` literal (`[a, b, c]`, `[]`). `List.Repeat(item, count)`
  builds a list of `count` copies when the length is a runtime value (§3.12).
  In a slot with a declared type, the slot gives `T`: a `let` annotation, a
  parameter, a return type, a verify row value, a field, an element argument
  of an intrinsic such as `add`, or the other operand of `==`. The slot type
  can be an alias over a `List`. Each branch of a `?:` and each arm of a
  `match` in such a slot takes the slot type too, so
  `c ? xs : []` at a `List<Integer>` return compiles.
  When neither operand of `==` gives a type, §3.7.5 gives the rule.
  So `[None]` is a `List<Option<Integer>>` in such a slot, and
  `List.Repeat(0, 4)` is a `List<Integer>`. A list literal or `List.Repeat`
  seed takes the destination's list type. If the destination is a checked
  alias over that list, the outer alias checks the completed fold.
  Thus `xs.fold([], (acc, x) => acc.add(x))` at a
  `List<Integer>` return seeds a `List<Integer>`, and an item the step adds
  takes the slot's element, so over a `List<Decimal>` the same fold at a
  `List<Integer>` return is `TRULIC2115`. The empty literal `[]` in a
  position no slot types — the value of a `let` that states no type, or the
  seed of a `fold` whose result nothing declares — is `TRULIC2121` in code
  the host compiles; write the typed empty list `List<T> { }` there, as
  `List<Integer> { }`. A `None` seed takes the `Option` the fold fills the
  same way, so `xs.fold(None, (acc, x) => Some(x))` at an `Option<Bill>`
  return runs; a `None` no slot types, in the same two positions, is
  `TRULIC2149`. A seed at a `List` of a trait accumulates at that list, so
  `xs.fold([bill], (acc, x) => acc.add(card))` at a `List<Totalled>` runs
  when both shapes declare `Totalled`. A `verify … forall` row never reaches the host,
  so the same `[]` in one is not refused.
- `Result<T, E>` — see [§3.9.6](#396-working-with-generic-types) for stored results and [§4.1](#extern-functions) for extern returns.
- `Map<K, V>` — the `Map<K, V> { key: value }` literal. The empty form seeds a
  `fold` (§3.9.6). The type arguments may be left to the typing pass, as in
  `Map { "a": 1 }` (§3.15.7).
- A user-declared generic shape or entity — the construction may spell its
  type arguments, `Page<Product> { ... }`, or leave them to the typing pass,
  which takes them from the slot, the fields or a later use (§3.15). In a body,
  a verify row, an example value and inside another construction alike,
  `Page { ... }` is the instance its slot or fields give it; one that nothing
  pins is `TRULIC2157` at the construction. A value of one instance of a
  generic shape, entity or union fills a slot of another instance of the same
  declaration only when each type argument converts as a type argument does:
  it reads down its alias chain to its base, enters a union it is a case of,
  or widens as a number (#1480). The value is rebuilt at the slot's instance,
  a record field by field, a union by the variant or the case it holds, at a
  return, an argument, a field, a row's expected value and inside a `List`,
  an `Option`, a `Map` or another instance alike; a recursive declaration's
  rebuild calls itself. So a stored `Page<Qty>` fills a `Page<Integer>` slot,
  a `Box<Integer>` a `Box<Decimal>` slot, and a `Box<UserId>` a `Box<Choice>`
  slot over `union Choice(UserId, Integer)`. Nothing narrows: a
  `Page<Product>` at a `Page<Order>` slot, a `Page<Integer>` at a
  `Page<Qty>` slot (a type argument enters no alias) and a `Box<Count>` at a
  `Box<Money>` slot (an alias converts to no other alias) are each one
  `TRULIC2146` at the value, naming the argument that does not convert, and
  so is a `Some(Page<Product> { ... })` at an `Option<Page<Order>>` slot. Two
  instances of one declaration compare only at the same type arguments, so an
  `==` or `!=` between a `Page<Qty>` and a `Page<Integer>` is `TRULIC2146` in
  either order, bare or inside a `List`, an `Option` or a `Map`, and whether
  an operand is stored or built where it stands (`[q] == pages` for a
  `q: Page<Qty>` and a `pages: List<Page<Integer>>`); and so are two branches that give the
  two with no slot to state the type, a union's as a shape's, since branches
  join no two instances of one declaration. A rebuilt value at an alias with a check over the slot's
  instance runs the check, and owes its landing proof (`TRULIC3020`) as a
  value of the alias's own instance does. A member read through a value of an instantiation has
  the type its argument gives it: `p.Item` over `p: Page<Product>` is a
  `Product`, whether `p` is a parameter, a `let` or an example (#1206).
  A construction names the shape or entity it builds, never an alias over
  one: with `type ProductPage: Page<Product>`, `ProductPage { ... }` is
  `TRULIC2148`; write the alias call `ProductPage(Page<Product> { ... })`.
  A member read through the alias has the substituted type, so `p.Item` over
  `p: ProductPage` is a `Product` (#1209).
  An example of a generic declaration spells its type the same way (§8).

## 3.10 Optionality (The "Air Lock")

Trulic enforces a **Null-Free Fortress**. `null` is illegal in Trulic logic.

- **Type**: `Option<T>`
- **Variants**: `Some(T)`, `None`.
- **Host Mapping (Illustrative)**: Mapped to a C# `readonly struct Option<T>` that enforces explicit unwrapping.

**Two options order when their payloads order (#1148).** `<`, `<=`, `>` and
`>=` take two `Option` values of one payload type that orders. `None` is below
every `Some`, and two `Some` values order by their payloads. A nested `Option`
orders by the same rule, one layer at a time. `Some(5)` and `None` take the
type of the other operand, so `o < Some(5)` over an `Option<Integer>` orders two
`Option<Integer>` values. The constant must spell that payload, as a constant
at a slot does: `o < Some(1.5)` and `o < Some("x")` are `TRULIC2126`. With no
typed operand, `Some(1) < Some(2)` orders two `Option<Integer>` values, and an
ordering that gives no payload type at all, such as `None < None`, is
`TRULIC2126`. A `Some(…)` or `None` beside a value that is no `Option` is
`TRULIC2126` too. A payload orders when `a < b` over two values of it
is defined: a number, a `String`, `Instant`, `Duration`, `Date`, `Time` and
`LocalDateTime`, or an alias of one. Each other ordering of an `Option` is
`TRULIC2126`, and the message names the reason: a payload with no order (such
as `Bytes`, `Boolean`, `Uuid` or a shape), two different payload types (an
`Option<Integer>` and an `Option<Decimal>`), or an `Option` beside a value that
is no `Option`. Z3 encodes no `Option` order and refuses such a
claim (§6.9.2). A map key and a `sort` key are a different rule, and an
`Option` is not one (§3.9.6).

```trulic emit
module Docs.OptionOrder

pure EarlierDeadline(a: Option<Date>, b: Option<Date>): Boolean
{
  return a < b

  verify "no deadline comes first" {
    (None, Some("2026-01-01")) == true
    (Some("2026-01-02"), Some("2026-01-01")) == false
    (None, None) == false
  }
}
```

**A pattern over an alias of an `Option` (#1146).** A `Some` or `None` pattern
over a value typed by an alias of an `Option`, or by a chain of aliases, tests
the base `Option`. This is also true in a nested payload: over an
`Option<MaybeStatus>`, `Some(Some(Status.Draft))` matches. `Some(Some(_))`,
`Some(None)` and `None` together match every value of an
`Option<Option<T>>`, and an arm after them is unreachable (`TRULIC2049`). A
destructure of a variant whose field is named `Value` is not such a layer:
`Some(A { Value: v })` matches only the variant `A`.

**A guard proves that an `Option` holds a value (#1360).** `o.Value` throws
when `o` is `None`, a fault outside the closed defect set (§3.11). So
`o.Value` is legal only where a guard proves that `o` holds a value, and
elsewhere it is **`TRULIC2186`**: in a body, a `check`, a verify row and a
`forall` claim. A guard is a fact the division guard reads too (§4.8.3):
`o != None` or `o == Some(…)`, in an enclosing `if`, after an early return
(`if (o == None) { return … }`), in a function's earlier `check` (not a
shape's or an alias's, §4.8.3), on the left of `&&` (or
`o == None ||`), in a `?:` conditional, or in a claim's `where` filter. A
`let` over a guarded read carries the guard: after `let n = o`, `n` holds a
value too. A guard over one value proves nothing about another.

Under such a guard the value reads as its payload, with or without `.Value`.
A bare `o` fills a slot of the payload's type, an operand of an operator and
a receiver of a member, as `o.Value` does, and a member the payload answers
reads on the payload: under `s != None`, `s.Length` is `s.Value.Length`, and
`b.O.Length` and `s.contains("a")` read the same way, as does a field of the
payload (`i.L` over `i: Option<Inner>`, in a body or a shape's `check`); it
still fills an `Option` slot,
a comparison with `None`, `Some(…)` or another `Option`, and a `match`
subject as the `Option` itself. Where no slot types it, as in an unannotated
`let`, a list element or an input of a `match`, it stays the `Option` too, and
`o.Text` renders the `Option`, since `Text` is a member of the `Option`. A `Some(x)` arm reads the payload too. A `Result`
has no `.Value` at all, guarded or not: it is `TRULIC2186`, and a `Result`
passes on whole. `.Value` on an alias reads its base (§3.3.1): over
`type Maybe: Option<Integer>`, `m.Value` is the `Option<Integer>`.

```trulic emit
module Docs.OptionGuard

pure NextOrZero(o: Option<Integer>): Integer
{
  if (o == None) {
    return 0
  }
  return o + 1

  verify "the payload, one up" {
    (Some(3)) == 4
    (None) == 0
  }
}
```

When Z3 refuses a claim over an `Option`, the sampler can try `None` and `Some` (§6.10).
An encoder error, such as a guard that the encoder cannot translate, leaves the claim
`unverified` (`TRULIC3007`) without a sample (§6.9.2).

**Note**: See section 3.9 for comprehensive details on `Option<T>` as part of the generic type system.

Implicit stored-container conversions into checked alias elements require a
proof for each element. The current encoder refuses this route with TRULIC3020;
construct each checked element, proving its checks or handling its rejection,
before storing the container. This
applies to List and Option payloads and Map keys and values, including nesting
and an element that is itself an alias over a container. The alias over the
whole container that the value lands at owes the ordinary landing proof (§3.3).
See [ADR-0044](adr/0044-exact-rational-arithmetic.md#backend-encoding-resources).

## 3.11 Defects vs. Rejections (ADR-0009)

Trulic separates two disjoint failure categories:

- A **rejection** is a modeled domain outcome — a declared `rejects` kind,
  carried in `Result<T, E>`, demonstrated by verifications. Business rules
  ("order is empty", "amount is negative") are rejections.
- A **defect** is a programmer error surfaced by a partial operation. The defect
  category is **closed**: **checked Integer overflow, division by zero,
  out-of-bounds list updates, and unrepresentable explicit numeric conversion**
  ([ADR-0044](adr/0044-exact-rational-arithmetic.md)). A defect is never a domain outcome — you make it
  unreachable, you do not model it as a `rejects` kind. The list does not grow
  without a superseding ADR.

A failed alias check is not a defect. At a landing (§3.3) it is the alias's
rejection: the function rejects with it when its `rejects` clause carries it,
and otherwise the landing throws `AliasValidationException`, as a host
construction does.

The compiler rejects some unsafe operations. Others throw at runtime.

- Integer-only arithmetic is `checked`, so overflow **throws** rather than
  wrapping silently. Fractional arithmetic returns Rational; bounded storage
  requires an explicit exact conversion (§4.8). An unrepresentable conversion
  **throws** instead of rounding.
- A list update outside the bounds **throws** (§5.5). A list lookup at
  the same index gives `None` (§3.12).
- A divisor must be **provably non-zero at compile time** — an unguarded divisor
  is the compile error `TRULIC2053` (§4.8.3), so division by zero cannot reach
  runtime.

A [proven universal claim](#693-four-state-outcome) establishes defect-freedom over its domain.
For example, a proof of an arithmetic law also rules out overflow on those inputs.

**Note**: See section 3.9 for comprehensive details on `Result<T, E>` as part of the generic type system.

## 3.12 Collection Operations (Multi-Paradigm)

Trulic has **one** vocabulary for collection operations — there is no second
(LINQ) spelling of a member. These are pure operations that return new
collections or scalars; equality is structural. An unknown member call is an
analyzer error with a "did you mean" suggestion, not a silent alternate name.

**Note**: See section 3.9 for comprehensive details on `List<T>`, `Set<T>` and `Map<K, V>` as part of the generic type system.

The table below is the complete INTRINSIC member set, generated from the
compiler's `IntrinsicMemberCalls` and pinned against it — a new intrinsic that
is not documented here (or a documented one that is not implemented) fails the
build. The civil components of §3.1 are not intrinsics and are not listed here:
each hangs off one time type rather than applying to every receiver.

Two rows reach past collections. `Length` also counts a `String` in code
points, and `Text` is the invariant rendering of **any** value; §3.1.2
specifies both. They are listed here because this table is the whole intrinsic
member vocabulary, not because they are collection operations.

**A member that takes no argument is a value; a member that takes one is a
call** (#1249). A value is spelled in PascalCase and written without
parentheses, as a field is: `s.Length`, `xs.FirstOrNone`, `m.Keys`, `xs.Reverse`,
`d.StartOfMonth`. So `s.Length` in an expression and `String { Length: 0 }` in
a pattern (§4.7.6) are one spelling. A call is spelled in lowercase and always
takes parentheses: `xs.take(2)`, `xs.map(f)`, `d.daysUntil(e)`. The spelling
reads the same on a value and on a path, so `Holder.Sample.Items.FirstOrNone` is
`xs.FirstOrNone`.

- A value written as a call, `xs.FirstOrNone()`, is **`TRULIC2175`** (error,
  non-overridable), at the member. `trulic compile fix` drops the empty
  parentheses. A value given an argument, `xs.LastOrNone(1)`, keeps the report and
  gets no fix: what the argument was for is the author's to say.
- A value under its spelling before #1249, `s.length` or `xs.head()`, is
  `TRULIC2175` too, and `trulic compile fix` renames it: `s.length` becomes
  `s.Length` and `xs.reverse().head()` becomes `xs.Reverse.FirstOrNone`.
- A call written without parentheses is `TRULIC2120` on every receiver
  spelling, and the message names what the member takes: `xs.take` takes 1
  argument, and `a.daysUntil` takes a `Date`.

**A declaration's own member wins over a built-in member of the same name.** A
shape with a field `FirstOrNone` reads its field at `x.FirstOrNone`, a union with a case
`Text` builds the case at `Kind.Text("a")`, and an `is { Text: "a" }`
expectation over a value with a field `Text` reads the field. A function may
be named like a value member. A value is never called, so `FirstOrNone(xs)` and an
imported `L.FirstOrNone(xs)` call the function, and `xs.FirstOrNone()` beside a function
`FirstOrNone` is `TRULIC2175` naming the call `FirstOrNone(xs)` that reaches it.

The compiler reports `TRULIC2120` when `startsWith`, `endsWith`, `slice`,
`Trim`, `replace`, `join`, `LastOrNone`, `Distinct`, `Flatten`, or `remove` has a
wrong arity, call form, or element-equality contract, or a wrong receiver SHAPE
on a kind that carries the member. The diagnostic names the operation and the
offending type: `join` over a `List<Integer>` requires a `List<String>`, and
the message names `map(e => e.Text)` as the remedy. A member
that states its argument types per receiver kind (below) takes its argument
count from the same statement. A call with another count is `TRULIC2120`, and
the message names the member, the receiver kind and both counts: `xs.get(0, 1)`
over a `List` is `` `get` on a value of type `List` takes 1 argument, and this
call passes 2 ``. `slice` accepts numeric values that fill an `Integer` slot. `remove`
accepts values that fill the map's declared key slot and keeps sibling aliases
nominally distinct. `Distinct` refuses an element type for which §3.7.5 does
not declare equality.

The one-argument `sort(key)` selector result follows the recursive orderability
rule in §3.9.6, and so does the key of `min` and `max`. Analysis reports
TRULIC2125 at an unsupported selector. The `sort(key, Collation)` overload
instead requires a `String` selector and uses the supplied linguistic order.
A `sum` selector must return a number; analysis reports TRULIC2120 at one that
does not.

A `Zone` written as a `Zone.` path is the one receiver this table does not
describe. `Text` renders a zone. Every other member here is `TRULIC2110` on
that spelling. A `Zone`-typed VALUE receiver carries `Text` and nothing else,
so an intrinsic on one is `TRULIC2122`; any other member is `TRULIC2123`.
§3.1 states both.

**The Receiver column is the rule, not a hint.** A member written on a receiver
whose type this table does not give it to is **TRULIC2122**, at the call, naming
the receiver's type and what that type does carry — so `m.add(1)` over a `Map`
is refused in Trulic vocabulary rather than reaching the host compiler as
CS1061. The rule reads the receiver's type from the binder, so it judges a
receiver with no declared name too: `xs.FirstOrNone.Keys` over a `List<String>`,
`xs.Reverse.Keys` and `(c ? s : s).Keys` are `TRULIC2122`.
A receiver of a type this rule does not judge, such as a shape, stays `TRULIC2120`.
**An argument has the type the member takes on that receiver.** A
member that takes an argument and no callback states its argument types per
receiver kind, and an argument that does not fit them is **`TRULIC2132`**
(error, non-overridable), naming the member, the receiver kind, the type it
takes and the type it was given: `s.contains(1)` over a `String` is `` `contains`
on a `String` takes a `String` argument, and `1` has type `Integer` ``. A list
element, a map key and a map value take the receiver's own type arguments,
and an integer literal there takes the type of its slot (§3): `xs.add(1)` over
a `List<Decimal>` is legal. A container or a generic instance converts there as
at a declared slot (§3.3.1, §3.9.8): over a `List<List<Decimal>>`, `rows.add([n])`
holds an `Integer` `n` as a `Decimal`. A list written at a slot (a list literal, a
`List.Repeat` or an `add` to one) has the slot's element type, so an added item
lands there as an element of a literal does: at a `List<Decimal>`, `[n].add(1.5)`
holds an `Integer` `n` as a `Decimal`. Where another field infers the slot, as in
`Pair { A: [1.5], B: [n].add(d) }`, the item must fit the element type that the
list has by itself. A string literal at a slot of a scalar that a
string literal spells (§3.1) takes that scalar, as it does at a `let`:
`at.add("PT1H")` adds one hour, and `days.contains("2026-01-20")` over a
`List<Date>` tests that day (#1115). Only a bare literal spells
the scalar. A literal whose text names no value of the scalar, such as
`at.add("P1M")`, a `String` value, and a `+` of string literals, such as
`at.add("PT" + "1H")`, stay `TRULIC2132` at that slot.
`add` over an `Instant`, a `LocalDateTime`, a `Time` or a `Duration` takes a
`Duration` here; a member of the time table (§3.1), such as `in`, has its
argument judged by **`TRULIC2113`**. Two receivers have their own codes for the same
mistake: a `Bytes`
receiver is **TRULIC2118** (§3.1), and the CALL spelling of a time member on any
receiver is **TRULIC2111**, each naming what this code cannot. The column is
generated from the compiler's own receiver table, so it cannot document a member
a receiver does not have.

An intrinsic receiver the compiler cannot type is not judged by this table.
The closed member surface still refuses an undeclared member as `TRULIC2123`.
Declared fields count only when the emitted receiver is that declaration. A
shape, entity, union, error, or alias cannot use a built-in type name;
`TRULIC2003` refuses the declaration. The retained invalid declaration also
cannot reopen a static or value-member path; the first such hop is
`TRULIC2123`. An alias wrapper exposes its language-defined
`.Value`. An alias over a shape or an entity also exposes the fields of the
declaration it wraps (#1209), and a field of that declaration named `Value`
is the one `.Value` reads.
A carried intrinsic unwraps each alias hop before it applies the operation,
at any alias depth and from any receiver root. An alias is judged by the type it refines, and the
intrinsic refusal names both
— `'keys' is not a member of 'Email', an alias over 'String'`.

**The sequence members reach past `List`.** Almost every member the table below
gives to all three of `List`, `Map` and `String` walks a sequence, and it works
on the latter two because a string is a sequence of code points and a map a
sequence of entries, in ascending key order. `Length` is the one exception: it
COUNTS a sequence into an `Integer` rather than walking one. `take`, `drop` and
`Reverse` on a `String` each give a `String`, counted in code points as `Length`
counts it, so `"UTC".take(1)` is `"U"`. On a `Map`, `filter`, `sort`, `take`
and `drop` give a `List` of entries, `min` and `max` give an `Option` of an
entry, and `reduce` gives an entry.

**A string's element is a one-code-point `String`.** A callback over a `String`
receives each code point as a `String` of length 1, so a surrogate pair is one
element and `s.count(c => true)` equals `s.Length`. A member on the element is
judged as on any `String`: `s.all(c => c != " ")` compares two strings, and
`s.any(c => c.Keys.Length > 0)` is `TRULIC2122`.

**A map's element is an entry.** A callback over a `Map<K, V>` receives
an entry with two fields: `Key`, of type `K`, and `Value`, of type `V`. A member
on an entry is judged as on any value of its type, so `kv.Key.Length` is legal
over a `Map<String, Integer>` and `kv.Keys` is `TRULIC2122`. A rule that
judges or lowers a value judges an entry's field as a value of the field's
type (#1136). The bounded-integer range rule (`TRULIC2054`) does so in a
callback (#1150), and arithmetic over a field of a type parameter is
`TRULIC2089` (#1149). The whole entry is no value of either field's type
(#1143): at a scalar slot it is `TRULIC2115`, against a scalar at `==` it is
`TRULIC2116`, and a time member on it, or with it as the argument, is
`TRULIC2111` or `TRULIC2113`. A member other than `Key` and `Value`, such as
`kv.Year`, is `TRULIC2122`, and a literal arm over it is `TRULIC2101`. Over a `Map<String, Date>`, `kv.Value.in(zone)` is `TRULIC2111`,
`kv.Value + 1` is `TRULIC2107`, and
`kv.Value.plusClamping(CalendarDuration.Months(1)).Month` is an `Integer`.
Over a `Map<String, String>`, `kv.Value < "c"` orders two strings. A decision
table over an entry field declines its proof obligation. An entry is not
orderable (§3.9.6) and takes no relational operator, and arithmetic over an
entry, a negation included, is `TRULIC2117`. An entry declares no variants, so
a variant arm over one is `TRULIC2100`; match `kv.Value` instead. A user function takes the element
too: `s.any(c => c.IsA())` and `m.any(kv => kv.Key.IsA())` call `IsA` on a
`String`.

**Pass an entry to a helper.** `m.Entries` gives a `List<MapEntry<K, V>>`
in the same key order as `m.Keys` and `m.Values`. A helper can take or return
the entry itself. The name `Entry` remains available for a domain type.
A C# caller uses `KeyValuePair<K, V>`. A JSON object has fields `Key` and
`Value`. The `Text` of an entry uses the map's `key: value` form.

In a concrete example a singleton map gives its sole entry through `reduce`.
For a map that can be empty, handle both cases of `m.Entries.FirstOrNone`.

```trulic emit
module Docs.MapEntries

pure Code(row: MapEntry<String, Integer>): String {
  return row.Key

  verify "the product code" { (Map { "tea": 3 }.reduce((first, _) => first)) == "tea" }
}

/// The key of the largest value, or "" for an empty map.
pure Largest(m: Map<String, Integer>): String
{
  return match m.max(kv => kv.Value) {
    Some(kv) => Code(kv)
    None => ""
  }

  verify "the key of the largest value" {
    (Map<String, Integer> { "a": 3, "b": 7 }) == "b"
  }
  verify "an empty map" {
    (Map<String, Integer> { }) == ""
  }
}
```

**A callback over an untyped receiver has no Trulic value to match on.** When
no rule types the receiver of a call, its callback parameter has no type, so
a `match` over that parameter answers to no union: a variant arm there is
refused with **`TRULIC2124`** (error, non-overridable), naming the parameter.
The sibling code `TRULIC2100` covers a subject whose type declares no such
variant, an entry included.

**`TRULIC2122` refuses these members** (Decision #1098). On a `String` it
refuses `FirstOrNone`, `filter`, `sort`, `map`, `min` and `max`; on a
`Map`, `FirstOrNone` and `Reverse`, on a value and on a path. A `Map`
takes no `contains` either. Test a key with `containsKey`. Over a `List`, `FirstOrNone`
and `LastOrNone` give an `Option` of the element, so the member after one is
judged over that `Option`.


| Member | Receiver | Meaning |
| :----- | :------- | :------ |
| `Distinct` | List | Keep the first of each element under declared equality (§3.7.5), in first-occurrence order → `List<T>`; written `x.Distinct` |
| `Entries` | Map | All key-value pairs in ascending key order → `List<MapEntry<K, V>>` |
| `FirstOrNone` | List | First element → `Option<T>`. An empty list returns `None` |
| `Flatten` | List | Collapse exactly one level in outer-then-inner order → `List<T>`; terminates by the finite outer and inner lengths |
| `IsAsciiDigit` | String | Exactly one of `0` through `9` → `Boolean` |
| `IsAsciiHexDigit` | String | Exactly one ASCII digit or letter from `A` through `F` or `a` through `f` → `Boolean` |
| `IsAsciiLetter` | String | Exactly one letter from `A` through `Z` or `a` through `z` → `Boolean` |
| `IsAsciiLetterOrDigit` | String | Exactly one ASCII letter or digit → `Boolean` |
| `Keys` | Map | The keys, in ascending key order → `List<K>`; string keys by code point (§3.1.2) |
| `LastOrNone` | List | Final element → `Option<T>`; an empty list returns `None` |
| `Length` | Bytes / List / Map / Set / String | Code-point count (String, §3.1.2) / element count (List or Set) / entry count (Map) / byte count (Bytes) → `Integer`; written `x.Length` |
| `Reverse` | Bytes / List / String | Elements, or bytes, in the opposite order → the receiver's own type (a `String` counted in code points); composes with `sort` for descending rank, which a negated key cannot give a `String` or `Date` |
| `Text` | Any value | Invariant rendering → `String`, a function of the value alone (§3.1.2); written `x.Text` |
| `Trim` | String | Remove the Unicode `White_Space` code points at both ends → `String`; the language states the 25-code-point set, not the host (§3.1.2); written `x.Trim` |
| `Values` | Map / Set | Map values in ascending key order → `List<V>`. Set elements in ascending order → `List<T>`. |
| `add` | Duration / Instant / List / LocalDateTime / Set / Time | Include an element once in a new set. Append an element to a list, returning a new list — a map inserts with `set`; on a time value or a `Duration`, the same value shifted by a `Duration`, lowered to the host's own `Add`, so what happens at the edge of the host type is the host's and no Trulic rule owns it — a `Time` wraps and the other three throw (§3.1) |
| `all` | List / Map / String | Every element matches a predicate → `Boolean` |
| `any` | List / Map / String | Some element matches a predicate → `Boolean` |
| `at` | LocalDateTime | The instant a civil label names in an explicit `Zone` → `Instant`; REJECTS `SkippedByDaylightSaving` and `AmbiguousByDaylightSaving`, because a gap label never happened and an overlap label happened twice (ADR-0029) |
| `atEarlier` | LocalDateTime | The EARLIER instant a civil label could name in an explicit `Zone` → `Instant`; total, and equal to `atLater` wherever the label is neither skipped nor ambiguous (ADR-0029) |
| `atLater` | LocalDateTime | The LATER instant a civil label could name in an explicit `Zone` → `Instant`; total, and the mirror of `atEarlier` (ADR-0029) |
| `calendarDurationUntil` | Date / LocalDateTime | The span of whole months and left-over days from the receiver to the argument → `CalendarDuration`; the span `plusClamping` takes the receiver to the argument's DATE by — a span carries no time of day, so a `LocalDateTime` round trip keeps the receiver's clock (ADR-0029) |
| `concat` | List | Append the other list in order and keep duplicates → `List<T>` |
| `contains` | Bytes / List / Set / String | Element-membership test (List or Set) / ordinal substring test (String, §3.1.2) / byte-membership test (Bytes) → `Boolean`; a `Map` tests a key with `containsKey` (§3.9.6) |
| `containsKey` | Map | Key-presence test → `Boolean` |
| `count` | List / Map / String | Number of elements matching a predicate → `Integer` |
| `daysUntil` | Date | The count of calendar days from the receiver to the argument → `Integer`; total and exact, negative when the argument is earlier, and the proof tier discharges it (ADR-0029) |
| `drop` | Bytes / List / Map / String | Every element, or byte, after the first `n` → the receiver's own type for a `List`, a `Bytes` and a `String` (counted in code points), a `List` of entries for a `Map`; total — a count past the length keeps none, a non-positive one keeps all |
| `endsWith` | String | Ordinal suffix test → `Boolean`; an empty suffix matches (§3.1.2) |
| `equalsIgnoringCase` | String | Equality of the two `toUpper(Locale.Invariant)` mappings → `Boolean`; a case mapping, not a case fold (§3.1.2) |
| `except` | Set | The elements of the first set that the second lacks → `Set<T>` |
| `filter` | List / Map | Keep elements matching a predicate → `List<T>`, or a `List` of entries over a `Map` |
| `fold` | List / Map / String | Left fold with a seed → scalar |
| `get` | Bytes / List / Map | Look up an index / key / byte position → `Option<T>` / `Option<V>` / `Option<Integer>` (0..255) |
| `groupBy` | List | One list per orderable selector result → `Map<K, List<T>>`. Each list keeps input order. |
| `in` | Instant | The civil label an instant carries in an explicit `Zone` → `LocalDateTime`; total, and the components then hang off `Date` and `Time` (ADR-0029) |
| `indexOf` | List / String | First zero-based position → `Option<Integer>`. Use declared equality for elements and ordinal substring search for text. Count code points. An empty substring matches at zero. No match gives `None`. |
| `intersect` | Set | The elements in both sets → `Set<T>` |
| `isSubsetOf` | Set | Each element of the first set occurs in the second → `Boolean`. The empty set is a subset of every set. |
| `join` | List | Concatenate the parts of a `List<String>` with a separator between each two → `String`; an empty part keeps its place, and an empty list joins to `""` (§3.1.2) |
| `map` | List / Map | Transform each element → `List<R>` of the results |
| `max` | List / Map | The first element with the highest key → `Option<T>` over a `List`, an `Option` of an entry over a `Map`; `None` when empty, and the key orders as a `sort` key does (§3.12) |
| `min` | List / Map | The first element with the lowest key → `Option<T>` over a `List`, an `Option` of an entry over a `Map`; `None` when empty, and the key orders as a `sort` key does (§3.12) |
| `mod` | Integer | Euclidean modulo in `0 <= r < abs(d)` → `Integer`; requires a provably nonzero divisor (`TRULIC2053`), totalizes `d == -1` to `0` (§4.8) |
| `plus` | Date / LocalDateTime | The calendar day a `CalendarDuration` shifts the receiver to → the receiver's own type; months first and days after, and it REJECTS `NoSuchDayInMonth` when the shifted month is shorter than the day the receiver names (ADR-0029) |
| `plusClamping` | Date / LocalDateTime | The same shift with a missing day taken back to the last day the shifted month has → the receiver's own type; total, so 31 January plus one month is 28 or 29 February (ADR-0029) |
| `reduce` | List / Map / String | Left fold without a seed → an element (an entry over a `Map`) |
| `rem` | Integer | Truncated remainder with the sign of the dividend → `Integer`; requires a provably nonzero divisor (`TRULIC2053`), totalizes `d == -1` to `0` (§4.8) |
| `remove` | Map / Set | Return a new map without the key or a new set without the element. An absent key or element leaves the result unchanged. |
| `replace` | String | Replace every ordinal occurrence of `old` with `new`, left to right and without overlap → `String`; an empty `old` returns the receiver unchanged (§3.1.2) |
| `set` | List / Map | Replace at an index / key, returning a new collection — a List index must exist (out-of-range throws, §3.11); an absent Map key inserts |
| `slice` | String | At most `count` code points from `start` → `String`; both bounds clamp (§3.1.2) |
| `sort` | List / Map | Stable ascending order by a key selector → `List<T>`, or a `List` of entries over a `Map`; string keys by code point, while `sort(key, Collation)` uses the supplied linguistic order (§3.1.2, ADR-0034) |
| `split` | String | Split on an ordinal separator; keeps empty parts → `List<String>` (§3.1.2) |
| `startsWith` | String | Ordinal prefix test → `Boolean`; an empty prefix matches (§3.1.2) |
| `sum` | List / Map / String | Total of a numeric selector → `Integer` for a whole-number selector, `Rational` for a fractional one; an empty sequence totals to zero, and an `Integer` total overflows as `Integer` arithmetic does (§3.11) |
| `take` | Bytes / List / Map / String | First `n` elements, or bytes → the receiver's own type for a `List`, a `Bytes` and a `String` (counted in code points), a `List` of entries for a `Map`; total — a count past the length keeps all of it, a non-positive one keeps none |
| `toDecimalExact` | Decimal / Integer / Rational | Exact Decimal representation; fails when the value has no bounded Decimal representation (§4.8) |
| `toIntegerExact` | Decimal / Integer / Rational | Exact Integer representation; fails for a fraction or an out-of-range value (§4.8) |
| `toLower` | String | Lowercase mapping under an explicit `Locale` → `String`; a case mapping, not a case fold (§3.1.2) |
| `toUpper` | String | Uppercase mapping under an explicit `Locale` → `String`; a case mapping, not a case fold (§3.1.2) |
| `union` | Set | The elements in either set, each once → `Set<T>` |
| `zip` | List | `a.zip(b, (x, y) => …)` → `Option<List<R>>`. Pair corresponding elements in order. Unequal lengths give `None` before the selector runs. Two empty lists give `Some([])`. |

| Call | Result |
| :--- | :----- |
| `List.Range(start, count)` | `Option<List<Integer>>`. Start at `start` and add one per item. A nonpositive count gives `Some([])`. More than 1,000,000 items or an integer overflow gives `None`. |
| `Integer.tryParse(text)` | `Option<Integer>`. Accept an optional `+` or `-` and one or more ASCII digits. |
| `Decimal.tryParse(text)` | `Option<Decimal>`. Accept the same syntax and an optional `.` followed by one or more ASCII digits. |

Both parsers give `None` for whitespace, separators, exponents, overflow or a
value that needs rounding. Extra trailing zeros in a fraction do not change
the value. For example, `Decimal.tryParse("+2.50")` gives `Some(2.50)`.

For a built-in member, `TRULIC2175` names the replacement. `trulic compile fix`
changes `exists` and `some` to `any`, and `every` and `forall` to `all`.
It changes `Head` to `FirstOrNone` and `Last` to `LastOrNone` on lists.
It keeps user declarations, their calls and `verify … forall` intact.

**Reaching an element.** `xs.FirstOrNone` and `xs.LastOrNone` return an
`Option`. For the first match, use `xs.filter(p).FirstOrNone`. For a position
the rule computes, use `xs.get(i)`.

A direct read such as `xs[i]` gives **TRULIC2213** at the opening bracket.
Use `.get(i)` and handle `Some` and `None`, or return the `Option` to the caller.
Only the author knows what a missing element means. `trulic compile fix`
leaves the read intact. See [ADR-0078](adr/0078-list-lookups-return-an-option.md).

Where the rule picks by a key, `min(k)` or `max(k)` gives the first element with the lowest or highest
key, ties to the first in sequence order, without sorting the list; `FirstOrNone`
after a `filter` is for a rule where the list's own order is the fact. A count
is `count(p)`, which walks the sequence once; `.Length` is the size of the
whole list. A total of one selector is `sum`; a running value that each element
may or may not change is a `fold`, `xs.fold(seed, (acc, x) => …)`.
`examples/CourierDispatch.trulic` takes the nearest courier with `filter` and
`min`, the first free one in queue order with `filter` and `FirstOrNone`, and the room
left in a van with a `fold`.

**Callbacks.** A callback is a lambda: a head, `=>` and a body. The head
names one parameter bare, `x => …`, or several in parentheses,
`(acc, x) => …`. `(x) => …` is legal too, and `trulic compile fix` writes it
`x => …`. `fold` and `reduce` pass the accumulator and an element, so their
callback takes two parameters. Every other operation passes one element. A
callback with another count is **`TRULIC2120`**, and the message names the head
to write. Any other value there is **`TRULIC2120`** too: the name of a function
is not a callback, so write `x => Twice(x)` for `Twice`. A lambda where a value
goes, such as the argument of a function, is the same error. `_` names a parameter that the body does not read, and it can repeat;
a body that reads `_` from a head that repeats it is **`TRULIC1001`**. Another
name written twice in one head is **`TRULIC1001`**. A lambda cannot
return another lambda: the curried `acc => x => …` is `TRULIC1001`, and its
help names `(acc, x) => …`.

A body is an expression, or a block in braces. A block holds `let`, `if`,
`match` and `return` statements under the rules of a function body (§4.2).
Every path ends with `return`, else **`TRULIC2185`** at the lambda. A `let`
that the block does not read is `TRULIC2203`, and an `if` narrows the paths
after it as it does in a function. A `return` leaves the lambda, not the
function, also from inside a `match` arm. The lambda's value is the join of
the values that its `return` statements give. A body cannot `reject` or `emit`
(**`TRULIC2139`**, §4.3): the callback runs once per element, or not at all,
so it has no channel for the effect. A landing inside a body throws (§3.3).

```trulic emit
module Docs.Callbacks

pure Labels(sizes: List<Integer>, cut: Integer): List<String>
{
  return sizes.map(s => {
    if (s < cut) {
      return "small"
    }
    return "large"
  })

  verify "labels" {
    ([1, 9], 5) == ["small", "large"]
  }
}

pure Spare(loads: List<Integer>, room: Integer): Integer
{
  return loads.fold(room, (left, load) => load <= left ? left - load : left)

  verify "spare" {
    ([3, 9, 2], 10) == 5
  }
}
```

For `xs.filter(p).Length`, **TRULIC6008** suggests `xs.count(p)`. This
advice applies to the built-in `filter` on lists and maps outside verification
rows. It applies only when `Length` follows the call directly.
See the [severity rules](diagnostics.md#range-contract).

**Aggregates.** `sum`, `count`, `min` and `max` each take one selector and
need no seed. `sum` totals the selector into `Integer` for a whole-number
selector and into `Rational` for a Decimal or Rational one; an alias totals as
its base, and a selector that returns no number is refused (TRULIC2120). A
`count` predicate returns `Boolean`, as a `filter` predicate does, and analysis
reports TRULIC2120 at one that does not, as it does at a call that passes the
wrong number of arguments to any collection member. An empty sequence sums and
counts to zero. `min` and `max` return the first
element whose key is lowest or highest, as `Option<T>`: `None` when the
sequence is empty, and the first of equal keys in sequence order. The key
orders as a `sort` key does — a `String` key by code point (§3.1.2) — and
analysis reports TRULIC2125 at an unorderable key. A `verify … forall`
that reaches an aggregate is refused by name, as one that reaches `fold` is
(§6.9.2).

**Proof limits.** The proof tier declines `Entries`, `concat`, `groupBy`,
`zip`, both `indexOf` operations, `List.Range`, the ASCII tests and both
`tryParse` operations. Examples still run. A claim can receive sample
evidence when its inputs have generators (§6.10). See
[ADR-0139](adr/0139-collection-and-text-operations.md).

**Count-driven construction**: `List.Repeat(item, count)` builds a list of `count` copies of `item` (empty for a non-positive count) — the bounded companion to the `[...]` literal when the length is a runtime value, e.g. equal allocation weights. `List.Repeat(item, 0)` also serves as the typed empty seed for a `.fold`, since a bare `[]` cannot infer its element type.

## 3.13 Iteration (Bounded)

Iteration is expressed through the bounded collection intrinsics (§3.12) —
`map`, `filter`, `fold`, `reduce`, the aggregates `sum`, `count`, `min` and
`max`, and the bounded truncations `take`, `drop` and `Reverse` — which
terminate by collection length, plus the compiler-
controlled folds of `transitions`. Unbounded
`while` loops do not exist, so every iteration is tied to a known size and every
function provably terminates (§4).

`take` and `drop` are **total**: a count past the length keeps the whole
sequence or none of it, and a non-positive count keeps none or all. Neither can
produce a defect, so both fit the termination argument above with no new proof
obligation. §3.12's table is the authority on which receivers carry them; on a
`List`, a `Bytes` and a `String` the result is the receiver's own type, and on a
`Map` it is a `List` of entries, which §3.12 states.

## 3.14 Read Models

A read model folds a stream of events into a record. This extends Trulic's correctness guarantees from write-side transitions to read-side aggregation: the fold is written, checked and verified in the same module as the events.

### Problem

While Trulic enforces correctness on the write side through transitions and validation, read-side logic (dashboards, reports) traditionally lives in the host language, creating:

- **Logic Drift**: Domain concepts exist in both Trulic and SQL/C#
- **Unverified Aggregation**: Event handling is error-prone without type safety
- **Governance Leakage**: Tags like `@PII` don't propagate to read models

### Solution: a Shape That Handles Its Events

A read model is a shape's `transitions` block that takes the event union's facts in a group headed by its name (§3.6.1, Facts and A read model). The block governs the whole record, so every arrow starts from `_` and names no target:

1. `init { … }` seeds the record
2. each event variant is a fact, `Variant evt: _ => with { … }`, or `_ => unchanged`
3. a `with` reads the record's fields by name and the event through its binding

```trulic ignore
shape UserDashboard {
  UserId: Uuid
  TotalSpend: Money
  LastActive: Option<Instant>

  transitions {
    init { UserId: Uuid.Empty, TotalSpend: 0.USD, LastActive: None }

    OrderEvent {
      OrderPlaced evt: _ => with {
        TotalSpend: TotalSpend + evt.Total
        LastActive: Some(evt.Timestamp)
      }
      OrderRefunded evt: _ => with { TotalSpend: TotalSpend - evt.Amount }
    }
  }
}
```

### Semantics

**Completeness**: every variant of the event union needs an arrow with no `when` guard, so no event is silently ignored; a variant without one is `TRULIC2029` (error). `Variant: _ => unchanged` covers an event the read model does not change.

**Total Purity**: a fact reads the record and its event, calls no capability, and has no side effects, so a replay is deterministic.

**Host Mapping**: the generated `<Name>Transitions` class exposes `Initial`, `Apply(state, event)` and `Replay(events)`.

### The Error Channel

A fact is total by default. A fact that derives a failure from the stream opts in with its own `check … rejects E.Member`, and the error its first check rejects with becomes the group's: the union the check names, or the declared error of the value it reads (§3.6.1, Facts, rule 3). A `check` that names no error and reads no value (`rejects Member`) is `TRULIC2095`. Totality is what makes "what is the state now" answerable: by the time an event exists it is a fact, and validation belongs in the domain functions that ran before it was committed.

```trulic ignore
error LedgerError {
  PaymentBeforeSubmission(OrderId: Uuid)
}

shape PaymentLedger {
  Submitted: Boolean
  Received: Money

  transitions {
    init { Submitted: false, Received: 0.00 }

    OrderEvent {
      OrderSubmitted: _ => with { Submitted: true }
      PaymentCaptured evt: _ => with { Received: Received + evt.Amount }
        check Submitted rejects LedgerError.PaymentBeforeSubmission { OrderId: evt.OrderId }
      InventoryReserved: _ => unchanged
    }
  }
}
```

**Fold type**: when a fact's `check` rejects into `E`, `Replay` returns `Result<State, E>`.
`Apply` uses the same error type. Its success type also accounts for [events and creation](#keyed-facts-and-transactions).

**Short-circuit replay**: replay stops at the first rejection. The events after it are **never applied** and the read model is not advanced — the replay yields the error, not a partially-folded state. A partial view is not a view.

**Closed set.** A fact group's first check determines its error union. A check that rejects from another union reports `TRULIC3004`, an error. A variant that no fact rejects reports `TRULIC3003`, an error by default. A check that reads an error value can reject with any member of that error. Give groups with different sets of rejection kinds separate errors.

**Verification obligations**: a fact that changes the record owes a row of facts that takes it, and each rejection a `check` names owes a `rejects` row (§3.6.1, Facts, rule 7):

```trulic ignore
verify "a capture before submission aborts the replay" {
  [
    OrderEvent.PaymentCaptured { OrderId: "…", Amount: 12.50, At: "…" },
    OrderEvent.PaymentCaptured { OrderId: "…", Amount: 99.00, At: "…" },
  ] rejects LedgerError.PaymentBeforeSubmission
}
```

### Benefits

This completes the CQRS loop within Trulic:

| Side                    | Responsibility               |
| ----------------------- | ---------------------------- |
| **Transitions (Write)** | Produce events (Validation)  |
| **Read models (Read)**  | Consume events (Aggregation) |

Benefits:

- Logic reuse across write and read sides
- Zero-database testing of read models
- Governance continuity across data lifecycle

For a complete example, see `examples/EventsAndProjections.trulic`.

## 3.15 Type Inference

The compiler types every value of a module once, in one typing pass, before
any other rule reads a type (#1241). Every later reader, from the slot rules
to the emitter, takes that pass's answer rather than working one out again.

The pass is bidirectional, in the sense of local type inference [1, 2]. A
value is either *synthesized*, when its type follows from the value alone
(a literal, a parameter, a call to a declared function), or *checked*
against the type of the slot it fills (a parameter, a field, a return, a
verify row's expected side). A value that only a slot can type takes the
slot's type:

```trulic emit
module Docs.Inference

// `[]` takes `List<Integer>` from the return.
pure Empty(): List<Integer>
{
  return []

  verify "empty" {
    () == []
  }
}

// `None` takes `Option<Integer>` from the other branch.
pure Pick(c: Boolean, n: Integer): Option<Integer>
{
  let picked = c ? Some(n) : None
  return picked

  verify "picks" {
    (true, 3) == Some(3)
    (false, 3) == None
  }
}
```

- **Let bindings** take the type of their value. A `let` that names a type
  checks its value against it.
- **Branches.** A `?:`, or a `match` used as a value, has the type its
  results join at. A result with no type of its own (`None`, `[]`, a list of
  them) is typed again at that join, so the order of the branches does not
  matter.
- **Numbers join at the wider type.** An `Integer` beside a `Decimal` joins
  at `Decimal`. The join reaches through `Option`, and through a list or map
  the branch builds: `p ? [1] : [1.5]` is a `List<Rational>` and
  `p ? Map { "a": 1 } : Map { "a": 1.5 }` a
  `Map<String, Rational>`, since each item or value lands at the wider
  element. A stored list or map converts its elements one by one, so two
  stored ones of different numbers join at the wider (§3.6).
- **Callbacks and payloads.** A lambda passed to a collection operation, a
  variant payload and an intrinsic's argument are checked against the slot
  the callee declares.
- **Variants of a generic union** take their type arguments from the slot
  they fill (a return, a parameter, either side of a verify row), or else
  from their payload [1]. In a function that returns `Box<Integer>`,
  `Box.Full(1)` and `Box.Empty` are `Box<Integer>`, and `let b = Box.Full(n)`
  with `n: Integer` is one too. Where nothing pins them, write them on the
  union, as `Box<Integer>.Empty` or `Box<Integer>.Full(2)`. A variant that
  nothing pins is `TRULIC2157` at the variant, naming the parameter and the
  spelling to write. The brace form pins them the same way, reading its
  fields by name: with `union Pair<A, B> { Neither  Both(X: A, Y: B) }`,
  `let p = Pair.Both { X: n, Y: "x" }` is a `Pair<Integer, String>`.
  In a brace variant, a fixed field names none of the union's type parameters
  in its declared type. It gives its value the declared slot while the compiler
  infers the type arguments. For example, `Tag: Choice` gives each branch of a
  `?:` at `Tag` the `Choice` slot (§3.3.1). A payload is
  checked against the instance's fields, as a variant of a union
  that is not generic is checked against its declared ones: `Full("x")` or
  `Full { V: "x" }` at a `Box<Integer>` is `TRULIC2115`, and a declared
  value there is `TRULIC2147`. A payload that pins the instance itself is
  checked against it too: where one field names a parameter twice, an
  argument that gives it two types is `TRULIC2146` at the argument, naming
  both. A hole (`[]`, `None`, `Map { }`) in a field that names a type parameter
  takes its slot from the instance.
- **Constructions of a generic shape or entity** take their type arguments
  the same way: from the slot, from their fields' values, or from a later
  use of the `let` they are bound to (§3.15.3). With
  `shape Page<T> { Item: T }`, `return Page { Item: p }` in a function that
  returns `Page<Product>` is a `Page<Product>`, and so is
  `let page = Page { Item: p }` with `p: Product`. A type argument that
  nothing pins, as in `Page { Item: None }`, is `TRULIC2157` at the
  construction, naming the parameter and the spelling to write,
  `Page<…> { … }`.
- **Constructions that name no type.** `{ Amount: 10, Currency: "SEK" }`
  builds the shape or entity of the slot it fills (§3.15.11).

### 3.15.1 The conversion lattice

A value fills a slot of another type only through one step of the
conversion lattice, which `ConversionLatticePolicy.trulic` states as a
verified Trulic policy:

| Step | When |
|------|------|
| Identity | The two are one type. |
| Widen | Integer fills Decimal or Rational; Decimal fills Rational. |
| ToBase | The slot is a type along the value's alias chain. |
| ToAlias | The slot is an alias over the value's type: the alias checks the value. |
| ToTrait | The slot is a trait the value's shape or entity declares. |
| ToCase | The slot is a union with a case of the value's own type, or with one case the value reaches in one of the steps above (§3.5.3). An element of a stored container enters only the case of its own type or one it reaches by ToBase; the scalar payload of a stored `Option` is a whole value, and enters as one. |
| Refused | Nothing above. |

Nothing implicitly narrows. Explicit exact representation methods check that the destination can hold the value (§4.8).

Branches that no slot types join at the least upper bound of their types
over this lattice. A `LocalDateTime` beside an `Instant` has no join, since the
lattice has no step between them: the host's conversion would read the
machine's zone. Such a branch is `TRULIC2115`, and the message names the
zone to supply with `.at(zone)` or `.in(zone)` (#835).

### 3.15.2 When a type cannot be inferred

A value the pass cannot type is an error, `TRULIC2157`, never a guess. The
error is at the value that causes it, once: a value built of an untyped
value, or a name bound to one, adds no error of its own, and a value that
another rule already refuses adds none. Another rule's error answers only
for what reads it, the statement it is in and each `let` whose name the
value reads, so an untyped value elsewhere in the same body is still its
own error. The message names the cause:

```text
error TRULIC2157: the type of `"ABC"[0]` cannot be inferred here
error TRULIC2157: `Whatever` names nothing here
error TRULIC2157: `Integer` names a type, not a value
error TRULIC2157: `xs` is a value, and only a function can be called
error TRULIC2157: the branches of this `if` share no type
error TRULIC2157: the state of `Counter` has no type: declare `shape Counter` with its fields
error TRULIC2157: `E.Neg` carries a payload, so it is no value on its own: write `E.Neg(…)`
error TRULIC2157: the type of `Held { N: 1 }` cannot be inferred here: `Held` is a case of `P.Lib.Status`, which the import list of `P.Lib` leaves out; add `Status` to the list of `P.Lib`
```

A variant with fields, written without them, is no value. That holds in a
body and wherever a rejection is built: a `check … rejects`, a `reject`
and an `otherwise rejects`. For a variant of two or more fields, the
message writes the payload by name (`E.Range { Lo: …, Hi: … }`). A
`rejects` row builds no value, so it may name the member alone (§6.1.3).
[§4.2](#42-signature--return-types) states which member a bare rejection head
names.

A comparison pattern compares with a constant. An operand that is not a
literal, a constant, or arithmetic over them is `TRULIC2158`, since the arm
cannot be checked or lowered:

```trulic fails TRULIC2158
module Docs.PatternOperand

pure Above(n: Integer, k: Integer): Integer
{
  // error TRULIC2158: a pattern compares with a constant, and `k` is not one
  return match n {
    > k => 1
    _ => 0
  }

  verify "above" {
    (2, 1) == 1
    (1, 2) == 0
  }
}
```

Write the comparison as a guard instead: `_ when n > k => 1`.

A field pattern reads a field the subject declares: a shape's or an entity's
field, or a variant's payload field. Over a built-in scalar it reads a member
the language declares on that scalar, with the meaning the member has in an
expression: `String { Length: 4 }` counts code points as `s.Length` does
(§4.7.6). A host member the language does not declare is `TRULIC2123` at the
field, and the message names the members the pattern can read:

```trulic fails TRULIC2123
module Docs.HostMemberPattern

pure Versioned(u: Uuid): Integer
{
  // error TRULIC2123: a pattern over a `Uuid` reads no member `Variant`; it reads `Text`
  return match u {
    Uuid { Variant: 1 } => 1
    _ => 0
  }

  verify "versioned" {
    ("6f9619ff-8b86-d011-b42d-00cf4fc964ff") == 1
  }
}
```

### 3.15.3 Let bindings typed by their uses

A `let` over a whole-number constant is an `Integer` (#1211), so
`let m = 2147483647; let big = m + 1` is `2147483648` in the program and in
the proof alike. A `let` over any other value takes the type of its value.

A value with a hole in its type, the element of `[]`, the payload of
`None`, or the type argument of a generic variant, takes the one type the
uses of the `let` in the body give it, as the unification of [3] does
within one body. A use gives a type as a slot it fills, as the item an
`add` appends, or as the other operand of `==` or `!=`:

```trulic emit
module Docs.LetUses

pure Tags(name: String): List<String>
{
  let tags = []
  return tags.add(name)

  verify "one tag" {
    ("a") == ["a"]
  }
}
```

A `let` whose value is another such `let` (`let a = []; let b = a`)
takes the type the uses of the last one give, through a chain of any
length. Uses that give two types are one `TRULIC2157` at the value, naming
both sites; at the end of a chain the error is at the chain's first value,
where the type is missing. A `let` that no use pins gets what its value
gets on its own, such as `TRULIC2121` for `[]`. Where that is a type
argument nothing pins, such as the `TRULIC2157` of `Opt2.Nil` over
`union Opt2<T> { Has(V: T), Nil }`, or of `W { X: [Opt2.Nil] }`, a
construction that holds one, the name has no type, and a use of it
that the open type argument reaches (an element, a construction field, a
callback parameter, an `Option` binder over the name, or a member that the
value's construction declares, such as `q.X` over `W { X: [Opt2.Nil] }`)
reports nothing more. A binder of a generic variant's pattern, such as `v`
in `Opt2.Has(v)`, and a member read through another `let` over the name
are outside this rule. A list, `Some` or map that holds such a value keeps
the type its value gives, such as `List<Opt2>` for `[Opt2.Nil]`: a slot,
an `add` or a member judges it as any value, and `q.Length` is an
`Integer`. Only a construction's parameter that a field over that name
alone gives evidence for, as `T` in `W { X: q }`, reports nothing more. A
member read directly off a name that its partial type does not declare,
such as `q.Lenght`, is refused as on any value, and one read past a member
that it declares, such as `q.X.Zz`, is not judged. Writing the type, as
`let tags: List<String> = []`, is always legal.

A `let` that its uses type converts a stored container its value holds
at that type, element by element, as it converts at a written `let` type, a
slot or a `return` ([§3.3.1](#331-coercion-lattice-nominal-isolation)).
The type is not a target, though, as an annotation is: a merge that only a
target settles, such as `let x = [U(), O()]` over two sibling aliases,
reports `TRULIC2093` (§3.3.1), where the annotated `let` builds. Below, the
`List<Integer>` beside the `List<UserId>` becomes a list of `UserId`
values, and `UserId`'s checks run on each of them. The same holds for the
accumulator of a `fold`, whose step's result lands at the seed's type, and
for a verify row's expected side at an alias over a container.

```trulic emit
module Docs.LetUseLands

type UserId: Integer

private pure Other(): List<Integer> { return [1] }
private pure Valid(): List<UserId> { return [2] }

pure Both(): List<List<UserId>>
{
  let held = [Other(), Valid()]
  return held

  verify "both" {
    () == [[1], [2]]
  }
}
```

```trulic fails TRULIC2157
module Docs.LetTwoUses

pure Two(name: String, n: Integer): Integer
{
  // error TRULIC2157: `[]` is used as `List<String>` and as `List<Integer>`
  let tags = []
  let a = tags.add(name)
  let b = tags.add(n)
  return 0

  verify "zero" {
    ("a", 1) == 0
  }
}
```

### 3.15.4 A bare variant with no slot

A variant written without its union takes the union of the slot it fills
(§3.5); [§3.5.1](#351-variant-construction-and-patterns-adr-0013) says
which name wins beside a value, a function or a shape of the same name. Where
no slot gives one, as in an unannotated `let`, it takes the
one visible union that declares it, and is then a value of that union:

```trulic emit
module Docs.BareVariantOneUnion

union Status {
  Pending
  Done
}

pure Waiting(): Boolean
{
  let s = Pending
  return s == Status.Pending

  verify "waiting" {
    () == true
  }
}
```

Two visible unions that declare it are `TRULIC2133`, which names both. An
import can make working code an error this way, but never give it another
meaning.

### 3.15.5 Values of another kind

A value of a declared type (a shape, an entity, a union, an enum, an
error or a trait) fills no slot of a built-in type, and a built-in value
fills no slot of a declared type: the lattice has no step between them.
Each is `TRULIC2147` at the value, and so is `==` between the two. A value
at an `Option` slot that is not an option is refused too, since nothing
wraps a value in `Some`: write `Some(…)` around it. A value of one declared
type fills no slot of another declared type either, wherever a value fills a
slot, and through the arguments of an `Option`, a `List` or a `Map` that
holds it. The slot is read in the module that declares it: a module's own
`shape Point`, written at a payload field that an imported module types
`Point`, is `TRULIC2147`, and `Lib.Point { … }` builds the field's type. A
function's or an alias's row compares its expected value by `==` or `!=`
(§3.6): when the expected value has one type, the comparison is the one
refusal; when its branches share no type, each result is judged at the
row's result type.

A built-in scalar at a slot of another scalar is checked the same way,
wherever the slot is: an argument, a payload field, a `check` condition
(a `Boolean` slot), a byte string member's count. The slot is read in the
module that declares it, so an imported field typed `Count` means that
module's `Count`. Numeric widening is exact. A computed Rational at a bounded
slot needs an explicit exact representation conversion (§4.8). Quantization
keeps Rational; use `.toIntegerExact()` when the selected value must enter an
Integer slot. An alias
converts to its base and never to another alias, so a `Count` at a
`Money` slot is `TRULIC2147`. Any other value its slot does not hold is
`TRULIC2115`.

```trulic fails TRULIC2147
module Docs.OtherKind

union Status {
  Pending
  Done
}

pure Code(): Integer
{
  // error TRULIC2147: a `Status` cannot fill the `Integer` slot
  return Status.Pending

  verify "one" {
    () == 1
  }
}
```

### 3.15.6 Branches of two shapes

Branches that no slot types join at the least upper bound of their results
over the lattice (§3.15.1). Two shapes or entities join at the one trait
both declare, and the value is then a value of that trait:

```trulic emit
module Docs.TraitJoin

trait Totalled {
  Total: Integer
}

shape Bill : Totalled {
  Total: Integer
}

shape Card : Totalled {
  Total: Integer
}

pure Pick(p: Boolean, n: Integer): Integer
{
  let v = p ? Bill { Total: n } : Card { Total: n + 1 }
  return v.Total

  verify "a bill" {
    (true, 3) == 3
  }
  verify "a card" {
    (false, 3) == 4
  }
}
```

Two types that one visible union lists as cases join at that union in the
same way (§3.5.3): `p ? card : invoice` is a `Payment` for
`union Payment(Card, Invoice)`.

A later use of the `let` at a slot picks the type before any join, as
§3.15.3 states. Two traits that both declare, a trait and a union that
both hold the results, or two such unions, with nothing that picks one,
are `TRULIC2147` at the branch, naming each; so is a pair with no trait or
union in common. Write the type, as `let v: Totalled = …`, or use `v` where a slot
states it.

```trulic fails TRULIC2147
module Docs.TwoTraits

trait Totalled {
  Total: Integer
}

trait Named {
  Name: String
}

shape Bill : Totalled, Named {
  Total: Integer
  Name: String
}

shape Card : Totalled, Named {
  Total: Integer
  Name: String
}

pure Pick(p: Boolean, n: Integer): Integer
{
  // error TRULIC2147: they share the traits `Totalled` and `Named`
  let v = p ? Bill { Total: n, Name: "b" } : Card { Total: n, Name: "c" }
  return n

  verify "a bill" {
    (true, 3) == 3
  }
}
```

### 3.15.7 Map literals

A map literal that spells no type arguments takes them as `[]` takes its
element: from the slot it fills, from its entries, or from a later use of
the `let` it is bound to. `Map { "a": 3, "b": 7 }` is a
`Map<String, Integer>`, the same literal at a `Map<String, Decimal>` slot
is one of those, and `let empty = Map { }` takes the types of the first
`empty.set(sku, qty)` that uses it. The word `Map` stays, so a block of
fields is never read as a map.

```trulic emit
module Docs.MapLiteral

pure Has(k: String): Boolean
{
  let prices = Map { "a": 3, "b": 7 }
  return prices.containsKey(k)

  verify "a key it holds" {
    ("a") == true
  }
}
```

Keys or values with no common type are one `TRULIC2157` at the literal,
naming both types, beside any refusal of a value inside them whose type and
slot are both known; so is an empty map that nothing pins. Write the type
arguments, as `Map<String, Integer> { … }`, or use the map where a slot
states its type.

```trulic fails TRULIC2157
module Docs.MapKeys

pure Bad(): Integer
{
  // error TRULIC2157: the keys of this map are `String` and `Integer`
  let bad = Map { "a": 1, 2: 3 }
  return 0

  verify "zero" {
    () == 0
  }
}
```

### 3.15.8 `forall` bindings typed by their rows

A `forall` binding that writes a type has it, even when it names a parameter.
One that writes no type inherits the type of a same-named parameter. A binding
that writes no type and names no parameter takes its type
from its uses in the block's rows and its `where` clause, as a `let` takes
its type from its uses (§3.15.3): a row input at a parameter, an argument
of a call, the other operand of `==` or `!=`. A binding is one unknown
across every row of its block. In `forall (k) { (k) == k + k }` on a
function `Twice(n: Integer)`, `k` is an `Integer`, because it is the
input at `n`.

Uses at two types are one `TRULIC2157` at the binding, naming both sites.
A binding nothing pins is `TRULIC3009`, which names the annotation to
write: `forall (k: Integer)`.

### 3.15.9 String literals keep their type

A string literal spells a scalar only where its position states the type:
a `Date` slot, a `let start: Date = "2026-01-20"`, a verify row's input
at a `Date` parameter. A `let` that states no type is a `String`, and a
later use as a date does not make it one: `let start = "2026-01-20"`
then `return start.plusClamping(…)` is `TRULIC2111` at the member, since
`plusClamping` is defined on a `Date` and `start` is a `String`. Write
`Date("2026-01-20")`, or state the `let`'s type.

### 3.15.10 Names resolve once

The typing pass also records what every name resolves to: a parameter, a
`let`, a lambda parameter, an arm binding, a capability, a declaration or a
variant. Every later reader, the emitter included, takes that answer. So a
lambda parameter spelled like a capability the function declares is the
parameter inside the lambda, and a call `Lib.Pricing.Quote(…)` to a
function of another module is that call, whatever local union declares a
variant `Pricing.Quote`. The same holds for an import's qualifier:
`Signal.Ready(…)` through `import Acme.Signal` calls that module's
`Ready`, even when a local `union Signal` declares a `Ready` variant.
A bare call `Ready(…)` is the function `Ready` wherever one is visible,
even at a slot whose union declares a `Ready` variant, and a bare variant
value is written with the union this answer gives it.

### 3.15.11 Constructions that name no type

A `{ Field: … }` with no type before the brace builds the shape or entity
its position states: a return, an argument, a field, a `let` that names its
type, a verify row's input, a `Some` at a slot, or a branch at one. With
`shape Money { Amount: Decimal  Currency: String }`,
`Total({ Amount: 10, Currency: "SEK" })` builds a `Money` because `Total`
takes one. A later use does not decide it, so `let m = { … }` is
`TRULIC2157` at the brace, naming the shape to write when one visible shape
declares the fields. At a slot of a union the case must be named, as
`Done { At: t }`, so a bare `{ … }` there is `TRULIC2157` too.

```trulic emit
module Docs.BareConstruction

shape Money {
  Amount: Decimal
  Currency: String
}

pure Total(m: Money): Decimal
{
  return m.Amount

  verify "a row builds a Money" {
    ({ Amount: 10, Currency: "SEK" }) == 10
  }
}

pure Pay(n: Decimal): Decimal
{
  return Total({ Amount: n, Currency: "SEK" })

  verify "an argument builds a Money" {
    (3) == 3
  }
}
```

```trulic fails TRULIC2157
module Docs.BareLet

shape Money {
  Amount: Decimal
  Currency: String
}

pure Amount(n: Decimal): Decimal
{
  // error TRULIC2157: nothing here states the type that `{ … }` builds
  let m = { Amount: n, Currency: "SEK" }
  return n

  verify "three" {
    (3) == 3
  }
}
```

### 3.15.12 Patterns are checked against their position

A pattern takes the type of the position it matches: the subject at the
top of an arm, a field's type inside `V { N: … }`, the payload of an
`Option` inside `Some(…)`, a column inside a decision-table row. A literal
of another scalar there can never match and is `TRULIC2101`, at any depth
and whatever module declares the field's type. So is a literal at a position
no literal spells: a union, an enum or an error, whose values are its cases,
an `Option`, whose value a literal matches inside `Some(…)`, and a list or a
map. A union with a type case (§3.5.3) holds its values inside its cases,
which a literal may fill, and a pattern matches a case of the union, not a
value inside one: over `union Num(Integer, String)`, write the case,
`Integer i when i == 3`, not `3`. A destructuring head that names another shape or entity than the
subject's, or that stands at a position holding no record at all (a number,
a text, an `Option`, a list), is `TRULIC2147`; over a union it names no case
of it (`TRULIC2100`, §4.7.6). A pattern compares with a constant, so a list
literal or a function call in a pattern position is `TRULIC2158`; compare
with it in a guard instead, `_ when … == …`. A built-in constructor such as
`Instant("…")` is a call too, since no time value is a constant. A
comparison pattern orders numbers, so `> "m"` over a `String` subject is
`TRULIC2101`. An arm or a decision-table row the emitter drops as unreachable
never runs, so `TRULIC2101`, `TRULIC2147` and `TRULIC2158` do not check its
patterns, the proof tier does not encode it, no operation in it but a call to
an `extern` refuses a proof, and it adds nothing to cyclomatic complexity
(§6.6.2) or to coverage.
Nor does it decide whether its `match` exits: code that only a dropped arm
falling off the `match` would reach is dead to `TRULIC3022` and to coverage,
as it is without the arm. Extern taint still reads every written arm: a call
to an `extern` in a dropped arm makes the function reach that extern, so a
`forall` claim on it is `TRULIC3013` and the docs publish `reachesExtern`
(Extern Functions). `TRULIC2100` still checks its patterns, as does
`TRULIC2096` for a positional pattern on a type case (§3.5.3), and its body is
checked as any other code is. A dropped arm is
reported as `TRULIC2049`, or as `TRULIC2086` for a duplicate case. A dropped
row of a table in a function body or in a `verify` row of a function is
`TRULIC2013`.

The help of these refusals names no case and writes no pattern for one:
which case holds the value, and whether an arm written for it matches, is the
author's to decide. Over a position with cases it says to match a case of the
position's type, or to write `_`; over a list, a map, a record or a built-in
it says to write `_`. A field read off a declaration with cases says to match
a case that holds the field first, or that no case holds it (§4.7.6). `_`
matches any value at the position, so it broadens the arm, and an arm after
it can stop being reachable.

`TyperTests` holds each rule here, both the case it types and the case it
refuses.

### 3.15.13 Inferred types in the editor and the docs

The editor and the generated docs show the type the typing pass gives a
value, so a type the program does not write is still in sight:

- **Hover.** Hovering any expression shows its type, and hovering the name
  of a `let` shows the binding with its type, `let total: Money`. A name
  that declares something keeps its declaration's hover.
- **Inlay hints.** Each `let` that writes no type gets a hint after its
  name, `let total = xs.sum(x => x.Price)` reads `let total: Money = …`.
  The hint is editor-only; the source does not change.
- **The docs.** A verify row on a page names the type of each value whose
  text does not: the row `([], Pending) == 0` ends with
  `inferred: []: List<Money>, Pending: Status`. An example's value carries
  its type as a `//` comment. A literal, a construction, a list or `Some`
  of such values and a variant named through its union need no note.
  `docs.json` gives every row input (`inputTypes`), and every shown
  expected value and example value (its `type`), its type.

A type written on a `let` is always legal. When the compiler would infer
the same type without it, the editor greys the annotation; nothing is
reported, and no diagnostic code exists for it. `let rate: Decimal = 1`
is not greyed, because without it `rate` is an `Integer`, nor is
`let tags: List<String> = []` unless a later use pins the element.

**References**

1. B. C. Pierce and D. N. Turner. *Local Type Inference.* ACM Transactions on
   Programming Languages and Systems 22(1), 2000.
2. J. Dunfield and N. Krishnaswami. *Bidirectional Typing.* ACM Computing
   Surveys 54(5), 2021.
3. L. Damas and R. Milner. *Principal Type-Schemes for Functional
   Programs.* POPL 1982.

### 3.15.14 Every binding is read

A binding that nothing reads has no effect, so `trulic compile` reports it
([ADR-0057](adr/0057-binding-use-and-repeated-let.md)):

| Binding | Code | Severity |
| --- | --- | --- |
| A pattern binder where a case can stand: its position has a union, an enum, an error or an `Option` type, and no case comes before it; at the top of an arm of a handling `match` (§4.2), only a name near a case or a kind | `TRULIC2202` | error |
| A `let`, or another pattern binder, such as `c` in `Captured c`, `r` in `Closed(r)` over a `String` field, or a binder in a transition source or a fact head | `TRULIC2203` | warning |
| A parameter of a function with a body | `TRULIC2204` | warning |

At the top of an arm of a handling `match`, `_` also takes the error kinds, so
the fix for an unread binder there writes `_name`, which binds every success
value, not `_`.

A pattern binder matches every value. Where a case can stand, a misspelled case
reads as a binder, and the arm matches more than its author meant. So
`TRULIC2202` is an error, and its message names the case that the binder spells
with one edit, or with one edit for each three letters:

```trulic fails TRULIC2202
module Docs.UnreadBinder

union OrderStatus {
  Draft
  Paid
}

pure IsPaid(s: OrderStatus): Boolean
{
  return match s {
    Draft => false
    padi => true
  }

  verify "paid" {
    (OrderStatus.Paid) == true
  }
}
```

Here `padi` matches every `OrderStatus`, and the message asks: did you mean the
variant `Paid`?

A read counts only when its reader has an effect. A name that only the value of
an unread `let` reads is unread as well, and the message names that `let`; a
pattern binder that only such a `let` reads is a warning. A read in an arm or
a row that cannot match never runs, so it keeps nothing live. A `let` whose value
calls a function that can reject, fail or emit, or lands on a checked type,
has an effect. A call fails when a `check`, a `reject` or a checked type that it
reaches without a handling `match` rejects. A handling `match` takes what its
subject declares, so the subject has an effect only when it emits or can throw
past its `rejects` clause. A call or an `emit` in an arm or a row that cannot
match never runs, so it gives no effect. Its reads count, and its own message
asks for a name that starts with `_`, not removal. A name that starts with `_`, such as `_reason`, is kept on purpose and gets no
report; write `_` alone in a pattern to match any value without a name. A
binder under a pattern that already has an error, or in an arm or a row
that cannot match, gets no second report, `TRULIC2190` included; a
repeated `let` there is still `TRULIC2205`.

A `let` cannot bind a name that is already in scope: a parameter, an earlier
`let`, or a pattern, lambda or `forall` binder. `let total = total + fee` is
`TRULIC2205` at the second name, and the message names the earlier binding.
Give each value its own name.

## 4. Functions & Execution Model

Trulic functions are pure or contextual, transparent, and translated by tooling.

**Termination guarantee:** every Trulic function provably terminates. No function — `pure`, `contextual`, or `extern` — may call itself directly or transitively. The compiler rejects recursive call graphs with `TRULIC2038`. The compiler bounds iteration by the input. Collection operations (§3.12) and `transitions` consume finite sequences. A [structural fold](#structural-folds) consumes a finite tree.

The call graph the rule reads is the one a call can follow at run time: a function body, a `check` clause, and the checks of each type that a value enters there, by a construction, at a slot, or in the case that a check rejects with. So `check Kg(value) > 0` on `type Kg` is `TRULIC2038`: the check would run itself again. A `verify` row (§6.1) asserts a claim ABOUT the function and is not a call site inside it: the row evaluates its call once against those bodies, so a row may name the function it verifies — the idempotence claim `(F(4)) == 4` — and two rows may call across each other. A pattern head is a binder, so `pure Ready` may match on `Ready(a)`: the head names the subject's variant, not the function that shares its spelling ([ADR-0030](adr/0030-a-call-head-is-a-spelling-not-a-call.md)).

### Structural folds

A pure function can return a result for a whole tree. The function declares
the result type. Its parameters and earlier local names stay in scope.
The following fragment uses a union with two cases.

```trulic ignore
return fold offer {
    Discount(n) => n
    BestOf { Left: a, Right: b } => a > b ? a : b
}
```

If the function returns `Integer`, both `a` and `b` are integers.
The [package example](guide/language/reuse.md#model-a-package-inside-another-package)
shows a complete rule for a recursive shape.

- Use `return fold` with one recursive shape or named-case union.
  Use the type itself as the input. An alias gives **TRULIC2237**.
  At least one case must admit a leaf. A shape has one case.
  A path through another declaration, two containers or another kind of
  container gives **TRULIC2237**.
- Give each case one explicit arm. Use the field names from the declaration
  for a case with multiple fields. Bind each selected field to a name or
  `_`. A shape pattern can omit fields. Name every field of a union case
  with multiple fields. Use `_` for the ones you do not need.
- Give each arm a value expression. Put conditions in that expression.
  A guard, a nested pattern, a catch-all arm, a block or a rejection
  cannot serve as a fold arm. A conversion in an arm cannot pass a
  rejection to the caller. The function can reject before the fold.
- Trulic evaluates the input once. At each node it visits the children
  in field declaration order and list order, then evaluates the arm.
  It visits even an omitted child or one bound to `_`. A shared child
  contributes once per occurrence. A reference to the original parameter
  still denotes the original input.
- For input type `T` and result type `R`, a field of type `T` gives `R`,
  `List<T>` gives `List<R>` and `Option<T>` gives `Option<R>`.
  Empty lists and `None` stay empty. All other fields keep their values.

A claim that depends on a fold cannot receive a proof. Trulic runs
examples and can try bounded samples (§6.10). A passing sample says
nothing about deeper inputs. See [ADR-0141](adr/0141-structural-folds.md).

## 4.1 Function Kinds

`private pure` and `private contextual` have the same execution rules as their
public forms. Module visibility follows §2; their evidence obligations follow §6.6.1.

### Pure Functions

Pure functions have no access to system capabilities:

```trulic ignore
pure Transfer(
  amount: Money,
  from: AccountId,
  to: AccountId
): Accounts rejects TransferError {
  // Cannot read Moment, CauseId or Collation
  // All dependencies explicit in signature
}
```

**Host Mapping (Illustrative)**: Pure functions can be emitted as static methods with only user-declared parameters (no context or capability parameters). A pure function therefore declares no capability ([Available Capabilities](#available-capabilities)).

### Contextual Functions

Contextual functions explicitly declare required capabilities:

```trulic ignore
contextual RecordTransfer(
  amount: Money,
  from: AccountId,
  to: AccountId
): AuditLog
  rejects LogError
  using [Moment, CauseId] {
  // Can access: Moment (current time), CauseId (correlation ID)
  // Plus user parameters: amount, from, to
}
```

The generated static method takes each capability after the domain parameters.
The host supplies both `DateTimeOffset moment` and `Guid causeId` for this
call ([ADR-0011](adr/0011-capabilities-required-host-supplied.md)).

### Extern Functions

Extern functions declare **domain primitives** — operations that are conceptually pure (deterministic, no side effects, no ambient input) but whose body cannot be expressed in Trulic source, such as cryptographic hashes or encoding routines. The library that declares the extern bundles its C# implementation; consumers import and call it but never see or write the body.

**Where extern declarations are allowed.** Extern declarations are only legal inside a module introduced as `extern module Foo.Bar`. Such a module may contain only extern declarations and the supporting `error` and `union` types referenced in their signatures — no `pure` or `contextual` functions, no shapes, no entities. Application code never declares extern; needs are met by importing an extern module from the stdlib or a trusted library.

**The `impl` clause binds the implementation.** An extern module names the host C# file(s) that implement it, relative to the declaring `.trulic`:

```trulic
extern module Standard.Encoding impl "Encoding.impl.cs"

public extern ToHex(data: Bytes): String
public extern FromHex(text: String): Result<Bytes, EncodingError>
extern HexNibble(value: Integer): String

error EncodingError {
  InvalidHexCharacter(Position: Integer, Character: String)
  InvalidHexLength(Length: Integer)
}
```

Write `static partial class <ModuleLeaf>Functions` in the implementation file.
Omit the access modifier so the generated class sets [visibility](#2-file-structure--modules).
An explicit modifier must match it (`TRULIC4025`). For each extern, implement
the private partial method (for example `Sha256__Impl`). The compiler supplies
the wrapper (`Sha256(...)`). The wrapper is always surrounded by `try/catch`, so **no exception may escape the extern boundary**: even an implementation bug is converted into a domain-visible `Result.Error`. A clause naming a missing file is `TRULIC3012`; the clause is rejected on a non-extern module with `TRULIC2041`.

**Visibility.** The library supplies the private implementation. A bare `extern` gives the wrapper internal visibility.
A `public extern` exports the wrapper so a host can call it directly.

**Conceptual purity is enforced, not assumed.** An extern function must behave as if it were pure: same inputs, same outputs, no observable side effects, no ambient state (time, randomness, identifiers, locale, the network). The verify pipeline **purity-checks** the bound implementation and rejects impure constructs — banned BCL APIs, `unsafe` blocks, pointers — as `TRULIC3011`, a non-suppressible soundness floor. The implementation file may declare only its module's functions class with private static methods, constants, and get-only properties; anything else, including mutable static state, fails as `TRULIC4025` ([ADR-0058](adr/0058-standalone-domain-library-boundary.md)). A rule that depends on a host input such as the current time must declare a [capability](#21-function-kinds-and-capabilities). See [ADR-0005](adr/0005-extern-host-implemented-not-host-callable.md).

**Clauses and body.** Extern functions have no Trulic body and cannot carry `rejects`, `using`, or `emits` clauses in source. Instead, every extern has an **implicit rejection**:

- A bare-return extern like `Sha256(data: Bytes): Sha256Digest` has the effective contract `Result<Sha256Digest, ExternFault>`.
- A `Result<T, E>` extern keeps `E`, but `E` implicitly gains the variant `Unexpected(Extern: String, ExceptionType: String, Detail: String)`. The variant goes to the one error declaration that `E` resolves to from the extern's module (its own error of that name, or one an import reaches), in every module that sees that declaration. An error in another module that only shares the name does not gain it (#1014).

`ExternFault` is a built-in error union, available everywhere without an import, with the single variant `Unexpected(Extern: String, ExceptionType: String, Detail: String)`. Callers must handle or propagate that implicit rejection exactly like any other `rejects` flow, and exhaustiveness analysis includes the injected `Unexpected` variant. Externs *may* carry `verify` blocks without `forall` (executable test vectors against the bundled implementation), but not `verify … forall`: the SMT encoder cannot see through the host body, so a `forall` block on an extern is rejected with `TRULIC2043`. `pure` and `contextual` functions always require a body.

Only an `extern` can declare `Result<T, E>` directly as its return type.
Its C# implementation supplies the result. A bare-return extern's wrapper
wraps success and converts a caught exception into `Unexpected`.
For a function with a body, a direct `Result<…>` return type is **`TRULIC2044`**.
Write `: T rejects E` (§4.2). The rule for [stored results](#396-working-with-generic-types)
also permits a container of results as the success type.

Even a function that already has a result cannot declare it as a direct
return. This example fails with `TRULIC2044`.

```trulic fails TRULIC2044
module Docs.DirectResult

private pure Copy(item: Result<Integer, String>): Result<Integer, String> {
    return item
}
```

**An extern result is re-checked.** The host can return an unchecked record or alias. The generated wrapper runs the [entry walk](#36-shapes-domain-records) inside its `try`. A failed check becomes the extern's `Unexpected` fault, with the type of the validation exception in `ExceptionType`, before Trulic reads the result.

**Preconditions on externs.** An extern may carry `check <condition> rejects <Error.Variant(...)>` clauses, written exactly as on `pure` functions. The guards run in the generated wrapper *before* the try/catch, so a rejected input never reaches the host implementation — this is how the stdlib enforces parameter floors (e.g. PBKDF2 salt length and iteration minimums) as domain rejections rather than doc-comment advice. Because a failed check returns an error on the extern's channel, checks require the `Result<T, E>` return form, `Result<T, ExternFault>` included; a checked extern with a bare return is rejected with **`TRULIC2064`**. An extern's check owes no verify row and has no dead contract member, because the host may raise any member of its error; it is held only to the closed set (§4.2).

A failed extern check may call an error producer that rejects or emits. The
wrapper propagates compatible rejections and discards the call's intents;
the host implementation is not entered. Passing checks keep the host path
unchanged, and the extern retains its `Result` signature (§7.4).

**Verification implications.** The extern boundary *is* the SMT encoder's boundary — anything Z3 could encode would be a `pure` function, not an extern. The executable verification forms work across it because the bundled impl is executable; the symbolic form does not:

- `verify` rows execute concrete inputs against the linked implementation, so they are legal on an `extern` and run during the library build. A mismatch is a build error. If the implementation throws, the generated wrapper converts that throw into `Unexpected(...)`, so the row is reported as a **failed** vector naming the exception rather than `Unverified`.
- `verify … forall` is refused across the boundary: a claim on any function whose call graph transitively reaches an `extern` is reported as **`Unverified`** with reason **`ExternTaint`** and **`TRULIC3013`** — a permanent "can't-ever", distinct from a numeric encoding or evidence refusal (§4.8.8). The four-state model (ADR-0002) is unchanged; extern taint is `Unverified` carrying a structured reason, not a fifth state. The generated documentation flags every affected function with a `reachesExtern` boolean.

**`because` states what the domain trusts (#1046).** A verify vector checks the host implementation on the inputs it names; nothing checks it on the rest. A `because` clause records what the domain relies on in that implementation and why that is believed:

```trulic ignore
public extern Sha256(data: Bytes): Sha256Digest
  because "the BCL SHA-256 is the FIPS 180-4 digest, deterministic for any input"
  verify "NIST known-answer vectors" {
    (Bytes.FromString("abc")) == Bytes.FromHex("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")
  }
```

The clause goes after the signature, on its own line before any `check` or `verify`; the formatter puts it there. The text reaches the docs, as the extern's **Trusted because** line and in the trust report of every module whose functions reach it (§2.2.5). It reaches the hover, and the `TRULIC3013` message of a `forall` claim the extern blocks. A `public extern` without the clause, or with a blank one, warns **`TRULIC3019`**, which `trulic.json` can raise to an error or silence; a bare, library-internal extern is exempt. A change to the text leaves the Logic Hash unchanged, so the build can reuse current mutation evidence.

A `public extern` with no `verify` vectors warns with **`TRULIC3014`** (escalatable to an error via `trulic.json`); bare, library-internal externs are exempt — the obligation applies to the exported surface. `Bytes` test-vector literals use the total compile-time constructors `Bytes.Empty`, `Bytes.FromHex("…")` (hex validated at compile time, `TRULIC2042` on bad input), and `Bytes.FromString("…")` (UTF-8; **`TRULIC2042`** on a literal UTF-8 cannot encode):

```trulic ignore
public extern Sha256(data: Bytes): Sha256Digest
  verify "NIST known-answer vectors" {
    (Bytes.Empty)             == Bytes.FromHex("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855")
    (Bytes.FromString("abc")) == Bytes.FromHex("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")
  }
```

**Why the restriction.** Extern is a library-author tool for declaring domain primitives, not an application-author tool for calling host code. Restricting extern to dedicated modules prevents it from being used as a backdoor FFI that bypasses capabilities and undermines the "no ambient access" rule. See [ADR-0001](adr/0001-extern-restricted-to-extern-modules.md).

## 4.2 Signature & Return Types

A function with a body declares its success type and each rejection channel separately. Type inference is intentionally **disabled** for function signatures to ensure explicit public contracts and API stability. A body is inferred against the signature ([§3.15](#315-type-inference)): each `return` is checked against the return type, and each argument against its parameter.

A function is a static method of its module's functions class, so a function
without parameters (and, if it is `contextual`, without capabilities, each of
which becomes a parameter) may not take the name of a parameterless method of
`object` (`GetType`, `MemberwiseClone`, `ToString`, `GetHashCode`;
`TRULIC2169`, §2.3).

Every path through a body ends with `return` or `reject`. An `if` ends the body
when both its branches do, and a statement `match` when every arm does; a value
no arm takes throws, as §4.7.6 states. A path that reaches the end of the body,
such as an `if` without `else` or an arm that only binds a `let`, is
**`TRULIC2185`** at the function, and the message names the path. A statement
after one that ends every path, in any block, can never run: it is
**`TRULIC2206`** at that statement, and the message names the statement that
ends the paths.

**Several channels.** A `rejects` clause names one channel or several,
separated by `|`: `rejects MathError.DivideByZero | WireId.OutOfRange`. A
channel is a whole declared error (`MathError`), one member of a declared error
(`MathError.DivideByZero`), or one rejection of an alias (`WireId.OutOfRange`,
§3.3). A channel names its owner as a check does, also behind a module
qualifier ("Qualified names"): under `import Finance.Errors as F`,
`rejects F.MathError` and `rejects F.MathError.DivideByZero` name the
`MathError` that module declares, the same declaration as the bare
`MathError`. A dotted channel such as `Z.E` or `Z.E.Low` reports
`TRULIC2001` if it starts with neither a module qualifier, a built-in type,
nor a type declared by this module or one of its imports.

The clause is a closed set of rejections. When the channels name more
than one owner, the generated C# error type is one union for each function,
`<Function>Rejection`, with one variant for each owner. A variant record takes
its owner's name, except where the record declares a member of that name
(`Value`, `Kind`, and the members of a positional record such as
`Deconstruct` and `EqualityContract`) or would hide a member `object` gives
(`GetType`, `MemberwiseClone`, `ReferenceEquals`; CS0108): it then takes a
trailing `_`, and one more while another variant holds the name (`Value_`,
`Value__`, `GetType_`). An alias's or a
record's `CreateRejection` names its variants the same way. The type that
holds `CreateRejection`, or the `Rejection` and `Variants` of its inline
rejections, may not take one of those names (`TRULIC2169`, §2.3). A name
of a member it inherits from `object`, such as `GetType`, compiles.

**A bare rejection head.** A `check … rejects`, a `reject` and an
`otherwise rejects` may write a member without its owner: `Zero`, `Neg(a)`,
`Range { Lo: a, Hi: 0 }`. The position decides what the bare spelling names:

| Position | The bare head names | Refused |
| --- | --- | --- |
| A function's `check` under a `rejects` clause, and a `reject` in its body | the member of the one channel of the `rejects` clause that carries it | two channels carry it: **`TRULIC2170`**; none: **`TRULIC3004`**; a call whose name is also a function's: **`TRULIC2003`** |
| An extern's `check` | the member of the type its `Result<T, E>` names | that type does not carry it, written bare or under another type: **`TRULIC3004`**; a call whose name is also a function's: **`TRULIC2003`** |
| A command's `check` or `otherwise rejects`, and a fact's `check` | nothing, whatever the name: a transitions block declares no channel, because its channel is the one its checks name. In each of them, a name a value in scope binds, such as a field or a parameter, is that value ("Qualified names") | **`TRULIC2095`** |
| A constrained alias's or a record's `check` | a rejection of its own (§3.3) | the name of a declared member: **`TRULIC2003`** |
| A `rejects` row | the member of the subject's rejection channel (§6.1.3) | two owners carry it: **`TRULIC2170`**; none: **`TRULIC3004`** |

The channels of a clause are each type it names, the owner of each member it
names (`rejects E.Zero`), and each alias rejection it names. A visible type
outside the clause that declares the same member changes nothing. A head
written as a call whose name is also a function the module calls bare
(`rejects Neg(a)` beside `pure Neg`) reads as that call; a bare name with no
argument list is the member. A head written as a call on a value
(`rejects n.Worse()`) that no function answers is `TRULIC2002`, as the same
call in a body is. Every `check … rejects` of a function and every explicit
`reject` in its body requires a `rejects` clause that carries the rejection. A
missing clause gives **`TRULIC3004`** at the head, and its help names the
clause to declare. A direct caller handles the rejection or declares it
(§4.3). A call in a lambda body must handle it with a `match` (**`TRULIC2139`**
otherwise), because a callback has no channel to carry it. A restriction that belongs to the input's domain, such as a
positive count, can instead be a constrained alias on the parameter (§3.3):
the caller builds a valid value, and the function needs no `check`.
A call that names only another module's private function gives
`TRULIC2176`. A member with fields still owes its payload
(`TRULIC2157`, §3.15.2). The bare name of an alias's rejection names that
rejection (§3.3).

A qualified head (`E.Zero`, `L.Fault.Zero`) names the owner its qualifier and
type resolve to together, in the module that writes it, as a row does
(§6.1.3): beside a local `E`, `L.E.Zero` is never the local `E.Zero`. An owner
outside the clause is `TRULIC3004`, naming both owners, unless it is private to
another module, which is `TRULIC2176` (§2); an owner the qualifier
does not bring in, such as a type its import list leaves out, is `TRULIC2001`
at the head. Where no clause closes the set, in a command's `check` or
`otherwise rejects`, a decorating block's `check`, and an alias's or a
record's `check`, the owner the head names is the error it raises: an owner the
qualifier does not bring in is `TRULIC2001` at the head there too, and a
member the owner does not declare is `TRULIC3004` at the head. A head that
reads a value, such as a field's member, names no owner ("Qualified names"):
in a transition the value's type is the error it raises.

In a function with a rejection channel, a head that reads a value, such as a
call or a comparison, must produce an error value whose possible members the
channel carries. A `?:` or `match` can produce a different carried
member in each result. A binding narrowed by a handling arm can raise the
member that arm matches. Analysis reports **`TRULIC3004`** at a head that
violates this rule.
In a function check with a resolved rejection channel, this also covers `[]`
and `None`. Extern checks use the channel declared by `Result<T, E>`.

**The rejection channel is a declaration, not a name.** A caller may propagate a
callee's rejection only when each rejection the callee's clause carries is also
in the caller's clause (set inclusion), and two rejections are the same only
when they belong to the **same declaration**. Two modules that each declare
`error E` declare two different unions. Neither can carry the other's values, so a call between them is
`TRULIC2028`. Each side's clause resolves in its own module's scope, because
imports are not transitive. A library may reject with a type it imported, and
the caller cannot name that type at all.

The remedy is to **handle** the rejection rather than propagate it. A call that
can reject and does not emit raises no compatibility obligation when it is the
subject of a `match`. The two channels may then differ freely.

**The handling form.** A `match` whose subject is a call that can reject and
does not emit matches the call's outcome, not only its success value. The call
is a function that declares `rejects` and does not emit, an `extern` function
(its rejection channel is the declared one, or `ExternFault`), or a civil
conversion that rejects, such as
`local.at(zone)` or `day.plus(span)`. Some calls that reject are not the
handling form; they are listed after the arm kinds below. Each arm is one of
four kinds:

- A **kind** of the callee's error union, bare (`DivideByZero`), qualified
  (`MathError.DivideByZero`, `WireId.OutOfRange`), with a payload (`Bad(why)`,
  `Bad { Why: why }`) or followed by a name (`Bad failure`). An alias rejection
  has no payload, so its arm names it without parentheses (**`TRULIC2172`**).
  The arm runs when the call rejects with that kind. In `Bad failure`,
  `reject failure` requires a channel that carries `Bad`.
  A qualified kind can name
  the union through any import of the module that declares it, also an import
  that does not name the union: `L.MathError.Bad(why)` under
  `import Hf.Lib as L { Risky }`. This is the one place where a qualifier
  reaches a name its import list leaves out (§2).
- A **binding**: a lowercase name (`previous =>`). It binds the success value,
  as a lowercase name at the top of any arm binds its subject (§4.7.6). A name
  that spells a kind when case is ignored, `empty =>` beside the kind `Empty`,
  is `TRULIC2190` at the name (§4.7.6).
- A **case**, **literal** or **comparison** of the success value
  (`Some(x) =>` over an `Option`, `0 =>`, `> 3 =>`), which tests the success
  value as it would over a subject of the success type. A case takes the
  spellings it takes there: bare, qualified by its union or an alias of it,
  under a module qualifier, nested in a payload,
  as a record pattern, or a type case. A case in a generic union's payload
  matches the instantiated field type.
  Where the error union declares a kind
  of the same name, the bare name is that kind, and the case qualified by the
  success type is refused (**`TRULIC2098`**); a decision on whether the
  qualifier should win is prepared. A success type that renames an error holds
  that error's cases as a value.
- The wildcard `_`, which takes a kind and a success value alike.

```trulic emit
module Docs.HandlingForm

/// A failure of the count-down.
error MathError {
  DivideByZero
  Bad(Why: String)
}

/// Counts down, refusing zero and negatives.
pure Predecessor(n: Integer): Integer
  rejects MathError
  check n != 0 rejects MathError.DivideByZero
{
  if (n < 0) {
    reject MathError.Bad("negative")
  }
  return n - 1

  verify "counts down" {
    (4) == 3
    (0) rejects MathError.DivideByZero
    (-2) rejects MathError.Bad
  }
}

/// Handles every outcome of the count-down in place.
pure PredecessorOr(n: Integer): Integer
{
  return match Predecessor(n) {
    DivideByZero => -1
    Bad(why) => why.Length
    previous => previous
  }

  verify "each outcome reaches its own arm" {
    (4) == 3
    (0) == -1
    (-2) == 8
  }
}
```

The match is exhaustive when its arms cover every rejection kind and every
success value. An unguarded binding covers the success side. A union success
value uses the same coverage rule as a plain match on the union, with only
the success arms contributing. Over a `Boolean`, unguarded `true` and `false`
arms also cover the success side. An unguarded `_` covers both sides.
A missing kind or success case is
**`TRULIC2077`** (error, non-overridable). A guarded arm does not close the match, so a
guarded arm in a match that its unguarded arms do not close is **`TRULIC2097`**. The first
unguarded binding closes only the success value: an arm after it that can only
match the success value (another binding, a literal or a comparison) is
unreachable (**`TRULIC2049`**), and a kind arm after it stays reachable. Any arm
after `_` is unreachable (**`TRULIC2049`**). A PascalCase name is a case and
never binds, so a misspelled kind cannot bind the success value in silence. A
PascalCase name that is neither a kind of the error union nor a case of the
success type is **`TRULIC2100`**, or **`TRULIC2098`** when another visible union
declares it: so `DivideByZro => fallback` is refused, while `c when c > 1 => 0`
binds. A case of the success type whose name is also a kind is that kind, so
written qualified by the success type it is **`TRULIC2098`** as well. A qualified or payload kind that the union does not declare is
**`TRULIC2100`** too. A `Some` or `None` arm is a case of the success value: over
an `Option` success type it tests the success value, as `Some(x) => x` does
above, and over any other success type it is **`TRULIC2100`**.
Over a scalar or `Option` success type, a qualified rejection kind that
the match does not handle is **`TRULIC2098`**. This applies to a qualified
rejection kind over a plain `Option` subject too.
`RejectingCallHandlingFormE2ETests` crosses the subject, the arm shape and the
host, and runs the emitted program.

An explicit alias call, `match WireId(i) { … }`, is the handling form too
(§3.3). Its arms name the rejections the alias's checks name, and a binding
takes the alias value. The call does not land, so the function needs no
`rejects` clause for it, and the form is legal in a lambda, where a landing
throws. The checks may name rejections of several owners, an inline one and a
member of a declared error or another type's rejection: `match WireId(i) { WireId.OutOfRange => … MathError.Overflow => … w => … }`.
An arm answers to the owner its qualifier names, and a bare arm to the one
owner that declares its name. Two owners may each declare a member of one name
(`Low.Bad`, `High.Bad`): a qualified arm names one of them and covers it alone,
and a bare `Bad` names two rejections, which is **`TRULIC2170`**. An arm that
names a member of an owner the checks never reject with, such as
`MathError.DivideByZero` where the checks name only `MathError.Overflow`, is
**`TRULIC2100`**, as it is over any rejecting call.

A call to a callee that both rejects (on one owner) and emits is also the
handling form: its kind arms see no intents (§7.2.1 rule 3: a rejection emits
nothing, while intents the caller emitted before the call remain), and on
success the callee's intents merge into the caller's stream at the position of
the call before the success arm runs. Because the call still emits, it remains
refused in conditional positions such as a lambda body or `?:` conditional
branch (**`TRULIC2139`**) and in non-row value positions such as a `check`
clause (**`TRULIC2141`**).

Two subjects that reject are not the handling form:

- a call to a function whose clause names more than one owner
  (`rejects E | F`)
- a name bound by a `let` from a rejecting call, which propagates at the
  `let` (§4.3).

A `match` over such a subject handles no rejection. The call propagates like
any other, under the caller's `rejects` clause (**`TRULIC2028`** when the
clause does not carry each rejection, **`TRULIC2027`** without a clause), and
the arms see the success value only. An arm that names a member of the
error the success type does not hold can never match, and is refused at the
pattern as over any value of the success type (§4.7.6). Over a success value
with no variants, such as an `Integer`, a qualified head (`E.Zero`,
`E.Bad(why)`) is **`TRULIC2131`** and a bare one (`Zero`) is **`TRULIC2098`**.
Over a success value of another union, both are **`TRULIC2098`**. The message
says why the call is not the handling form — including, for a `let`-bound
subject, that the rejection already propagated at the `let` (`trulic compile
fix` rewrites single-use bindings to match the call directly).

The subject keyword in a `verify`, `verify … forall` row calls the
function under test: `it(args)`, or a bare `it` when that function takes no
arguments. Over a function that rejects, a `match` on it is the handling form,
judged by the same rules as a named call.

### 4.2.1 Conditional statements and values

`if (condition) { … }` is a statement: it selects a block. It accepts
`else if` chains, and each link means a nested `if` inside an `else` block. A
chain can omit its final `else`. An `if` cannot give a value; an `if` in an
expression is a parse error that names the ternary form.
When a branching expression is the condition of an `if`, each of its results
can fill the `Boolean` slot. This includes results of different aliases of
`Boolean`.

**Ternary conditional (`cond ? a : b`).** A conditional value takes the
ternary form `cond ? a : b`. The condition must be `Boolean`, both branches
must share a common type, and only the selected branch executes.

- **Precedence.** `?:` sits below `||` and above `=>` lambdas, so
  `x => x > 0 ? x : 0` and `a || b ? c : d` need no outer parentheses. `with`
  binds tighter than `?:`, so `cond ? r with { A: 1 } : r` updates only the
  true branch, while `(cond ? r1 : r2) with { A: 1 }` updates the selected
  record.
- **No unparenthesized nesting.** Writing another `?:` directly inside the
  condition, `?` branch, or `:` branch without parentheses is a syntax error.
  Parenthesize nested ternaries or prefer `match` for multi-way
  selection.
- **Rounding operands.** A `rounded` expression directly inside `?:` must be
  parenthesized (`TRULIC1012`), e.g. `cond ? (a / b rounded HalfUp to 2) : 0.00`.
- **No `??` or `?.`.** Optionality uses `Option<T>` and `match`, not null
  coalescing or optional chaining.
- **Line breaks.** In a statement, `?` and `:` can start or end a line
  (§3.6.2).
- **Living documentation.** When a function returns a conditional expression
  directly, or an `if` statement returns one of two values, generated documentation renders it as a two-row `when` /
  `_otherwise_` table (or separate `when` / `_otherwise_` sections with fenced
  `trulic` blocks when a part spans multiple lines) linked to covering
  verification rows. An inline ternary inside a larger formula renders in
  canonical `cond ? a : b` syntax.

```trulic emit
module Docs.TernaryConditional

pure DiscountRate(vip: Boolean): Rational
{
  return vip ? 0.20 : 0.00

  verify "rates" {
    (true) == 0.20
    (false) == 0.00
  }
}
```

```trulic emit
module Docs.IfChains

pure StatementSign(n: Integer): Integer
{
    if (n < 0) {
        return -1
    } else if (n == 0) {
        return 0
    }
    return 1

    verify "signs" {
        (-1) == -1
        (0) == 0
        (1) == 1
    }
}

pure ValueSign(n: Integer): Integer
{
    return n < 0 ? -1 : (n == 0 ? 0 : 1)

    verify "signs" {
        (-1) == -1
        (0) == 0
        (1) == 1
    }
}
```

## 4.3 Operators See Plain Values

Arithmetic and comparison operators always operate on **plain values**, never on
`Result<T, E>`. There is no ambient operator lifting: `a + b`'s type and rejection
behavior never depend on invisible context, in keeping with the language's
explicitness stance.

A fallible sub-expression rejects at its own call boundary (`rejects`
propagation) and the operator that follows sees the unwrapped value. A
statement evaluates each operand and argument that it reaches once, left to
right, in the order the source writes it
([ADR-0072](adr/0072-operands-run-once-in-source-order.md)). The first
rejection or defect ends the statement, and a later operand does not run: the
caller returns a callee's rejection, and a landing rejects as §3.3 says. In
`(n + 9223372036854775800) - Risky(n)` the sum overflows before `Risky` runs,
and in `Quiet(n) - Loud(n)` a rejection of `Quiet` stops `Loud`. A record or a
case built by name runs its fields in the order the source writes them, not in
the order of its declaration. A `with` runs its values and indexes as written
too, also where a nested or indexed path rebuilds a field in one place: in
`r with { A.X: n, B: Risky(n), A.Y: Loud(n) }`, `Risky` runs before `Loud`. An emitting callee's value is read the same way,
and its intents join the caller's in that order (§7.2.1). So `Risky(n) + 1`,
`Risky(Risky(n))`, `Box { Value: Risky(n) }`, `Risky(n).Text` and a `match`
over an emitting call all see the value.

The propagation is part of the statement, so it cannot reach a position that
the statement evaluates only on SOME paths. A rejecting or emitting call in a
branch of `?:`, an arm of a `match` expression, a guard of a `match` of either
form, the right operand of `&&` or `||`, a lambda body or a decision-table row
is therefore refused with **`TRULIC2139`**.
The remedy is the statement form of `if` or `match`, whose blocks propagate on
their own; a `let` before the expression also works, and it runs the call on
every path, which is a different program when the test was meant to gate it.

Some positions are outside this lowering, and each refuses a rejecting or
emitting call with **`TRULIC2141`** at the call, outside the handling form
(§4.2). A `check` condition is lowered as a plain predicate, with no statement to
propagate a rejection through: a
function's `check` condition refuses a callee rejecting on the function's channel or
emitting, and the `check` of a type alias, a shape, an entity or a transition
arrow, which carries no channel, refuses a callee rejecting on any channel or
emitting. The other positions are lowered as values with no channel and no
intents, so they refuse a callee rejecting on any channel or emitting: a
transition arrow's target payload and `with` values, every position of a fact,
a block's `init { … }` record,
a `verify` row and an `example` value. A
civil conversion that rejects (`at.at(zone)`, §3.1) is such a call in each of
these positions. The remedy depends on the position: in a `check` condition, a `with`,
a target payload, a fact or an `init` record, bind the call in a function body
and test its value there; in a row or an example value, write the value the call returns, or a `match` over a call that
has a handling form, with an arm for each kind:
`(6) == match One(3) { E.Zero => 0, E.Bad(w) => 0, v => v }`.
In a row the refusal covers each input, the `==` or ordering value, an
`is { … }` field or predicate, an `emits` value and a `rejects` payload, in the rows of a
function, an alias and a `transitions` block; the subject keyword applied,
`it(3)` or a bare `it` over a function that takes no arguments, is judged as
the call to the function under test; and a `verify … forall` row is not
lowered (§6.9).

A rejecting call that does not emit and is the SUBJECT of a `match` is the
handling form (§4.2) and is not propagated: its arms see the kinds and the
success value.

Equality on `String` is ordinal (§3.1.2); on `Decimal` it is value-based and
scale-insignificant (§3.1.3).

## 4.4 Capability Access in Contextual Functions

Capabilities are accessed as named parameters within contextual functions:

```trulic ignore
contextual ProcessOrder(order: Order): Receipt
  rejects OrderError
  using [Moment, CauseId] {
  // Access capabilities directly by name
  let timestamp = Moment
  let correlationId = CauseId

  // Use in logic...
}
```

See [Available capabilities](#available-capabilities) for the Trulic and host types of `Moment`, `CauseId` and `Collation`.

### Who may call a contextual function

A capability is a **parameter**, so a call must supply it. The generated code
appends one required parameter per declared capability (ADR-0011), and a call
site fills those parameters from the capabilities the **caller** declares. That
gives one rule with two halves:

- A `pure` function declares no capability, so it cannot call a `contextual`
  function that declares one.
- A `contextual` function may call only a `contextual` function whose `using`
  set its own `using` set covers.
- An `extern` function declares no capability either, and it cannot take one:
  its `check` clauses must call only functions that require none. An `extern`
  that became `contextual` would stop being host-implemented ([ADR-0005](adr/0005-extern-host-implemented-not-host-callable.md)).

Analysis refuses all three as the error **TRULIC2119**, which names the
caller, the callee and every capability the caller cannot supply. For a `pure`
or a `contextual` caller the remedy is that caller's own `using [...]` clause:
declare the caller `contextual` with the capability, or call a function that
requires none. For an `extern` caller only the second remedy applies.

```trulic fails TRULIC2119
module Docs.CapabilityScope

contextual Stamp(s: String): String
  using [Moment]
{
  return s

  verify "stamp" {
    ("x") == "x"
  }
}

pure Caller(s: String): String
{
  return Stamp(s)

  verify "caller" {
    ("p") == "p"
  }
}
```

A `contextual` function that declares **no** capability is callable from
anywhere: it takes no capability parameter, so there is nothing to supply.

The same rule applies to a bare call and a call through an import
qualifier. A **pattern** is not a call site. `Ready(a) =>` in a `match` arm or row binds a
payload, so a variant that shares a `contextual` function's name is legal.

#### Where the rule stops

TRULIC2119 reads the capability set of the enclosing **function or transition
block**, not a declaration that shares its name. Transition checks, rejection
values, target payloads and field updates use the block's `using [...]` clause.
A block's record seed
(`init { … }`) and its facts hold **no** capability, whatever the block's
`using [...]` says: `Initial`, `Apply` and `Replay` take the record and the
facts and nothing else, so a capability-bearing call there is `TRULIC2119`. A declaration's own
`check` (a `shape`, an `entity` or a refined `type` alias) holds no capability
either, because it runs wherever a value of the type is built, so a
capability-bearing call there is `TRULIC2119`. Each of these declarations
shares a namespace with nothing, so a `shape Guard` and a `pure Guard` both
answer to `App.Guard`, and the shape's `check` keeps the shape's scope.

A function or transition row supplies its declared capabilities to calls in the expectation (§6.1.2).
A call that needs another capability gives `TRULIC2119`. A named call in the
row inputs has no capability to inherit. An alias row, a row of facts and
an `example` value also supply none.

The compiler resolves names in every declaration tag argument. Where a tag
becomes a .NET attribute, its arguments must be constants (§9.2). Other tag
arguments describe metadata and do not execute a call.

A `forall` row is outside the rule. It never becomes host code,
so a `contextual` call in one runs on the frozen capability values §6.5
describes.

## 4.6 Typed .NET calls

Call the static method on `<ModuleLeaf>Functions` with domain values.
For a [constrained alias](#33-constrained-aliases-validated-types), call
`Create` first so the host can handle an invalid input separately.

Here, zero fails the quantity check. Eleven is a valid quantity, but the
rule refuses the order. Ten succeeds.

```trulic emit
module Shop.Shipping

type Quantity: Integer
    check value > 0 rejects InvalidQuantity
    verify "positive quantities" {
        (0) rejects InvalidQuantity
        (1) == 1
    }

error OrderError {
    LimitExceeded
}

shape Receipt {
    Units: Integer
}

pure Ship(qty: Quantity): Receipt
    rejects OrderError
    check qty <= 10 rejects OrderError.LimitExceeded
{
    return Receipt { Units: qty }

    verify "per order limit" {
        (11) rejects OrderError.LimitExceeded
        (10) is { Units: 10 }
    }
}
```

The host chooses how to combine the two errors. This adapter keeps the
specific reason in each case.

```csharp
using Shop.Shipping;
using Trulic.Runtime;

public abstract record Shipment
{
    public sealed record Invalid(Quantity.Rejection Reason) : Shipment;
    public sealed record Refused(OrderError Reason) : Shipment;
    public sealed record Sent(Receipt Receipt) : Shipment;

    public static Shipment Submit(long raw)
    {
        Result<Quantity, Quantity.Rejection> qty = Quantity.Create(raw);
        if (qty.IsError) return new Invalid(qty.Error);

        Result<Receipt, OrderError> order = ShippingFunctions.Ship(qty.Value);
        return order.IsError ? new Refused(order.Error) : new Sent(order.Value);
    }
}
```

For a rule with success type `T`, the generated method returns `T` or,
when the rule can reject, `Result<T, E>`. In this example, `E` is `OrderError`.
When rejections have several owners, `E` is the generated
`<Function>Rejection` union ([§4.2](#42-signature--return-types)).
When the rule emits, the success type in either signature becomes
`DomainOutcome<T>` (§7.4). A rejection carries no events.

**For raw input**, expose a public type ([§2](#2-file-structure--modules)). Use the [boundary parsers](guide/integration/README.md#153-accumulating-boundary-validation). `Parse`
returns `ParseResult<T>` and accepts raw input or an `Input<T>`. `ParseInput`
(and `Input.From<T>` / `JsonSerializer.Deserialize<Input<T>>`) returns
`Input<T>`, deferring required-field and cross-field checks until `input.Parse()`
or `T.Parse(input)` as described in the usage guide. Both entry points report
structured `ParseError`s with dot-and-indexer paths (respecting `boundary.casing`
in `trulic.json`) and subtree redaction for tags with `redacts`. A field (an
error's too), an alias base or a union's type case (§3.5.3) whose type cannot be
composed into an element parser fails the build with `TRULIC2052`. That `ParseError` / `ParseResult` shape is a versioned
contract: see `docs/spec/parse-result.schema.json`, `docs/parse-codes.md`, and the
"Accumulating boundary validation" section of the usage guide.

**Direct calls.** Before a public function or transition runs a check, it
validates its arguments, including the state, command, and required capabilities.
A null reference throws `ArgumentNullException`. An undeclared enum value
throws `ArgumentOutOfRangeException`. Neither supplies a business rejection.
[Alias guards](#33-constrained-aliases-validated-types) retain their own errors.
Use `Option.None<T>()` for absence.

The same rules apply inside records, union payloads and containers. A host
can construct a plain C# record or copy it with `with`. The call checks even
fields the rule ignores. A checked record's `Create` and `With` validate the
fields before its first predicate. `Replay` checks each command or event
before its step and stops at the first rejection. A malformed extern result
follows the [extern fault contract](#41-function-kinds).

The cost depends on the values a call must inspect. A scalar guard takes
constant time. A list of `n` records requires an O(n) walk for fixed-size records,
even if the rule only reads `Length`.
A public method checks .NET callers even in the same assembly.
Only a generated call to the internal function body skips those checks.

**An untouched .NET slot has no outcome.** For `default(Result<T, E>)`, both
`IsOk` and `IsError` are false. Neither payload exists. For
`default(ParseResult<T>)`, `IsSuccess` is false and `Errors` is empty.
A completed failure has at least one error. A successful parse can contain
zero. The success factory throws `ArgumentNullException` for null.

On either untouched slot, payload access and `Match` throw
`InvalidOperationException`. So do `Map`, `Bind` and `MapError` on an
untouched `Result`. No callback runs. The parse schema describes completed
parses only. [ADR-0074](adr/0074-dotnet-caller-contract.md) explains why.

## 4.7 Decision Tables (Combinatorial Logic)

A `match` over two or more inputs is a decision table: a declarative syntax for combinatorial business rules where several inputs determine an output value. It replaces nested if/else chains with a grid that is easier to verify and maintain, and the generated guide shows it as a table. A decision over one input is a `match` with one subject (§4.7.6); both forms share the checks of this section ([ADR-0081](adr/0081-match-decides-over-one-or-more-inputs.md)).

### 4.7.1 Motivation

Implementing combinatorial rules (pricing grids, insurance tiers, shipping rates) using nested conditionals leads to:

- **Readability Issues**: Nested logic scatters return values across the screen, making it difficult to verify correctness
- **Correctness Gaps**: Detecting unreachable branches (shadowing) or missing cases (gaps) in complex nested logic is mathematically difficult
- **Scattered Outcomes**: Each nested branch is a separate outcome a row must take, scattered across the code, for what is conceptually a single "lookup" operation; a table states every outcome as one row of one grid

### 4.7.2 Syntax

A `match` takes a parenthesized list of two or more inputs and tests rows of patterns against them. Each row has one pattern for each input and maps to a result value:

```trulic
type ZipCode: String
  check value.Length == 5 rejects InvalidZipCode("ZipCode must be 5 characters")

type WeightKg: Decimal
  check value > 0.0 rejects InvalidWeight("weight must be positive")

type Money: Decimal
  check value >= 0.0 rejects InvalidMoney("money must be non-negative")

pure CalculateShipping(zip: ZipCode, weight: WeightKg): Money {
  return match (zip, weight) {
    // ZipCode (String)    WeightKg (Decimal)  => Cost
    ("90210",              _)                  => 50.00   // Beverly Hills surcharge
    ("10001",              > 10.0)             => 25.00   // NYC Heavy
    ("10001",              _)                  => 15.00   // NYC Light
    (_,                    > 50.0)             => 100.00  // Heavy anywhere else
    (_,                    _)                  => 10.00   // Standard flat rate
  }
}
```

Tables support:

- **Finite Domains**: Boolean and finite unions/enums (including aliases constrained to finite sets)
- **Bounded Open Domains**: Numeric/string/date aliases are allowed when predicates define explicit lower/upper bounds for the table domain
- **Aliases**: User-defined constrained types (e.g., ZipCode, WeightKg, Email)
- **Wildcards**: `_` matches any value
- **Comparison Predicates**: `> value`, `>= value`, `< value`, `<= value`
- **Literal Matches**: Exact value comparisons

**Inputs.** An input is a name or a field path, such as `order.Zip`. Each input runs once, from left to right, before the first row is tested. Another expression, such as a call or arithmetic, is `TRULIC2226`: name it with a `let` before the `match`, so that the step has a name in the guide and in the evidence. One input is the subject of a plain `match` (§4.7.6), so `match (x)` is a `match` over the parenthesized value `x`, and `match ()` is a parse error. A `match` over several inputs gives a value, so it cannot stand as a statement.

**A row can reject.** Where the `match` is the whole value of a `return` or a `let` in a function, a row result can be `reject E.Kind`. The first row that matches decides, so a success row above a rejection row takes the inputs that both match. A rejecting row elsewhere is `TRULIC2050`. The same holds for an arm of a `match` over one input.

```trulic emit
module Docs.ShippingRows

error ShippingError {
  UnsupportedZip
}

shape Order {
  Zip: String
  Subtotal: Decimal
}

pure Shipping(order: Order): Decimal
  rejects ShippingError
{
  return match (order.Zip, order.Subtotal) {
    ("90210", _)         => 15.00
    ("10001", >= 100.00) => 0.00
    ("00000", _)         => reject ShippingError.UnsupportedZip
    (_, _)               => 10.00
  }

  verify "rates" {
    (Order { Zip: "90210", Subtotal: 5.00 }) == 15.00
    (Order { Zip: "10001", Subtotal: 150.00 }) == 0.00
    (Order { Zip: "00000", Subtotal: 5.00 }) rejects ShippingError.UnsupportedZip
    (Order { Zip: "12345", Subtotal: 5.00 }) == 10.00
  }
}
```

**The retired `table` keyword.** `table` stays reserved. A decision written `table (…) { … }` is `TRULIC2225`, and `trulic compile fix` rewrites it and keeps its comments: one column becomes `match x { p => r }`, and several columns become `match (…)`.

**The operand of a comparison predicate.** The parser reads a **postfix expression**: a literal, a name, a qualified name, a construction (`Row { X: 1 }`), or a parenthesized expression, followed by any number of `.member` and `(args)` suffixes. So `> limits.Heavy`, `> cap(zone)`, `> rows.Length` and `> (base + margin)` are each one operand. A minus sign before a number literal is part of the operand, so `< -1` is `< (-1)` and `>= -0.5` is `>= (-0.5)`. An operand that opens with any other form — a list literal, `None`, `Some(x)`, an `if` or a `match` — is a parse error, and parentheses give it a spelling the parser reads: `> (-limit)`.

The operand is a postfix expression and **not** an arithmetic one. An infix operator after it belongs to the *enclosing* expression, so `> limits.Heavy + 1` reads as `(_ > limits.Heavy) + 1` and reaches the host compiler as a reference to the synthetic placeholder. Parenthesize to keep the arithmetic inside the operand: `> (limits.Heavy + 1)`. That fixes the *association* only: the operand is still not a constant, so the next paragraph refuses it.

A comparison operand is a constant: a literal, a named constant, or arithmetic over them. Any other operand is `TRULIC2158` in a cell, as in a `match` arm (§3.15.2). Subject typing is enforced separately: a comparison predicate over a resolved nonnumeric subject, including `String`, stops at `TRULIC2101` as §4.7.6 states.

**Each row has one cell per input.** If the counts differ, `TRULIC2191` points to the row and reports both counts.

**Input cells are typed against their column.** A cell is a pattern and is tested exactly as a `match` arm's pattern is (§4.7.3, "How a table runs"), so it answers to the declared type of the column it sits under. Two faults are refused with **`TRULIC2101`** (error, non-overridable): a cell whose literal class the column cannot admit, and an integral cell outside the range of the column host type. It is the same code, the same class table and the same range test §4.7.6's "Literal arms are typed against the subject" states for a `match` arm, with the column in the subject's place. The message names the row, the column and both types:

```trulic ignore
match (n, b) {            // n: Integer, b: Integer
  (true,  1)    => 1      // TRULIC2101 - a Boolean literal can never match an Integer
  (1,     9223372036854775808)  => 2   // TRULIC2101 - outside the 64-bit range of an Integer
  (_,     _)    => 0
}
```

A cell takes no target typing. A comparison **expression** reads its string literal as the other operand's type, so `w < "PT24H"` over a `Duration` compares two durations; a cell has no such reading, because `Duration` lowers to a host type with no constant-pattern spelling. So `(< "PT24H")` over a `Duration` column is `TRULIC2101`, exactly as the same arm in a `match` is, and the remedy is a guard or a wildcard. `Date`, `Time`, `Instant`, `LocalDateTime`, `CalendarDuration`, `Uuid` and `Bytes` read the same way.

**What an input names decides the type of its column.** A name takes the type of its binder, on the terms §4.7.6 lists for a subject, and a field path takes the declared type of its last field, so `match (order.Zip, self.Limit)` reads two declared fields. An input whose type does not resolve is skipped rather than guessed at. A union-typed column takes its variants as cells, and a literal inside a variant payload is typed by that payload's declared type.

### 4.7.3 Semantics & Tooling Guarantees

A decision must give a result for each input that can reach it. This rule applies to a `match` over one input and over several.

1. **Coverage.** Analysis checks the patterns. The verifier checks remaining gaps against the declared types, inherited checks, earlier checks, local definitions and conditions on the path.
   A complete decision needs no wildcard. For example, `< 20` and `>= 20` cover every integer.
   With `> 20` instead, the verifier reports `kg = 20` unless an earlier condition excludes it.
   A witness gives `failed` even if the uncovered region has no bound.
   If the verifier cannot establish coverage, the result stays `refused` or `unverified`. Add an unguarded fallback that covers every input.
   **TRULIC3027** stops the build in both cases. Neither a severity override nor `verify.failOn` can remove this error.
   The analysis warnings `TRULIC2014`, `TRULIC2030` and `TRULIC2102` do not decide this check.
2. **Reachability.** An admitted input must match the arm and miss all earlier arms, with one exception for a necessary fallback.
   A `match` without arm guards can need a catch-all to cover the full input domain for a proof (§6.9.2).
   For example, after `check n > 10`, the arm `> 5` takes every admitted input. The proof still needs the fallback for `n <= 5`.
   The reach check passes without a witness only if the fallback can win in first-match order without the input restrictions.
   The fallback stays dead and earns no coverage credit. A fully shadowed arm fails. A refusal to prove reachability leaves the reason in the result.
   Analysis warns about rows after a complete cover (`TRULIC2013`) and unreachable match arms (§4.7.6).
3. **Order.** The first arm that matches determines the result. Partial overlap is legal even when the results differ.

The verifier can check named inputs of type `Boolean`, `Integer`, `Decimal`, `Rational`, aliases of those types, enums and unions with payload-free cases.
It uses the effective cases of the union. Patterns that cover each case and its payload can also establish coverage without a fallback.
For a `String`, it can check equality with a literal and compare `.Length` with an integer literal.
A local name for a `String` field keeps the field's checks. After `let zip = order.Zip`, the inputs in `match (zip, order.Zip)` must have the same value.
The length counts Unicode code points (§3.1.2). A witness outside the listed literals must also satisfy the length constraints.
A format test, a comparison between two strings or a call such as `startsWith` can prevent a proof.
If a guard compares two `String` values, the verifier can refuse to give an input for a row even when the guard names other fields.
It can still prove coverage if the rows cover all inputs without that guard.
The right side of `&&` requires a true left side. The right side of `||` requires a false left side.
A callback parameter type alone cannot show which elements reach a decision. In that case the verifier declines to give an input.
A fallback establishes coverage even when the verifier cannot check the reachability of each row.
For guards and structural coverage, see §4.7.6.

**How a table runs.** The table stages each input once and tests its rows in source order, as a `match` tests its arms. A row's test is the conjunction of its cells' tests, and the first row whose test holds gives the result. When no row holds, the table throws `InvalidOperationException("Non-exhaustive match")`, as a `match` does. The emitted code never relies on what C# judges exhaustive, so a table that only Trulic sees as total compiles without a warning. A table that is the whole value of a `return` or a `let` allocates nothing. A table nested in a larger expression runs as an immediately invoked delegate, as a nested `match` does. A `match` over one Boolean whose two arms are `true` and `false` emits as a direct switch.

Example of shadowing (verified defect):

```trulic ignore
// ❌ Verified defect: Row 2 is unreachable (shadowed by Row 1)
match (zip, weight) {
  (_,      _)        => 10.00   // Matches everything
  ("10001", > 10.0)  => 25.00   // ❌ Never reachable
}
```

### 4.7.4 Verification Obligations

Each row of a table is an outcome a verify row must take, like each arm of a `match` (§6.6.1, `TRULIC3005`): a table of five rows needs rows whose inputs land on each of the five, whatever value each returns (`OutcomeObligationTests.EachKindOfOutcome_IsNamedAsWritten` names an untaken table row as ``table row `…` ``). A row the reachability check proves no input reaches is reported as unreachable instead, and owes no verify row.

**Reasoning**: If a table can return 5 different rates, the developer must provide verifications that land on each rule, to prove each is reachable and correct.

Example:

```trulic ignore
pure CalculateShipping(zip: ZipCode, weight: WeightKg): Money
{
  return match (zip, weight) {
    ("90210", _)      => 50.00
    ("10001", > 10.0) => 25.00
    ("10001", _)      => 15.00
    (_,       > 50.0) => 100.00
    (_,       _)      => 10.00
  }

  verify "Shipping Rates" {
    // One row per table row: each is an outcome (TRULIC3005)
    ("90210", 5.0)   == 50.00   // Beverly Hills
    ("10001", 15.0)  == 25.00   // NYC Heavy
    ("10001", 5.0)   == 15.00   // NYC Light
    ("12345", 60.0)  == 100.00  // Heavy elsewhere
    ("12345", 5.0)   == 10.00   // Standard
  }
}
```

**Key Properties**:

- Each live row needs evidence (§6.6.1, `TRULIC3005`). The same [reachability rule](#473-semantics--tooling-guarantees) applies to both forms.
- A table adds `rows − 1` to the function's cyclomatic complexity, as a `match` adds `arms − 1` (§6.6.2)
- A `forall` claim and the equivalence check of a mutant read the table's result in the same first-match order, as they read a `match` (§6.9.2)

### 4.7.5 One Input or Several

A `match` over one input lists arms; a `match` over several inputs lists rows. Both forms have the same checks:

| Feature                   | `match x { … }`    | `match (a, b) { … }`               |
| ------------------------- | ------------------ | ---------------------------------- |
| **Visual Structure**      | Linear list        | Grid-like rows                     |
| **Multi-Variable Input**  | Requires guards    | One column per input               |
| **Coverage**              | Every admitted input (§4.7.3) | Every admitted combination (§4.7.3) |
| **Reachability**          | First matching arm | First matching row                 |
| **Outcomes Owed a Row**   | Each arm           | Each row                           |

Add a column when a second input decides the result. The coverage, the proof and the order of results stay the same.

`match` and the `is` predicate used in `verify` blocks (§6.3) form a **pattern-matching family**: a shared mental model (patterns describing data) with two mechanisms (case analysis over one or more inputs, and a shape-level predicate). See Design Principle #8 in [design-philosophy.md](./design-philosophy.md) for why a decision over several inputs is not a separate construct.

### 4.7.6 Predicate Patterns in `match`

Beyond union variants, `match` arms admit the same non-variant pattern grammar as the rows of a `match` over several inputs, so a single input can be classified by predicate:

- **Wildcards**: `_` matches any value
- **Comparison Predicates**: `> value`, `>= value`, `< value`, `<= value` — the operand grammar is the one §4.7.2 states
- **Literal Matches**: exact value comparisons

Each pattern is checked against the type of the position it matches, as [§3.15.12](#31512-patterns-are-checked-against-their-position) states: a literal or comparison operand of another scalar than the subject's can never match and is refused.

```trulic
type Money: Decimal

pure DiscountTier(amount: Money): String {
  return match amount {
    >= 1000.00 => "platinum"
    >= 100.00  => "gold"
    _          => "standard"
  }
}
```

**A lowercase name binds; a PascalCase name is a case.** The case of a name in a pattern decides what it is (#1241, [ADR-0040](adr/0040-one-pattern-grammar-read-by-case.md)). The grammar of a pattern is:

```text
pattern := _ | literal | > v | name | Case [name] [payload] | { path: pattern }
literal := unsigned-literal | - numeric-literal
path    := Field | Field . path
```

A pattern binds a name once, at any depth and over any number of inputs:
`(Some(x), Some(x)) => x` is `TRULIC2003` at the second `x`. Write `_` for a
value that nothing reads.

A field of a record pattern may be a path. `Box { In.A: 3 }` reads the field
at the end of the path, as the nested destructure `Box { In: { A: 3 } }`
does, in a record's pattern, a case's payload and a table cell alike. Paths
that share a head read one value: `In.A: 3, In.B: 2` is `In: { A: 3, B: 2 }`.
A segment that the record before it does not declare is `TRULIC2123` at
that segment, and so is a segment after a union, whose fields its cases
hold. A pattern reads a value that exists, so a path reads through it. A
construction, an `example`, an `init { … }` and a tag's arguments build a
record from nothing, so no value holds the other fields a path would keep,
and a path there is `TRULIC2010` (§5.6). A transition's source reads no
nested destructure, so it reads no path either (`TRULIC1014`).

A signed numeric literal is one literal pattern whose value includes the sign.
The fold applies at the top of a `match` arm or decision-table cell and in every nested
payload or field pattern. Parentheses around the unsigned digits are transparent,
so `-(1)` is the same literal pattern as `-1`; a second sign, as in `-(-1)`, is
refused at parse with `TRULIC1001`. A negative number in an expression remains
unary negation, including `-(-1)`. After a comparison, `> -1` and `> (-1)` are the same.

The pattern of an arm has no `&&`, `||` or `!`, so `> 5 && < 10 =>` is `TRULIC1001`. Write a
range as a guard, `_ when n > 5 && n < 10 =>`, and write one arm for each alternative. An arm
over several inputs has no guard, so name the range before the `match` and match it with `true`.
A field of an expectation in a `verify` row takes a chain (`Total: > 30.00 && < 100.00`, §6.3.1).

- A **lowercase name** binds. At the top of an arm or a decision-table cell it binds the whole subject and matches every value, so `n => n + 1` is the arm that closes a match; in a payload position, as in `Circle(r)`, `Some(v)` or `Hold { V: v }`, it binds the value there, at any depth. A name that spells a case of its position when case is ignored, `draft =>` over a `Status` that declares `Draft`, is **`TRULIC2190`**, an error at the name: it binds every value, so the arm does not test the case, and when nothing reads the name, no earlier pattern names the case, and the other arms still cover the rest, the editor's quick fix writes the case. The rule reads every position above, over a union, an enum, an error and an `Option`, and at the top of an arm of the handling form also the kinds of the callee's error union (§4.2). A name written after a case (`Draft draft`) binds what the case matched and is not read.
- A **PascalCase name** is always a case: a variant of the position's union or enum, or a type case (§3.5.3). A case may be followed by a lowercase name that binds the value it matches, and by its payload: `Ready r`, `Card c { Number: n }`. A type case binds a value of its type and destructures through that type's fields, and takes no positional payload (§3.5.3); a case with type arguments is written with them, as `List<Money> xs`.
- A PascalCase name the position does not declare can never match and is refused at the pattern: one that another visible union declares is `TRULIC2098`, which names that union, and one nothing declares, a type's name, or `Some`/`None` over a subject that is no `Option`, is `TRULIC2100` (both errors, non-overridable). The message names the lowercase binder to write instead.

A value name always starts lowercase, so a binder can never be mistaken for a case: a parameter, an entry parameter, a lambda parameter, a `forall` binding or an arm binding spelled in PascalCase is `TRULIC2165`, once, at its declaration. The message names the rename, and `trulic compile fix` applies it to the declaration, every read of it and, for a parameter, every argument label.

```trulic ignore
match n {                      // n: Integer
  0 => 1
  m => m * 2                   // binds the subject, and closes the match
}

match o {                      // o: Option<Status>
  Some(Online) => 1            // the case Status.Online
  Some(Red) => 2               // TRULIC2098 — Red is a case of Color, not of Status
  Some(s) => 3                 // binds the payload
  None => 0
}
```

Over a call that can reject and does not emit, a lowercase name at the top of an arm binds the success value (the handling form, §4.2). A case there names a kind of the callee's error union, unqualified or qualified by the union's name, or a case of the success value. A PascalCase name that is neither, such as the success type's own name, is refused at the pattern. A lowercase name that spells a kind, ignoring case (`empty =>` over a callee that rejects `Fault.Empty`), still binds the success value, and is `TRULIC2190` because it spells the kind; the kind comes before a case of the success value of the same spelling.

**A record pattern reads fields.** The braces of a pattern hold field names, not the entries of a map: `Map { "c": 3 }` in an arm is a parse error. Bind the map and read the entry in a guard, `m when m.containsKey("c") => …`.

**Field patterns over a built-in scalar.** A field pattern over a built-in scalar, `Scalar { Member: pattern }`, reads the scalar's members that take no argument and say something about it: the time components and calendar members of §3.1 (`Date { Year: y }`, `Time { Hour: 12 }`, `Date { DaysInMonth: 31 }`), the `Length` of a `String` or a `Bytes` (`String { Length: 0 }`), and `Text`, which every value carries (`Integer { Text: "5" }`) (#1249). `TRULIC2123` names the members a pattern over a given scalar reads. Each field reads its member exactly as `s.Member` does in an expression, with the same type and the same meaning, and its sub-pattern is checked against that type (§3.15.12). The head may spell the position's declared type or any type in that type's base chain. For `type Name: String` and `type Name2: Name`, a `Name2` position accepts `Name2`, `Name`, and `String` heads. It refuses a sibling alias and an alias narrower than the position with `TRULIC2147`, consistent with nominal isolation (§3.3.1). A pattern with no head, `{ Length: n }`, is typed as its position, so it reads the same members and closes a `match` as the base-spelled head does.

- A member the scalar does not carry, or a host member the language does not declare (`Uuid { Variant: 1 }`), is `TRULIC2123` at the field. A member that takes an argument (`Date { daysUntil: 1 }`) is `TRULIC2120`; read it in a guard.
- A field pattern whose every field binds a name or is `_` matches every value, so it closes a `match`: `String { Length: n } => n` is exhaustive. One that constrains a field is partial: `String { Length: 0 }` alone leaves the other strings uncovered, so analysis can warn with `TRULIC2102` before the build checks coverage (§4.7.3). An arm after a pattern that matches every value is unreachable, `TRULIC2049` (warning).

```trulic emit
module Docs.ScalarFieldPattern

pure Size(s: String): String
{
  return match s {
    String { Length: 0 } => "empty"
    String { Length: 1 } => "one"
    String { Length: n } => n.Text
  }

  verify "code points, not UTF-16 units" {
    ("") == "empty"
    ("👍") == "one"
    ("ab") == "2"
  }
}
```

**Aliased subjects.** A subject typed by a constrained alias is matched in the domain the alias renames. Over a primitive base that means the predicate and literal patterns above compare against the base value; over a **union** base it means the union's variants are the subject's patterns, in every spelling — bare, union-qualified, positional, and named-record — and through a chain of aliases:

```trulic ignore
union Status { Draft, Active(Level: Integer) }
type StatusAlias: Status

match s {                      // s: StatusAlias
  Draft => 0                   // Status's variants are StatusAlias's patterns
  Active(k) => k
  _ => -1
}
```

The same holds for an alias over an `error` union and for an alias-typed decision-table column.

Alias construction and widening follow the full chain. The emitter spells each
landing and unwrap explicitly because C# does not chain user-defined
conversions. Calls, returns, container elements, updates, and verification rows
therefore use the same alias conversion plan at any depth.

**Ordered first-match.** Arms evaluate strictly top-to-bottom and the **first** arm whose pattern matches — and whose guard, if any, holds — wins; no later arm is consulted. This one rule governs *every* arm, guarded or not:

- An arm's **pattern is tested first, then its guard**. A guard (`when cond`) is an ordinary `Boolean` expression over the values the pattern bound; it never re-selects the arm, it only vetoes it. A guard of another type is `TRULIC2004` at the guard.
- A **guard that evaluates false falls through** to the next arm — exactly as if the pattern had not matched. The subject is then re-tested against the following arms in order.
- Because order is significant, place the most specific arms first. A guarded arm and an unguarded arm for the same shape are *not* interchangeable: the guarded one may fall through, the unguarded one always commits.

```trulic emit
module Docs.Booking

union Booking {
    Confirmed(At: Integer)
    Pending
}

pure Timeliness(booking: Booking, cutoff: Integer): String
{
    return match booking {
        Confirmed(at) when at > cutoff => "late"    // pattern matches, guard decides
        Confirmed(_) => "ontime"                    // reached only when that guard was false
        Pending => "waiting"
    }

    verify "the guard decides between two arms on the same variant" {
        (Booking.Confirmed(9), 5) == "late"
        (Booking.Confirmed(3), 5) == "ontime"
        (Booking.Pending, 5) == "waiting"
    }
}
```

Guards are pure functions of already-bound values. **Capability access (`Moment`, `CauseId`, `Collation`) is refused inside a guard** — a capability read would make arm order observable and defeat the reorderability the ordered-first-match rule relies on. Bind the capability in a `let` before the match and reference the binding:

```trulic emit
module Docs.BookingNow

union Slot {
    Confirmed(At: Instant)
    Pending
}

contextual Timeliness(slot: Slot): String
    using [Moment]
{
    let now = Moment                              // bind once, in the body
    return match slot {
        Confirmed(at) when at > now => "late"
        _ => "ontime"
    }

    verify "the bound capability decides the arm" {
        (Slot.Confirmed(Instant("2026-01-02T00:00:00Z")), Moment: "2026-01-01T00:00:00Z") == "late"
        (Slot.Confirmed(Instant("2025-12-31T00:00:00Z")), Moment: "2026-01-01T00:00:00Z") == "ontime"
    }
    verify "a slot with no instant never reaches the guard" {
        (Slot.Pending, Moment: "2026-01-01T00:00:00Z") == "ontime"
    }
}
```

A capability inside a guard is refused with `TRULIC2085` (fail-closed, non-overridable), naming the capability and pointing at the body binding.

A guard is a decision point in its own right: it adds to the function's complexity (§6.6.2), and each leaf of its `&&` / `||` chain has a false and a true outcome the runtime records. So two rows that land on the same arm for different reasons, vetoed at the first conjunct versus the second, take different outcomes, and each leaf side is one the outcome obligation names when no row takes it (§6.6.1, `OutcomeObligationTests.EachKindOfOutcome_IsNamedAsWritten`).

**Exhaustiveness.** A `match` must account for every input, and there are four shapes of the rule:

- **Variant matches** must cover every variant of the union. A missing case is `TRULIC2077`, a locked error naming the union and the uncovered variant. The editor's quick fix adds one arm per missing case after the written arms, with `___` as its result. It keeps every guard and adds no catch-all. The guard-cover proof fragment below is the exception. Codegen retains the non-exhaustive throw as a fallback. Coverage is read across the **arms that name one variant**, and the two tables below state it per pattern shape and per closure form.
- **Predicate matches** — dispatch on comparison predicates (`>`, `>=`, `<`, `<=`) over a numeric domain — close when their intervals cover it: the host range of an `Integer` or a `Decimal`, and every value of a `Rational`, which has no bound. Analysis warns with `TRULIC2030` about a possible gap. The build checks the admitted inputs (§4.7.3).
- **Value matches** use unguarded literal arms over a scalar subject, or the arms of an `Option`. Analysis can warn with `TRULIC2102`. The build checks the admitted inputs (§4.7.3). For example, `match n { 1 => …  2 => … }` leaves a gap over `Integer` unless a constraint excludes all other values.
- **Guarded matches** — a match carrying any `when` guard — must be closed by its **unguarded** arms. A guard is an arbitrary runtime predicate, so a guarded arm may fail to fire; if nothing unguarded covers the domain, every guard being false leaves no arm to run. That is refused with `TRULIC2097` (error, non-overridable), naming the subject and the offending arm. Both totality codes read the same coverage tables below, so the diagnostics cannot disagree about one program. A guarded match that the guard-cover proof of `trulic compile` answers is the exception (#605): `TRULIC2097` leaves it to that proof, which reports it Verified when the guards cover every input and Failed when they do not. The proof answers a match in executable code (a function body, a `check` clause, a transition arrow) whose subject is a name in scope, not a `let`, whose type is `Integer`, `Decimal`, `Rational` or a union (not an enum), directly or through an alias, and whose arms are in the forms the proof states; an arm the emitter drops (§3.15.12) is not read, as the proof does not encode it. Each pattern is `_`, a numeric literal in decimal digits, representable at its pattern slot, or a variant, unqualified or qualified by any spelling that names the subject's union (`Ev.Payload`, `L.Ev.Payload`, `Alpha.Lib.Ev.Payload`, an alias of the union), bare or with payload slots that are each `_` or a binding of a field whose declared type is a built-in number or `Boolean`. Each guard is built from `true`, `false`, integer literals in decimal digits (a hexadecimal one such as `0xFF` keeps `TRULIC2097`) and their negations, exact fractional literals, the subject, the arm's own numeric or `Boolean` bindings, any other name in scope whose type is a number or `Boolean`, the comparisons, `&&`, `||` and `!`. The proof reads each of these names as any value its type holds at run time: the `check` clauses of its alias, the bounded Integer representation, the finite Decimal representation, and the unbounded Rational domain. So `_ when n <= 9223372036854775807` over an `Integer` is Verified, and so is `match s { 1 => …  2 => …  _ when p => … }` over `s: Small` with `type Small: Integer check value >= 1 && value <= 2` (the repro of #605). This guarded-cover fragment admits comparisons, Boolean combinations and Rational `+ - *`. It declines division and checked Integer arithmetic guards. That is a fragment limit, not Decimal rounding or a Rational magnitude bound. General numeric obligations retain typed bounds and operation-definedness checks (§4.8.8). So `match n { _ when n >= 0 => …  _ when n < 0 => … }` over `n: Integer` compiles, and `trulic compile` proves it. `TRULIC2097` keeps every other guarded match, because the proof cannot answer it: an enum subject, a subject or guard name whose alias has a `check` clause outside the guard forms (`check value / 2 >= 0`), a subject or guard name typed by an alias whose chain names, read by name in the module, another type than its author declared (a local `Base` beside an imported `type Public: Base`, or a same-named union beside a hidden one), a guard that reads a name of another type or uses another form (a call, arithmetic, a `String`), a comparison pattern or a literal inside a payload pattern, a match under a path condition or after a `check` clause of its function (in a later clause or the body) that reads the subject or a name a guard reads (`if (n > 5) { match n { … } }`, or the code after `if (n <= 5) { return … }`, which runs under `!(n <= 5)` as an `else` would; a condition over other names only, such as `if (stop) { return … }`, constrains nothing the proof reads, so the proof answers the match under it), a subject or guard name the same root reads elsewhere, a `let`-bound subject or guard name, a `verify` row and an `example` value. A match left to the proof reports neither `TRULIC2102` nor `TRULIC2077`; the proof answers coverage. Arm typing and reachability still apply.

Every shape of the rule reaches every position that holds an expression, and so do the reachability rules beside it (`TRULIC2049`, `TRULIC2086`, `TRULIC2087`): a function body, a `check` clause, a transition arrow (a fact's among them), a block's `init { … }` record, a `verify` row, a `forall` claim with its `where`, and an `example` value.

```trulic ignore
match n {
  true => 1
  _ when p => 0     // TRULIC2097 — p may be false and nothing else matches
}

match n {
  true => 1
  _ when p => 0
  _ => 2            // ok — the unguarded catch-all closes it
}
```

Analysis reports `TRULIC2102` only if no other analysis diagnostic describes that match. For example, duplicate literals in `match s { "a" => 1  "a" => 2 }` give `TRULIC2087` instead. Neither warning replaces the coverage check (§4.7.3). A gap in a shape or entity pattern can also give `TRULIC2102`. A guarded gap remains `TRULIC2097`.

**What ONE arm covers, per pattern shape.** An arm covers a variant when it matches every value of it. A field carrying a literal narrows the arm to the values equal to that literal, so the rest of the variant stays open. The shapes, over `union Shape { Rect(Width: Integer, Height: Integer)  Circle(R: Integer) }`:

| arm | covers its variant |
| :--- | :--- |
| `Rect` — the variant name alone | yes |
| `Shape.Rect` — qualified by the union | yes |
| `Rect { Width: w, Height: h }` — every field binds a name | yes |
| `Rect { Width: _, Height: _ }` — every field discards | yes |
| `Rect { Width: 1, Height: 1 }` — a field carries a literal | no |
| `Rect { Width: 1, Height: h }` — one field carries a literal | no |
| `Circle(r)` — positional, the field binds (arity one only, ADR-0013) | yes |
| `Circle(3)` — positional, the field carries a literal | no |
| `Rect { Width: > 0, Height: h }` — a field carries a comparison | no |
| `Rect { Width: w, Height: h } when w > 0` — any guard | no |

A named-record pattern must assign **every** field the variant declares; `Rect { Width: w }` and `Rect { }` are refused with `TRULIC2070` before coverage is asked (§3.5.1), and `Rect { Width: w, Height: _ }` is the spelling that reads one field. So "every field binds" above is a rule about what each named field carries, never about how many are named.

**What a SET of arms covers.** The compiler derives a pattern matrix from the declared subject type through aliases. Boolean, recursive `Option`, union variants and their payload products are finite constructors. Integer and Decimal patterns form intervals over their host ranges, and Rational patterns over the unbounded Rational line, where any two distinct values have a value between them. String and other open scalars close only through a binding or `_`. Guarded arms never contribute. Each arm shape below writes one variant's payload, and each row says whether the SET covers it:

| the arms | covers the variant |
| :--- | :--- |
| `{ V: true }` and `{ V: false }` over a `Boolean` field | yes |
| `{ V: Some(v) }` and `{ V: None }` over an `Option` field, the `Some` binding | yes |
| the same beside a second field every arm binds, `{ V: true, N: n }` | yes |
| `{ V: Some(0) }` and `{ V: None }` — the `Some` constrains, so the payload stays open | no |
| `{ V: Inner.X }` and `{ V: Inner.Y }` — every variant of a nested union, qualified | yes |
| `{ V: X }` and `{ V: Y }` — the same, spelled bare | yes |
| `{ V: > 0 }` and `{ V: <= 0 }` — a relational pair over a numeric field | yes |
| two constrained fields, `{ L: true, R: true }` and its three siblings | yes |
| any of the above over a field declared through an **alias**, `type Yes: Boolean` | same result |

The matrix derives every nested domain recursively. Products cover any number of fields. Integer uses the signed 64-bit range. Decimal uses open and closed endpoints within its host range. Rational has no endpoints, so only the open side of a comparison reaches its ends. A near miss such as `> 0` beside `< 0` leaves zero uncovered.

> **A bare PascalCase name in a field position is a case.** `A { P: X }` constrains `P` to the variant `X` of the field's union, as `A { P: Inner.X }` does, and a lowercase name (`A { P: x }`) binds the payload (§4.7.6, #1241). Before D16 the bare spelling bound, so `A { P: X }` matched every `A`; it no longer can. Arms for every nested case close that field.

Outside the guard-cover proof fragment, an arm that covers nothing still names its variant, so `TRULIC2077` says *"does not cover variant `Rect`"* beside an arm that plainly reads `Rect`. The diagnostic's `help:` line distinguishes an arm that constrains a field from a missing arm and asks for an unguarded wildcard. The emitter does not use this coverage result to prove a C# switch exhaustive. It stages the subject once, tests live arms independently in source order, and ends with the non-exhaustive throw. Only an exact unguarded Boolean pair emits as a direct switch because that emitted syntax is exhaustive by construction. A match that is the whole value of a `return` or `let` uses statement lowering and allocates no delegate. A match nested in a larger expression uses an immediately invoked delegate and can allocate a delegate and a closure for captured values. This replaces the host-exhaustiveness boundary recorded in #671. **No command prints the `help:` line today** — analysis and `trulic compile` print the message alone — so it reaches a reader through the rendered form the message snapshots pin.

Coverage ranges only over Trulic values. A host `null` nested in an `Option` or a union payload, such as `Some(null)`, is outside that domain and reaches the terminal non-exhaustive throw even when the nested Trulic cover is total.

`TRULIC2097` and `TRULIC2077` are non-overridable errors that answer different questions: `TRULIC2077` reports *which* variant is missing and applies only where a variant list exists; `TRULIC2097` is the totality verdict and holds for primitive subjects too. A guarded variant match outside the proof fragment can report both.

**The two coverage rules name the union the binder named.** Where a match's subject is a call or a `let` whose declared type reaches a union — through any number of alias hops, and through a selective import that hides the union itself — that union answers *which variants exist* and *whose payloads close a field*, and it is the name `TRULIC2077` and `TRULIC2097` print. A union's name is unique within its module and nowhere else, so the declaring module resolves it.

**`TRULIC2101` does not.** A literal arm is typed against the subject **as declared in the consuming scope**, so where a selective import hides the union an alias renames, a payload field types as whatever that name means locally — or as nothing at all. The emitter uses the declaring module for a resolved variant pattern. See "What a match does not check" below.

Only an expression form outside the binder's modeled result set can fall back to INFERRING a union from the arm names. A modeled `?:`, `match`, decision table, `with`, operator, or list literal that declines does not use that fallback. The inference is not sound: it cannot separate two unions that declare the same variants, and it can select an unrelated union whose variants are a *superset* of the arms.

`TRULIC2097` is checked only where the compiler can **positively type the subject**. What closes the match then depends on that type:

| subject type | closed by |
| :--- | :--- |
| a union or error union — including an alias of one, `type Doc: DocStatus` | an unguarded **total** arm for every variant (an error union's *effective* variants, so an extern's injected `Unexpected` must be covered too), or a payload pattern matrix that covers every field product |
| `Boolean` (including an alias of it, `type Flag: Boolean`) | unguarded `true` **and** `false` |
| `Option<T>` (including an alias of it, `type Maybe: Option<Integer>`) | an unguarded `None` plus `Some` arms whose payload patterns recursively cover `T` |
| `Integer` or `Decimal`, directly or through an alias | literal points and comparison intervals whose union covers the host range |
| a shape or entity | a pattern matrix over its declared field product; an unguarded binding or `_` also closes it |
| `String` or another open scalar | an unguarded binding or `_` |

Subject and payload positions use the same derived rule. The wildcard remains the fast path and closes every domain without constructing a matrix.

**Literal arms are typed against the subject.** A literal pattern whose scalar class the subject's cannot admit can never match, and is refused with `TRULIC2101` (error, non-overridable), naming the arm and both types:

```trulic ignore
match n {              // n: Integer
  true => 1            // TRULIC2101 — a Boolean literal can never match an Integer
  _ => 3
}
```

Both sides are read, never inferred: the subject contributes the type its alias chain terminates at, and the arm contributes its lexed literal kind.

No literal spells a shape, an entity or a map's entry, so a literal arm over one is `TRULIC2101` too, at the top level of an arm and at a payload position: `match kv { 1 => … }` over an entry of a `Map<String, Integer>` is one (#1143). A generic shape or entity is no different: `match b { 1 => … }` over a `Box<Integer>` is `TRULIC2101` too (#1065). The pattern over such a value is `_`, or a destructure of a shape.

The same rule reads a literal inside a `Some(…)` arm against the `Option`'s type argument, because `Some(p)` lowers to a property pattern over the payload: `Some(true)` over an `Option<Integer>` is `TRULIC2101`, and `Some(1)` is legal. A decision-table cell reads it the same way. A `Some(…)` one level down, inside a variant payload or a field pattern, is untyped.

**What a match does not check.** Coverage follows the binder's declared type identity and aliases. It does not infer a domain from arm spellings. The verifier checks refined inputs (§4.7.3) and guarded matches (§4.7.6). The table below lists separate literal-typing limits, not coverage-domain exceptions.

| the program | what happens |
| :--- | :--- |
| a consumer declares its own union with the name of the union behind an imported alias | `TRULIC2101` reads the local declaration and can refuse a valid arm |
| a selective import hides the base union | analysis can accept a payload conversion that fails in C#. A parameter of the union's own type in its declaring module gives an error during analysis |
| a payload field uses an alias (`type IntId: Integer`) that the consumer cannot name | the consumer can accept an arm that fails analysis in the declaring module |
| a payload field has type `Option<T>` | analysis accepts `On { V: true }` over an `Option<Integer>` field in both modules. The host compiler refuses it |

Use a subject whose union the consuming module can name. An equivalent type declaration can change which arms pass analysis.

**The two numeric classes are separate, and compatibility between them runs ONE WAY.** An integer literal over a `Decimal` subject is accepted — `1` is a legal constant pattern for a decimal, and the value widens — but a decimal literal over an integral subject is **refused**, because it does not:

| arm | subject | verdict |
| :--- | :--- | :--- |
| `1` | `Decimal` | accepted — widens |
| `0xFF` | `Decimal` | accepted — a hexadecimal literal is an integer literal like any other |
| `1.5` | `Integer` | **`TRULIC2101`** — a decimal literal can never match an integral subject |

So "differs" is not the test; *admits* is. A hexadecimal literal fits wherever an integer literal does (`0xFF` over an `Integer` or a `Decimal`; over a `Boolean` or a `String` it is refused). `Date`, `Time`, `Instant`, `LocalDateTime`, `Uuid` and `Bytes` have no CONSTANT-pattern spelling. A C# `case` label needs a compile-time constant, and none of those host types has one. So every literal pattern over one is refused. The message asks for a **guard** (`_ when …`) or a wildcard instead. Their literal SPELLINGS (`Instant("…")` and the rest) are values rather than constants. So a spelling writes a guard, never a pattern.

`Duration`, `CalendarDuration` and `Zone` have no CONSTANT-pattern spelling either. Their value constructors and `Zone.Utc` make values, not constants.

**A comparison pattern is a remedy for numeric classes.** Numeric patterns use exact comparison guards where primitive C# patterns cannot represent the operands, for every numeric representation, including aliases and tables. The other subject classes keep the restrictions below:

| subject class | a same-type literal | a comparison pattern | a guard | a wildcard |
| :--- | :--- | :--- | :--- | :--- |
| `Boolean` | compiles | **`TRULIC2101`** | compiles | compiles |
| `String` | compiles | **`TRULIC2101`** | compiles | compiles |
| `Integer` | compiles | compiles | compiles | compiles |
| `Decimal` | compiles | compiles | compiles | compiles |
| `Rational` | compiles | compiles | compiles | compiles |
| `Date`, `Time`, `Instant`, `LocalDateTime`, `CalendarDuration`, `Duration`, `Uuid`, `Bytes`, `Zone` | *no constant spelling exists* | **`TRULIC2101`** | compiles | compiles |

The analyzer accepts a comparison pattern only for the numeric classes. It refuses every other comparison pattern with `TRULIC2101`. Its advice uses a relational guard when the subject orders and an equality guard when it does not; the wildcard always closes the match. To discriminate on a value with no usable pattern form, guard on ordinary expression code and close the match:

```trulic ignore
match d {                    // d: Date
  _ when d == cutoff => 1    // a guard sees the value; a `>= cutoff` pattern does not compile
  _ => 0
}
```

The same holds for a `String` or a `Boolean` subject: `_ when s == "x"` compiles where `>= "x"` does not.

Literal typing outside that scalar vocabulary is skipped rather than guessed at, exactly as `TRULIC2097` skips a subject it cannot type: a union-typed subject, a generic instantiation such as `Option<T>`, or any user-declared name whose alias chain does not end at a classified scalar. A comparison over any resolved nonnumeric subject stops at `TRULIC2101`, including a union, shape, container or scalar with no comparison remedy. `Money`, `Quantity`, `Sku`, `Email`, `Weight`, `Length` and `Volume` are ordinary domain names and require declarations. A declared alias inherits the class of its terminal base type. `Duration` and `Zone` are built-in opaque subjects like `Date`, so a literal over either is refused rather than skipped. The rule reads the ABI table, because that is the table emission uses.

A subject's declared type propagates through the constructs that carry one, so all of these are typed and checked:

| subject | typed by |
| :--- | :--- |
| a parameter or a field path (`s`, `h.S`) | its declaration |
| a call result (`StatusOf(n)`) | the callee's declared return type, local or imported |
| a comparison or connective (`x > 0`, `a && b`, `!a`) | `Boolean`, whatever the operands are |
| a `let` binding (`let t = s`) | its annotation, else its initializer's type — through as many hops as it takes |
| a collection lambda parameter (`items.map(item => match item { ... })`) | the receiver's declared element type. A `match` in a lambda body is checked as one outside it (#610), over the lambda's own scope |
| a variant value or construction (`Status.Draft(1)`) | its union, when the head names exactly one visible union declaring that variant |

A subject that has **no declared type to read** is skipped, not guessed at: an unresolvable callee, a callee whose name two visible modules claim with different return types, a spelling claimed by both a union's variant and an imported function, a qualified callee whose head a local binding shadows (the head is then a value, and the path a member path), a return type with an unresolved nested type argument, a callee that directly or transitively `emit`s (its call carries a `DomainOutcome`, not the declared type), an arithmetic expression whose operands do not carry built-in numeric identity, a division, a lambda parameter without a declared collection element type, or a `let` whose initializer is itself untypeable. A concrete generic result such as `Option<Integer>` and a literal carry full built-in identity, even when a rejected same-named declaration remains bound for stable downstream diagnostics. **A non-total match over a skipped subject is not diagnosed and still throws at run time.** Over-firing a non-overridable error is the worse failure, so the rule declines. A callee that `rejects` or is `extern` is not skipped: a `match` over its call is the handling form (§4.2), judged against the callee's error union and success type.

A name meaning a different declaration in the two scopes is **not** in that list. An imported callee whose return type reaches a union through a name a second module also declares is typed by the union the binder named, resolved in the module that DECLARED it, so the match is checked against the variants the subject actually has. A local union cannot use a built-in type name; `TRULIC2003` refuses that declaration.

Reading the type is load-bearing, and *inferring* it is not an option. The subject's union cannot be recovered from the arm names, because two modules identical but for one type name can present the same arm names over the same visible unions while one match is total and the other is not:

```trulic ignore
union Sm { Draft, Active }
union Bg { Draft, Active, Cancelled }

pure StatusOf(n: Integer): Sm      // ... or: Bg

match StatusOf(n) {
  Draft => "d"
  Active => "a"
  _ when urgent => "u"             // total for Sm; NOT total for Bg
}
```

No rule over inferred candidates can accept the first and reject the second, and which one it accepted could be flipped by an unrelated declaration elsewhere in the module. Reading `StatusOf`'s declared return type separates them for the only reason that can: the type is determined, never chosen.

**Analysis of variant and predicate matches.** The build also applies §4.7.3. They report different domains and have different severities:

- `TRULIC2077` (variant) reports a missing union case as a locked, non-overridable error.
- `TRULIC2030` (predicate) derives numeric intervals over the host range. It warns only when a representable gap remains; `>= 0` beside `< 0` is total, while `> 0` beside `< 0` leaves zero. A bound that names a module constant counts as its value when the constant's source states the value ([§4.9](#49-module-constants)). It defaults to a warning that strict teams can escalate per project:

```json
// trulic.json — treat every incomplete predicate match as a build break
{ "diagnostics": { "TRULIC2030": "error" } }
```

`TRULIC2102` (value) is also a default warning and escalatable. The verifier applies the inherited `check` clauses of a refined subject. `TRULIC2101`, by contrast, is a hard error.

`TRULIC2030` is one of the four deliberately overridable band-2 codes (the others are `TRULIC2051`, `TRULIC2086` and `TRULIC2102`); the `diagnostics` section also accepts `warning`, `info`, or `none`. Escalating it never affects `TRULIC2077` — a raised predicate severity cannot mask a missing variant.

**Reachability.** Ordered first-match makes some arms provably dead:

- Any arm after an unguarded wildcard or top-level lowercase binding is unreachable and warns `TRULIC2049`. The same code follows a prefix that covers a positively typed Boolean, Option, Integer, or Decimal domain. Numeric redundancy also uses `TRULIC2049`. The warning names the actual closer, such as `arms 1-2 cover every value of 'Integer'`.
- An arm naming a **variant already matched by an earlier unguarded arm** is a redundant duplicate and warns `TRULIC2086`. It is deliberately overridable (as `TRULIC2030` and `TRULIC2102` are) — strict teams escalate it to an error via `trulic.json` (`{ "diagnostics": { "TRULIC2086": "error" } }`). Guarded duplicates are **exempt**: two arms on the same variant with distinct guards are not redundant (a guarded arm never subsumes).

A guarded wildcard (`_ when c`) can fail to fire, so it neither satisfies exhaustiveness nor shadows later arms — a missing variant after one still warns, and a match nothing else closes is refused with `TRULIC2097`.

Codegen omits these statically dead arms, so emitted behavior and branch IDs follow `LiveArms`, the same arm set the diagnostic owner computes. The warning tells the author to remove the dead source.

**A pattern from the wrong union.** An arm — or a decision-table row pattern — may name a variant that is real and resolvable but belongs to a *different* union than the subject:

```trulic ignore
union Other { Bumped(Amount: Integer), Nix }
union Ev    { Bumped(Amount: String),  Reset }

match evt {                    // evt: Ev
  Other.Bumped(amount) => 1    // TRULIC2098 — 'Bumped' is Other's, not Ev's
  _ => 0
}
```

The arm can never match, so the branch is dead in a way the tiers cannot see through: the verification tier types `amount` from `Other` (an `Integer`, though `Ev.Bumped` carries a `String`) and reports a green `Verified` for an obligation no execution reaches. It is refused with `TRULIC2098` (error, non-overridable), naming the variant, the union it belongs to, and the subject's union. A qualifier names a union **declaration** in the module that writes it: a module prefix (`L.Other.Bumped`) selects the module, and a type alias names the union it renames. A qualifier naming a shape, or an alias of a type that is not a union, is left alone. A qualifier with no module prefix that names nothing in the module that writes it — the union reached through an imported alias, field or call, its own name not imported — names the union at that position when the names agree. A variant pattern nested in a destructuring pattern is judged the same way, against the declared type of the payload field it sits in, read in the module that declared that field: in `Holds(Inner.Box(r))` and `Holds(Inner.Empty)`, `Inner` must name the union of `Holds`'s field, not merely a union with that name. The nested head is judged only under an outer head that is bare or names the subject's union.

**A pattern from no union at all.** The sibling case is a pattern naming a variant *nothing* declares — a typo, or a variant that was renamed:

```trulic ignore
union Other { Nix }
union Shape { Circle(Radius: Integer), Point }

match s {                      // s: Shape
  Bogus => 1                   // TRULIC2100 — 'Shape' has no 'Bogus'
  Other.Ghost => 2             // TRULIC2100 — nor has 'Other' a 'Ghost'
  _ => 0
}
```

An unresolved qualifier supplies no declaration to this rule. A resolved qualifier that names a type with no variants is refused with `TRULIC2100`. An alias's or a record's own rejections (§3.3) are its variants here, so `Code.Low` over a subject of another union, or over a call whose check names another module's `Code`, is `TRULIC2098`, whatever the subject kind and pattern position, including imported aliases and nested payloads.

This arm is equally dead, and codegen lowered the name verbatim, so the author saw only a raw host error over generated code they never wrote. It is refused with `TRULIC2100` (error, non-overridable), naming the pattern and the union it answers to: its own qualifier when it carries one, the subject's union when it is bare. The two codes **partition** the space of patterns the subject's union does not declare — a name some visible union declares is `TRULIC2098`, a name none declares is `TRULIC2100` — so exactly one fires per pattern and neither ever states an ownership claim that is not backed by a declaration.

`TRULIC2100` also refuses a PascalCase name over a subject whose type declares no variants at all, such as an `Integer`, a `String`, an `Option`, a shape or an alias over a primitive. A PascalCase name in a pattern is a case, and there is no union to answer it, so the arm can never match; a lowercase name binds the value instead (§4.7.6). Over a call that rejects and does not emit, the handling form (§4.2), the rule judges a case against the callee's error union, and a lowercase name binds the success value. The rule does not judge an alias construction, whose checks can reject, or a `Result` value, whose arms may name the rejection kinds. A member call that cannot reject, such as `xs.count(x => x > 0)`, is judged. The call form of a zero-argument member, such as `s.Length`, is judged as its parenless form.

Both fire only where the subject's union is **positively typed** — the analyzer never infers the subject's union from the arm names. An **alias over a union** does pin: the alias renames the union, so its subject admits exactly that union's variants, and the chain is walked to reach them (the same resolution the value rule below uses). The subject pins through the same propagation the totality rule above uses — a call result by the callee's declared return type, a `let` by its annotation or its initializer's type. Where it genuinely does not pin — an unresolved nested return type, an ambiguous callee, a callee whose return type name means a different declaration in the calling module, or a `let` whose initializer is itself untypeable — the arm stays undiagnosed and the program reaches the host compiler with the same error the codes exist to replace; for `TRULIC2098` that gap has an extra cost, because the rule is a *gate* rather than a repair and the verification tier still types the bindings from the pattern's own qualifier.

**Identity is the declaration, not the name.** A qualifier resolves in the module that writes it, while an alias-typed subject resolves in the module that declared the alias, so the two can reach *different* unions that share a simple name — a dependency's `Status` reached through an alias, and an unrelated `Status` imported from elsewhere. Both codes compare declaring module plus name, so such an arm is refused rather than mistaken for a match on the subject's own union, and both unions are then written module-qualified: re-qualifying cannot help when the spelling is already right and the declaration is wrong. This reaches a bare pattern as readily as a qualified one: a module can hold only one `Status` in its own vocabulary — a second is refused, `TRULIC2003` against a local declaration and `TRULIC2082` between two imports — but the subject need not come from that vocabulary at all, so a consumer's own `Status` and a dependency's `Status` reached through an imported alias meet in one comparison.

Both are checked in every expression an emitter lowers, not only in executable code: function bodies and `check` clauses, transition arrows (a fact's among them), a block's `init { … }` record, and also `verify … forall` rows, `verify` inputs, and `example` values — including on a declaration that lowers no executable code at all, such as a shape with examples and no functions. A claim row is read in the scope **its tiers discharge it in**, and both tiers build the same one. A `forall` row sees only its bindings, so a pattern there is checked like one in a body when its subject is listed. A `verify` input or an `example` value is a closed expression with nothing in scope, so its subject can only be a variant literal, which does not type today (that limitation is `#646`, and it is why patterns there stay undiagnosed).

The same rule reaches a transition arrow whose target is qualified with a foreign union (`Draft => Other.Active`), reported under the arrow's own code `TRULIC2006`.

**A pattern over a subject with no variants.** A subject whose type has no variants is a built-in scalar such as `Integer`, `String` or `Bytes`, or a shape or an entity. The literal and comparison patterns a scalar takes are in the per-class table under **Literal arms are typed against the subject** above; a shape or an entity takes neither. Every position also takes `_`, and a payload position also takes a name that binds it, such as `W(h)`. A qualified name there, or a member path rooted at a parameter or a `let`, is a value or a variant of another union, and neither can match:

```trulic ignore
match n {                      // n: Integer, h: Holder
  Holder.Sample.Count => 1     // TRULIC2131 — a value, not a variant
  h.Count => 2                 // TRULIC2131 — a value, not a variant
  Status.Draft => 3            // TRULIC2131 — 'Integer' has no variants
  E.Bad(why) => 4              // TRULIC2131 — a case with a payload, too
  _ => 0
}
```

It is refused with `TRULIC2131` (error, non-overridable), naming the pattern, the subject and its type. A qualified case written with a payload, `E.Bad(why)` or `E.Bad { Why: why }`, is refused the same way; a bare one, `Bad(why)` or `Bad { Why: why }`, is `TRULIC2098` like a bare name. The rule reads a `match` arm, a decision-table row, a variant payload such as `W(Holder.Sample.Count)` over a `W(V: Integer)`, and an `Option` payload such as `Some(Holder.Sample.Count)` over an `Option<Integer>`, at any depth: `S(Some(…))`, `Some(S(…))` and `Some(Some(…))` are judged too. The subject's type is the type the binder gives it, so an intrinsic result such as `s.Length` is an `Integer`, and an alias is followed to its base even when a selective import hides the base. The message names the base. The rule fires only where the position's type is positively a built-in scalar, a shape or entity, or a map's entry, which takes only `_`. A pattern over a type parameter is `TRULIC2101`, because the parameter can stand for any type. A value path rooted at a declared example, at a position whose type is a union or an enum, is refused with the same code, because a value is not a variant: `Some(Holder.Sample.Count)` over an `Option<Status>`. A path rooted at a parameter or a `let`, such as `h.St` over a `Status` subject, is a value too and gets the same code. So is a path that reads a member off a case, such as `Color.Red.Text` over a `Color` or a `String` subject; a member the case's value does not declare (`Color.Red.Nope`) is `TRULIC2123` there instead, as it is in a value ("Qualified names"). A variant of another union in a `Some(…)` payload is `TRULIC2098`, as it is in a variant payload: `Some(Color.Red)` over an `Option<Status>`. A variant of the payload's own union is a pattern and runs, at the top level of an arm and in an `Option` payload alike: `Some(Status.Draft)` over an `Option<Status>`. A literal, a signed literal or a comparison in an `Option` payload typed by an alias runs too: `Some(3)` and `Some(-3)` over an `Option<Amount>`, where `type Amount: Integer`. A qualified enum member over an alias of the enum, such as `Channel.Web` over a `type Via: Channel` subject, runs at the top level of an arm, and so does the bare spelling `Web`. The field of a shape or entity destructure is a position too: `Holder { St: Status.Draft }` runs, and `Holder { St: Channel.Web }` is `TRULIC2098`. Over a parameter named like a local union, such as `Status: Option<Status>`, `Some(Status.Draft)` names the variant (the Color Color rule, "Qualified names"), and runs. To compare with a value, write an `if`.

**A value from the wrong union.** The third face of the family is a variant used as a **value** where another union's type is required — an assignability question rather than a pattern one, so it carries its own code:

```trulic ignore
union Other  { Draft, Active, Nix }
union Status { Draft, Active }

d with { S: Other.Active }   // TRULIC2099 — field S is Status-typed
return Other.Draft          // TRULIC2099 — the function returns Status
```

A variant value only fits its own union, so the program cannot build; the mismatch is refused with `TRULIC2099` (error, non-overridable) instead of leaking a raw host conversion error over generated C#. The check covers every position that places a value against a declared type: a `with`-update field, a `return`, an annotated `let`, a construction field, a call argument against a union-typed parameter, a variant payload field (positional or named record), a transition arrow's own `with { … }` update, verification inputs (a function verify row's arguments, a transition verify row's entry arguments, and a row of facts' event list — all spliced into typed calls by the verify manifest), an `example` block's fields, and the fields of a block's `init { … }` record. A value that reaches the position through result flow — a `match` arm's result, a `?:` branch, or a decision-table row's result — answers to the same rule as one placed directly, and so does an element of a typed container: the compiler coerces a list literal into its declared `List<T>` element type and `Some(x)` into its `Option<T>`, so `return [Other.Nix]` from a `List<Status>` function is refused exactly as `return Other.Nix` is (nesting unwraps one level at a time). A verify row's *expectation* side (`is` / `==` against the result) is deliberately not covered for a qualified variant: it lowers to equality and pattern helpers that compile regardless, so a foreign qualified variant there is a failing row, not a build break. An error union's variant in a plain-union position is the same refusal. The message names the variant, the union it belongs to, and the required union — and, when the required union declares a same-named variant (as `Status.Active` above), points at re-qualifying as the fix.

Like its pattern twin it fires only where **both sides pin positively**. The target's declared type must resolve to a union — reached through type-alias chains (an alias renames the union, so it accepts exactly its variants), container element types, generic instantiation, and every segment of a field path. That resolution happens in the module that **declared** the type — a callee's parameter type means whatever *its* module's imports say it means — so a name a selective import hides is still read in the vocabulary it was written in, and a same-named declaration elsewhere in the analysis set is never a candidate. Two unions are the same union when they are the same declaration — declaring module **and** name — so a module's own `Status` is not a dependency's `Status` even where both spellings read alike; when a **symbol** is claimed by two visible declarations — a type, a called function, a module alias, a transition entry — the rule declines rather than choosing one, since the first-wins pick would otherwise make the verdict depend on declaration or import order. The value is a union-qualified or alias-qualified variant reference whose qualifier resolves to a union declaring that variant, or a bare variant name, which takes the slot's union (§3.5.1) — so a bare name the slot's union does not declare is refused in the same words, and a bare name in an operand of `==` / `!=` or on a verify row's expected side answers to the union of the other side. A qualifier that names a declaration visible here is that declaration, whatever union the slot asks for: beside a visible `shape Status`, `type Status: Integer` or `union Status { A B }`, `Get(Status.Full(s))` at an imported `Status` slot is `TRULIC2099`, and the message names that declaration and the union the slot takes. A qualifier visible only as the union an imported alias renames names nothing, so `Status.Full(s)` under `import Gq.Lib { LStatus }` is `TRULIC2002`: write `LStatus.Full(s)`. So is its record literal, in every value position, verify rows and `example` values included, and neither an unrelated alias nor a field named `Status` of another record admits the owner. What stays undiagnosed, and still reaches the host compiler, is a target whose type is not a union at all; a variant the named union does not declare; an un-annotated `let` (its type is inferred, not written); and a value whose own type would have to be inferred rather than read — a call result, an indexer read, an arbitrary computed expression. The rule never guesses, and a flow leaf rooted at a name an arm binder rebinds is refused judgement rather than typed.

**Duplicate literal patterns.** Two arms whose numeric or `String` literal patterns denote the same value are the *same* pattern, so the later arm can never match. This includes `1.0` and `1.00` (Decimal equality is value-based and scale-insignificant, §3.1.3), `-0` and `0`, and two ordinally-equal strings (§3.1.2). The emitted constant patterns would also collide in the host compiler, so the match is **refused** at analysis with `TRULIC2087` (fail-closed, non-overridable) rather than shipped as uncompilable host code. Remove the duplicate arm, make the literals distinct, or guard the earlier arm if it was meant to be conditional. Guarded value-equal literals coexist (guards keep both reachable) and are exempt.

**Verification obligations.** Predicate arms contribute to **CC** exactly like variant arms (`+(arms − 1)`), because the construct is still single-input case analysis, and each is an outcome a verify row must take (`TRULIC3005`).

**Predicate arms vs. `when` guards.** Reach for a predicate arm when the input *is* the thing being compared (`>= 1000.00`). Reach for a `when` guard when the arm first pattern-matches structure and the condition is an *additional* constraint on the bound values (`Confirmed(at, _) when at > cutoff`). Use a `match` over several inputs (§4.7) when two or more inputs jointly determine the outcome.

## 4.8 Arithmetic Division and Rounding

Numeric division returns exact `Rational`. Integer-only `+`, `-` and `*` remain checked Integer arithmetic. A Decimal or Rational operand makes `+`, `-`, `*` and numeric negation return Rational. A destination never changes these operations or their overflow behavior.

### 4.8.1 Grouping and exact division

`*` and `/` share one precedence level, which binds tighter than `+` and `-`. Each level groups from left to right, so `a / b / c` is `(a / b) / c` and `a / b * c` is `(a / b) * c`. An expression can hold any number of divisions. Each `/` returns an exact Rational ([ADR-0044](adr/0044-exact-rational-arithmetic.md)), so a chain rounds nothing: `12.0 / 2 / 3` is exactly `2`, and `1 / 3 * 3` is exactly `1`. Add parentheses or a named `let` step when a reader can misread the order.

The grouping still selects the arithmetic of each operation. In `a * b / 2` with Integer `a` and `b`, the product comes first as checked Integer arithmetic and can overflow. In `a * (b / 2)`, the quotient is Rational, so the product is exact and cannot overflow.

Each `/` has its own divisor, and each divisor needs its own nonzero proof (§4.8.3). Here `parts` and `days` each have a check. The first row gives `5.0` because the chain groups as `(total / parts) / days`; `total / (parts / days)` gives `45.0`.

```trulic emit
module Docs.ChainedDivision

error ShareError { NoParts, NoDays }

pure DailyShare(total: Rational, parts: Integer, days: Integer): Rational
  rejects ShareError
  check parts != 0 rejects ShareError.NoParts
  check days != 0 rejects ShareError.NoDays
{
  return total / parts / days

  verify "divides left to right, with one check for each divisor" {
    (total: 60.0, parts: 4, days: 3) == 5.0
    (total: 1.0, parts: 3, days: 3) == 1 / 9
    (total: 60.0, parts: 0, days: 3) rejects ShareError.NoParts
    (total: 60.0, parts: 4, days: 0) rejects ShareError.NoDays
  }
}
```

### 4.8.2 Result Type

All numeric operand pairings of Integer, Decimal and Rational return Rational from `/`. Supplied Decimal values widen exactly. A whole literal defaults to Integer and a fractional literal defaults to Rational. An explicit literal slot can capture its exact digits at Decimal; capture checks representability and does not select arithmetic for surrounding expressions.

An unannotated `let share = 1 / 3` is Rational. Branches, aliases, callbacks and containers use the shared conversion lattice (§3.15.1). An Integer computation assigned to Rational still overflows at any checked Integer intermediate. Widen an operand explicitly through a Rational binding when exact unbounded arithmetic is intended.

Numeric result comparisons widen both values to their exact common representation, recursively through List, Option and Map. They preserve already-computed arithmetic and contextual literal landings. A wider expected value cannot choose a narrower representation for comparison. Alias verification rows and pattern or rejection fields retain their declared slots; explicit conversion is required when those slots are narrower. `CodeGenExecutionTests.VerifyNumericRepresentations_CompareAtTheirExactJoin` and `CodeGenExecutionTests.NumericExpectationRoots_PreserveTheComparedValues` cover both rules.

### 4.8.3 Divisor guards (no division by zero)

A divisor must be provably nonzero. Nonzero literals, a constant declared as one (§4.9), refined aliases, function checks, enclosing conditions, early returns and short-circuit conditions can establish that fact. The rule reaches every expression root, including rows, checks, examples, tag arguments and transition seeds, and governs `/`, `.mod(d)` and `.rem(d)`. Shape and alias checks run independently, since the boundary parser runs every one of them; one does not guard another. Division by zero is a defect, not a rejection.

A guard on a conditional divisor must match its condition and both branches. For example, `(gate ? left : right) != 0` guards `10 / (gate ? left : right)`.

The analysis reads each divisor as written. In `total / parts / days`, the divisors are `parts` and `days` (§4.8.1). A compound divisor needs a fact about the whole expression: checks on `parts` and `days` do not prove `parts / days != 0`. Check the quotient after its own divisor, as `check days != 0` and then `check parts / days != 0`. Or name it with `let` and reject or return early when the name is zero. This example intentionally fails:

```trulic fails TRULIC2053
module Docs.CompoundDivisor

error RateError { NoParts, NoDays }

pure PerRate(total: Rational, parts: Integer, days: Integer): Rational
  rejects RateError
  check parts != 0 rejects RateError.NoParts
  check days != 0 rejects RateError.NoDays
{ return total / (parts / days) }
```

```trulic emit
module Docs.GuardedSplit

type Money: Rational

error SplitError { DivideByZero }

pure SplitEvenly(total: Money, parts: Integer): Money
  rejects SplitError
  check parts != 0 rejects SplitError.DivideByZero
{
  return total / parts

  verify "an even split, and the divisor the guard refuses" {
    (20.00, 2) == 10.00
    (20.00, 0) rejects SplitError.DivideByZero
  }
}
```

### 4.8.4 Representation conversion is explicit

`value.toDecimalExact()` returns Decimal only when the exact value has a coefficient below 2⁹⁶ and a scale from 0 through 28. `value.toIntegerExact()` returns Integer only when the value is integral and within Integer’s signed 64-bit range. Both operations check representability and range; neither rounds. An unrepresentable conversion throws a defect and prevents a proof unless its definedness is established.

A numeric domain alias checks meaning after representation conversion. Decimal representability alone does not imply cents, a valid currency, a nonnegative amount or an entitlement to payment. Sibling aliases keep their nominal boundary.

### 4.8.5 Rounding (`rounded`)

`value rounded Mode by increment` selects a point on a positive zero-origin grid. The increment is a positive exact numeric literal. `value rounded Mode to N` uses the grid 1/10ᴺ, with a nonnegative signed 32-bit exponent. The exponent width describes syntax and allocation, not the range of Rational values. Allocation failure remains operational loss.

Every mode returns Rational, including `to 0`. Quantization and bounded representation are separate operations. To store cents, select the cent grid and then request an exact Decimal conversion. A huge integral rounded Rational can remain legal while either bounded conversion fails.

An existing grid point also retains Rational. For an Integer `n`, `(n rounded Floor to 0) + 1` uses exact Rational addition. In `(n + 1) rounded Floor to 0`, the addition runs first and keeps checked Integer overflow. Removing a quantizer can therefore change later arithmetic even when quantization preserves its operand's value. `CodeGenExecutionTests.QuantizationOfAnExistingGridPoint_StillSelectsRationalArithmetic` checks both orders across numeric types and modes.

```trulic emit
module Docs.ExactSettlement

pure Third(): Rational
{
  return 1 / 3

  verify "exact third" { () == 1 / 3 }
}

pure Settle(): Decimal
{
  return (1 / 3 rounded Floor by 0.01).toDecimalExact()

  verify "explicit cents" { () == 0.33 }
}

pure Whole(): Integer
{
  return (1 / 3 rounded Ceiling to 0).toIntegerExact()

  verify "explicit whole" { () == 1 }
}
```

Grid operations retain Rational even when they select whole points:

```trulic emit
module Docs.Rounding

pure Capped(chosen: Decimal): Rational
{
  return chosen rounded HalfEven to 2

  verify "two places, ties to even" { (2.345) == 2.34 }
}

pure Percent(share: Decimal): Rational
{
  return share * 100.0 rounded HalfEven to 1

  verify "rounds the product" { (0.12345) == 12.3 }
}

pure Pages(items: Integer): Rational
{
  return items / 10 rounded Ceiling to 0

  verify "105 items at 10 per page" { (105) == 11 }
}

pure Nickel(price: Decimal): Rational
{
  return price rounded HalfUp by 0.05

  verify "nearest nickel" { (1.02) == 1.00 }
}

pure Band(headcount: Integer): Rational
{
  return headcount rounded HalfUp by 10

  verify "nearest ten" { (123) == 120 }
}
```

A row input must explicitly convert a computed Rational before it fills an Integer parameter. Division without this conversion is `TRULIC2076` (error). This example intentionally fails:

```trulic fails TRULIC2076
module Docs.NumericCapture
pure Twice(n: Integer): Integer
{
  return n + n

  verify "happy" { (2) == 4 }
  verify "typed input" forall (n: Integer) where n >= 0 && n <= 1000 {
    (n / 1) >= n
  }
}
```

### 4.8.6 Rounding Modes

| Mode | Selected grid point |
| --- | --- |
| HalfUp | Nearest; ties away from zero |
| HalfEven | Nearest; ties to the even grid index |
| HalfDown | Nearest; ties toward zero |
| Truncate | Toward zero |
| Floor | Toward negative infinity |
| Ceiling | Toward positive infinity |
| Away | Away from zero |

`RationalQuantizationTests` crosses every mode with signed inputs and grids including thirds. The same exact grid rules govern runtime execution, sampling and typed SMT obligations.

### 4.8.7 Entitlement and settlement

Keep exact entitlements until the business policy settles them. Independent rounding can change a total: two entitlements of half a cent independently rounded down produce zero cents. A remainder policy must assign the remaining cent explicitly.

[WeightedSettlement.trulic](../examples/WeightedSettlement.trulic) uses variable weights and a positive variable divisor. It floors the first entitlement to cents and gives the remaining balance to the second recipient. Both outputs pass the Money domain checks. The ordered policy is part of the domain contract.

### 4.8.8 SMT evidence and operational limits

Rational arithmetic uses Z3 Real as an overapproximation. Real UNSAT can establish permitted universal absence over Rational, subject to operation-definedness obligations. A SAT model must supply exact Rational inputs and satisfy the full refinements, path and observed outcome. An algebraic-only model supplies no Rational counterexample or inhabitant. Native Real-bound existential, universal and alternating quantifiers are unsupported; ordinary `verify … forall` uses counterexample queries over free typed inputs.

Decimal inputs retain finite representation and range constraints; Integer inputs retain their bounds. A Real sort alone never removes those domains. Conversions prove representation and range. Guard operations must be defined under earlier guards, without assuming their own result.

`rounded` encodes exactly. The value divided by the grid step is floored, and the mode selects the floor or the next grid index from the remainder against one half, the sign and, for HalfEven, the parity of the floor. Three shortcuts return the operand unchanged, with no grid numeral: an Integer operand at `to N`, a Decimal input at `to N` with `N >= 28`, and a constant already on the grid. An exact conversion of a rounded value keeps its definedness obligation: Z3 proves it on a bounded domain, and on an unbounded domain Z3 gives an input outside the range, which the run confirms (§6.9).

The runtime has no mathematical Rational bit cap. Allocation, cancellation, solver work and time budgets are operational limits. Aborted queries grant no proof, model or cached success. Unsupported witness reconstruction yields Unverified, never a fabricated Decimal.

An aborted outcome query reports the module claim `OutcomeReachability`, state `Unverified`, and reason `OperationalResourceFailure`. The outcome query that credits a proven claim reports on that claim instead (§6.9.7). Checked owners retain their `check:Module.Type` identity. The loss does not turn passing concrete rows into failed rows or exclude a changed declaration from mutation analysis. A suggestion query that exhausts its encoding budget supplies no row and leaves the missing-outcome obligation intact. The editor does not cache that loss as a negative suggestion answer.

The solver can encode a decimal grid of up to 1024 places.
Above that limit, a sampled call can still return an operand that already lies on the grid.
The call counts as lost if the evaluator needs to construct the grid.
See [ADR-0044](adr/0044-exact-rational-arithmetic.md#backend-encoding-resources).

Sampling is finite evidence. Rational fixed samples include signed thirds and denominator 1000003. Random samples currently use numerators [-1024,1024] and denominators [1,1000003]. These bounds describe a distribution, not the domain. Reports retain the seed, count, skips and loss. Suggested fraction rows preserve exact numerator/denominator text and compile through the emitted host.

### 4.8.9 Integer modulo and remainder (`.mod` and `.rem`)

Trulic has no infix `%` operator (the lexer rejects `%` with `TRULIC1006`). Two `Integer` members express integer remainder without widening to `Rational`:

- `a.mod(d)` is **Euclidean modulo**: the unique `Integer` result `r` satisfying `0 <= r < |d|` and `a = q * d + r`.
- `a.rem(d)` is **truncated remainder** (sign of the dividend `a`, matching C# `%`): `r = a - trunc(a / d) * d`, with `|r| < |d|`.

Both require an `Integer` receiver (`Integer` type aliases inherit both operations; other receivers follow the intrinsic receiver rules in §3.12 — for example, `Decimal` or `Rational` and their aliases report `TRULIC2122`, `Bytes` and its aliases report `TRULIC2118`, and user-declared shapes, unions, or enums report `TRULIC2120`), an `Integer` divisor (`TRULIC2132`), and a provably nonzero divisor (`TRULIC2053`, §4.8.3). Postfix `.` binds tighter than unary `-`, so `-7.mod(3)` parses as `-(7.mod(3))` (`-1`), while `(-7).mod(3)` is `2`. Both totalize `d == -1` to `0` so `(-9223372036854775808).mod(-1)` and `(-9223372036854775808).rem(-1)` return `0` without throwing. In `verify … forall` claims, Z3 encodes constant nonzero divisors in linear integer arithmetic and refuses non-constant divisors to the sampler (`TRULIC3006`).

```trulic emit
module Docs.PackModulo

error PackError { ZeroPack }

pure RemainderInPack(quantity: Integer, packSize: Integer): Integer
  rejects PackError
  check packSize != 0 rejects PackError.ZeroPack
{
  return quantity.mod(packSize)

  verify "Euclidean modulo stays non-negative" {
    (quantity: 17, packSize: 5) == 2
    (quantity: -7, packSize: 3) == 2
    (quantity: 17, packSize: 0) rejects PackError.ZeroPack
  }
}
```

## 4.9 Module Constants

A module constant names one typed value: `const Name: Type = value`. The
build computes the value once, before any reader uses it. Every reader gets
that value, and a constant that nothing reads is computed too. A constant is
public, or `private const` when only its own module reads it. An import
reaches a public constant by the rules for a function ([§2](#2-file-structure--modules)).
Constants and functions share one namespace, so a constant cannot have the
name of a function in the same module. A reader reads a member of a constant
with a dot, as in `Standard.High` or `L.Standard.High`. A comparison pattern
compares with a numeric constant, as in `>= FreeShippingFrom` in a `match`
arm or row ([§4.7.6](#476-predicate-patterns-in-match)). It compares the
number itself, so a constant outside the subject's checked type is a boundary
too. Arithmetic on the name takes parentheses, as in `> (Limit - 1)`. A sign
makes a `Decimal` a `Rational`, so declare a negative `Decimal` threshold
negative instead of writing `(-Limit)`. The checks for a missing arm
(`TRULIC2030`) and for an unreachable arm (`TRULIC2049`) read a constant bound
as its literal when the source states the value: a literal, a signed literal,
or another such constant. So `< Limit` and then `>= Limit` close the subject. A
constant that the build computes, such as `ApprovalLimit` below, is no bound
for these checks, so write the last arm as `_`. The proof checks the coverage
of the arms either way.

```trulic emit
module Docs.Constants

/// The limit that the thresholds derive from.
const BaseLimit: Integer = 10

/// Orders above this total need a manager.
const ApprovalLimit: Integer = Doubled(BaseLimit)

pure Doubled(n: Integer): Integer
{
  return n * 2

  verify "doubles" {
    (3) == 6
  }
}

pure NeedsApproval(total: Integer): Boolean
{
  return total > ApprovalLimit

  verify "the limit" {
    (19) == false
    (20) == false
    (21) == true
  }
  verify "above the limit needs approval" forall (total) where total > 20 {
    (total) == true
  }
}
```

The value reads literals, other constants and `pure` functions. The build
checks it at compile time and refuses each constant it cannot compute:

- `TRULIC2210`: the value reads the constant itself, directly or through other
  constants and functions.
- `TRULIC2211`: the value reads a capability or calls a `contextual` function,
  reaches an `extern`, lets a rejection escape (handle it with `match`), fails
  a check of the declared type, divides by zero, or overflows.
- Each rule of a function body applies too, such as an unproved divisor
  (`TRULIC2053`) or a value of another type. An `example` value is `TRULIC2199`
  ([§8](#8-attached-examples)). A construction that bypasses a `transitions`
  block is `TRULIC2200`, `TRULIC2201` or `TRULIC2092` ([§3.6.1](#361-declarative-state-transitions-transitions-block)).

```trulic fails TRULIC2210
module Docs.ConstantCycle

const Limit: Integer = Twice()

pure Twice(): Integer
{
  return Limit * 2

  verify "twice" {
    () == 40
  }
}
```

A declaration that reads a constant depends on the constant's definition,
and on each constant and function that definition reads. An edit to a
threshold therefore runs the readers' rows and proofs again, and measures
their mutants again. A proof reads the computed value, so a threshold in an
imported module proves the same as a local one. A constant is not a mutation
subject: the rows of its readers pin the threshold.

In generated C#, a constant is a static property of the module's functions
class. The runtime computes the one value at most once, before the first read.
The computation belongs to no row. A row that reads the constant does not
reach the branches of the functions the value calls, so those functions need
rows of their own (`TRULIC3005`).

The generated guide lists each constant with its definition and, for a
scalar, its computed value. A rule that reads a constant shows the value beside
the rule and links to the constant.
[§9.6](#96-generated-documentation-governance-406) applies to the value: a
constant that carries a tag with `redacts`, or whose value reads
a protected value, shows `[redacted]`. In a definition, a value that a tagged
field holds shows `[redacted]`, and the computed value is then hidden too. This redaction applies to the guide
and to the hints and counterexamples of a build (§9.6). The generated C# holds the value, and a host can read a public constant.

## 5. With Expressions & Immutable Updates

Trulic embraces **immutability** as a core principle. All data structures (shapes, unions, aliases) are immutable by default. To update values, Trulic provides the **`with` expression**, which creates a modified copy of an existing value while preserving the original.

The `with` expression syntax has been designed to handle both **shallow field updates** and **deep nested updates** via dot-notation and indexers, eliminating verbose boilerplate for complex domain models.

## 5.1 Basic With Syntax (Shallow Updates)

The simplest form of `with` updates top-level fields of a shape or union:

```trulic ignore
shape Order {
  Id: Uuid
  Status: OrderStatus
  Total: Money
}

pure UpdateStatus(order: Order, newStatus: OrderStatus): Order {
  return order with { Status: newStatus }
}
```

**Characteristics:**

- Creates a new `Order` instance with the updated `Status` field
- All other fields (`Id`, `Total`) are copied from the original
- The original `order` remains unchanged
- The copy has the type of its base, and fills a slot as a value of that type does (§3.9.8): over a
  `b: Box<Integer>`, `b with { V: 7 }` fills a `Box<Decimal>` slot, and `b with { V: 1.5 }` is `TRULIC2115`

The base is a shape, an entity or the union case a pattern binds (`Green g => g with { Level: 2 }`).
Any other value has no fields to set: `n with { X: 1 }` over an `Integer`, a `String`, a list, a map's entry, an
option, an enum or a whole union is **`TRULIC2010`**, and over a union the help names a case to match
and copy. An alias over a record (`type Rich: Account check value.Balance >= 1000`) holds the record
rather than its fields, so `r with { Balance: 0 }` over a `Rich` is `TRULIC2010` too: bind the record
first (`let a: Account = r`), then copy `a`.

On any shape or entity governed by a `transitions` block, `with` is refused outside that block for every field (`TRULIC2092`); declare an `=> unchanged` arrow with `with { ... }` inside the block to update fields while keeping the state. On a checked shape or entity without transitions, C# hosts update fields through the generated atomic `With(FieldUpdate<T> ...)` method returning `Result<Self, ValidationError>` rather than C# `with`.

**Illustrative Host Output (C# Example):**

```csharp
public static Order UpdateStatus(Order order, OrderStatus newStatus) {
    return order with { Status = newStatus };
}
```

## 5.2 Deep Path Updates (Dot-Notation)

A path in a `with` block can set a field of a list element. This example
requires an order with at least one item.

```trulic ignore
return order with {
    Items[0].Quantity: 5
}
```

The update rebuilds the first item and the order. The brackets select the
target of the update. A read of the item uses `order.Items.get(0)` (§3.12).

## 5.3 Deep Path Syntax Rules

Deep paths in `with` blocks support:

1. **Dot-notation for nested fields:** `Config.Settings.IsEnabled`
2. **Array/list indexers:** `Items[0]`, `History[2]`
3. **Combinations:** `Items[0].Product.Price`, `Config.Servers[1].Host`
4. **Multiple paths in one block:**
   ```trulic ignore
   order with {
       Items[0].Quantity: 5
       Header.Status: Processing
       Header.Audit.UpdatedBy: "System"
   }
   ```

**Path Resolution:**

- Paths are evaluated **left-to-right**
- Each segment must be a valid field or valid index
- Tooling validates paths at compile-time
- Type safety is fully preserved

## 5.4 Nested updates in generated C#

The compiler groups updates that share a path prefix. In this example, both changes use one copy of `Settings`.

**Trulic Input:**

```trulic ignore
let updated = current with {
    Config.Settings.IsEnabled: true
    Config.Settings.MaxRetries: 3
}
```

**Illustrative Host Output (C# Example):**

```csharp
var updated = current with {
    Config = current.Config with {
        Settings = current.Config.Settings with {
            IsEnabled = true,
            MaxRetries = 3
        }
    }
};
```

**Key Points:**

- The transformation is deterministic and predictable
- The values run in written order (§4.3). When the grouping would run one before a value written ahead of it, the
  generated code holds the values in temporaries first
- Type safety is enforced at compile-time
- Each intermediate level maintains immutability

## 5.5 Array/List Indexers in Deep Paths

Deep paths support array indexing for collections:

```trulic ignore
shape OrderHeader {
  OrderId: Uuid
  Status: OrderStatus
}

shape Order {
  Header: OrderHeader
  Items: List<LineItem>
}

// Update the quantity of a specific item
pure UpdateItemQuantity(
  order: Order,
  itemIndex: Integer,
  newQuantity: Quantity
): Order {
  return order with {
      Items[itemIndex].Quantity: newQuantity
  }
}
```

**Illustrative Host Output (C# Example):**

```csharp
public static Order UpdateItemQuantity(
    Order order,
    int itemIndex,
    Quantity newQuantity)
{
    return order with {
        Items = order.Items.SetItem(
            itemIndex,
            order.Items[itemIndex] with {
                Quantity = newQuantity
            }
        )
    };
}
```

**Bounds for list updates**

A list update checks its index at runtime. An index outside the list throws
a [defect](#311-defects-vs-rejections-adr-0009). Check the bounds before the
update. A `where` clause limits one claim to the inputs it describes.
It cannot protect other callers.

## 5.6 Multiple Deep Updates in One Block

You can update multiple nested paths in a single `with` block:

```trulic ignore
shape AuditInfo {
  UpdatedBy: String
  UpdatedAt: Instant
}

shape Header {
  Status: OrderStatus
  Audit: AuditInfo
}

shape Order {
  Header: Header
  Items: List<LineItem>
}

contextual ProcessOrder(order: Order): Order
  using [Moment]
{
  return order with {
      // Update nested header status
      Header.Status: OrderStatus.Processing

      // Update nested audit info
      Header.Audit.UpdatedBy: "System"
      Header.Audit.UpdatedAt: Moment

      // Update first item quantity
      Items[0].Quantity: 1
  }
}
```

**Paths that share a prefix rebuild it once (#1353).** The compiler merges
the paths under one field into one rebuilt value, because C# refuses a second
initializer of one member and because a record checks the value it holds when
the update is complete:

```csharp
order with {
    Header = (order.Header with {
        Status = Processing,
        Audit = (order.Header.Audit with { UpdatedBy = "System", UpdatedAt = moment })
    }),
    Items = order.Items.UpdateItem(0, (LineItem __items) => (__items with { Quantity = 1 }))
}
```

So a record that two paths change runs its checks (§3.6) one time, on the
finished value: `In.Low: 5, In.High: 6` moves a range from `0..1` to `5..6`
and does not stop at `5..1`, which `check Low <= High` refuses. The paths under
one index of a `List` or one key of a `Map` (`Items[0].Quantity`,
`Items[0].Price`) rebuild that item one time. One index is one expression
written the same way from names, literals, member reads, operators and index
reads, the rule that also finds a repeat (TRULIC2036); any other index (a call,
a `?:`) is an item of its own. Indexes written differently (`Items[i]`,
`Items[j]`) are different items: each is read
from the collection the `with` starts from, rebuilt and checked on its own, and
the collection takes them in the order of each item's last path. So when `i`
and `j` are equal at run time, the item whose last path is written later is
kept: `Items[i].Low: 1, Items[j].Low: 0, Items[i].High: 6` keeps the
`Items[i]` item, `1..6`. An arrow's `with` merges its paths the same way.

**Each field once, and only declared ones (#1353).** A list of field names
sets or names each field once: a construction, a `with`, an `is { … }`
expectation, an `example`, an `init { … }`, an arrow's or a fact's `with`, and
a tag's arguments, wherever the tag is written. A name written twice is **`TRULIC2036`** at the second, and
the message gives the line and column of the first. In a `with`, a field set
whole and again through a deeper path (`In: …, In.A: 1`, or a list and one of
its elements, `Lines: …, Lines[0]: …`) is set twice too; two
paths that share only a prefix (`In.A: 1, In.B: 2`) set two fields, as above,
and so do two indexes the rule reads as different values (`Lines[0].A`,
`Lines[1].A`). In an `is { … }` two conditions on one field are one condition
joined with `&&` (`Qty: > 0 && < 5`, §6.3.1). A shape's or an entity's
construction, an `example`, an `init { … }`, a tag's arguments, and a variant's
or an error's payload where it is built (not in a pattern or an expectation)
build a record from nothing, so no value holds the other fields a path would keep: a
path there (`H.P: 1`) whose head is a field is **`TRULIC2010`** at the path,
whatever its tail names. Set the field whole: a shape or an entity with the short form
`H: { P: 1 }` (§3.15.11), any other value as itself. In a payload the head
counts as written, so the path is its one error, and the path's value is typed
at the field it ends at. A payload is judged against the case the binder
resolved, by its declaring module: the case of the slot's union for a bare name,
and the owner a qualifier and type name resolve to together for a qualified
one, never a namesake that another module declares. A head the record does not declare is the unknown
name below. A path into a list or a map (`Items[0]: 1`) is no field name there
and does not parse. A name the record does not
declare is **`TRULIC2010`** at the name, and in a `with` or an `is { … }` at each segment of a path, and the
help lists the declared fields with a "did you mean" when one is close. The
record is the base's type in a `with`, the shape or the entity a construction
names, the result (or the record a transition row runs on) in an item of
an `is { … }`, and the record the block governs in an arrow's `with`. An `is { … }` reads its
path, so a member of a value that is not a record (`Items.Length`, and its
`Text`) is not a field name, and a shape, an entity or a trait has no
implicit `Text` (§6.3.1); a member the value does not have
(`Items.Lenght`) is `TRULIC2010` with the members it does have. A whole union,
error or enum value has no member but `Text`: a case's field is not a member
of every value of its union, so `is { Who: "ab" }` over a `Pick` with a case
`One(Who: String)` is `TRULIC2010`, as `p.Who` is TRULIC2123 in a body, and
the help names the case to compare whole (`== Pick.One(…)`). A variant's
payload and a pattern keep their own rules for an unknown name (§3.5.1).

## 5.7 Benefits of Deep Path Updates

**1. Readability:**
Deep paths eliminate structural noise and focus entirely on **what changed**, not how to reconstruct the object graph.

**2. Safety:**
Eliminates manual reconstruction errors (copying wrong variables, forgetting fields).

**3. Maintainability:**
When domain models evolve, deep path updates require fewer code changes.

**4. Philosophical Fit:**

- Maintains **total immutability**
- Preserves **declarative syntax**
- No imperative "draft" or mutation blocks

**5. Domain Modeling Freedom:**
Developers can model domain hierarchies naturally without fear of update complexity. Deep domain models remain practical.

## 5.8 Read an item before an update

In this example the rule returns `None` if the order has no items. The
`Some` arm can update the first item because the lookup found it in the
same list.

```trulic ignore
pure UpdateOrderDetails(order: Order): Option<Order> {
  return match order.Items.get(0) {
    Some(item) => Some(order with {
      Items[0].Quantity: item.Quantity + 1
      Items[0].Product.Price: 15.99
      Header.Audit.UpdatedBy: "Admin"
    })
    None => None
  }
}
```

## 5.9 Limitations and Edge Cases

**Paths Must Be Concrete:**
Deep paths must be resolvable at compile-time. Dynamic property access is not supported:

```trulic ignore
// ❌ TRULIC2010 - `Header` is a shape, and an index names an item of a List or an entry of a Map
let fieldName = "Status"
order with { Header[fieldName]: newValue }

// ✅ Allowed - concrete path
order with { Header.Status: newValue }
```

**Indexers Must Be Expressions:**
You can use variables or expressions for indexers:

```trulic ignore
// ✅ Allowed - variable index
let index = 0
order with { Items[index].Quantity: 5 }

// ✅ Allowed - expression index
order with { Items[index + 1].Quantity: 5 }
```

**Optional Fields:**
When updating through optional fields, you must handle `None` cases:

```trulic ignore
shape Order {
  Discount: Option<DiscountInfo>
}

// ❌ Tooling error if Discount could be None
order with { Discount.Amount: 10.0 }

// ✅ Correct - handle Option explicitly
match order.Discount {
  Some(discount) => order with { Discount: Some(discount with { Amount: 10.0 }) }
  None => order  // or reject, or create new discount
}
```

**Unions and Traits:**
A path sets the fields of a record. It does not go through a union, whose value may be another case, or through a trait, whose fields can only be read. Each is `TRULIC2010` at the path. Bind the case and copy it:

```trulic emit
module Docs.CopyACase

shape Order { Id: Integer, Status: OrderStatus }
union OrderStatus { Draft, Confirmed(At: Integer, By: String) }

pure Reassign(order: Order, by: String): Order {
  return match order.Status {
    Confirmed c => order with { Status: c with { By: by } }
    _ => order
  }

  verify "sets the payload of the case" {
    (Order { Id: 1, Status: Confirmed { At: 7, By: "Ann" } }, "Bo") is { Status: Confirmed { At: 7, By: "Bo" } }
    (Order { Id: 1, Status: Draft }, "Bo") is { Status: Draft }
  }
}
```

## 5.10 When to Use Deep Paths

**Use deep paths when:**

- ✅ Updating nested fields in complex domain models
- ✅ Expressing intent clearly ("change this specific value")
- ✅ Reducing boilerplate for deep hierarchies
- ✅ Multiple related changes in one operation

**Avoid deep paths when:**

- ❌ The logic is complex and requires intermediate validation
- ❌ Multiple fields need computed values based on other fields
- ❌ The transformation is better expressed as a dedicated function

In such cases, prefer explicit helper functions with clear names that encapsulate the business logic.

## 6. Verification & Attached Verification Blocks

Trulic attaches verification blocks to the declaration whose behavior they specify. Functions, aliases, and transitions (a read model's rows of facts among them) can carry `verify` blocks.

A function's `verify` and `verify … forall` blocks go last inside its body, after every statement and one blank line ([ADR-0073](adr/0073-a-functions-verification-goes-last-in-its-body.md)). The blocks are declarations, not statements: they never run with the body, and a row cannot read a local of the body. An extern function has no body, so its blocks follow the signature.

```trulic emit
module Docs.VerificationLayout

pure Double(n: Integer): Integer {
  return n * 2

  verify "doubles" { (2) == 4 }
}
```

- A `verify` block in a nested block, such as a branch, a statement after the first `verify` block, and a `verify` block outside a declaration are `TRULIC1015`.
- A block between the signature and the body is `TRULIC2212`. `trulic compile fix` and the editor's quick fix move each block, with the comments above it, to the end of the body.
- The formatter writes a block of one row on one line when the whole printed block fits the width and the row has no comment. A row that the author wrote over several lines joins that line too. A block of several rows keeps one row on each line, and a `forall` law keeps its claims on lines of their own.

The unified verification runtime executes their generated manifest entries.
`trulic compile` enforces the result; `dotnet build` emits code without running
verifications. See [ADR-0002](adr/0002-unified-verification-runtime.md).

## 6.1 The `verify` Block

The `verify` block states concrete success and rejection cases. The following
function forms use the function's return and rejection contract; alias
construction follows [§6.1.4](#614-alias-construction-verification).

- A success row checks the returned value with a comparison (§6.1.1) or a pattern (§6.3). It can then check the events the call emits, `emits [...]` (§7.5).
- A `rejects` row checks the rejection member and any payload the row specifies (§6.1.3).
- Give the block a label. To explain why the examples matter, add `because "…"` after the label and any `fulfills(…)` clause. The reason also applies to universal claims (§6.9). It does not change the result.

```trulic ignore
pure Transfer(
  amount: Money,
  from: AccountId,
  to: AccountId
): Accounts rejects TransferError {
  // ...

  verify "Account Transfers" {
    (100.00, "A", "B") == Accounts { Ledger: { "A": 900.00, "B": 600.00 } }

    // Error assertion - using rejects operator
    (-50.00, "A", "B") rejects TransferError.NegativeAmount
  }
}
```

Function rows can label declared parameters. Parameter labels use the exact
lowercase declaration name; capability labels use the exact PascalCase
capability name. Positional inputs form a prefix, and labelled inputs follow.
Together they must supply each parameter exactly once. A missing, duplicate,
unknown, or misplaced input is an error. A positional input past the declared
parameters and capability tail is `TRULIC2183`.

```trulic
pure Margin(revenue: Decimal, cost: Decimal, count: Integer): Rational
{
  return revenue - cost

  verify "labelled" {
    (cost: 600.0, revenue: 1000.0, count: 3) == 400.0
  }
}
```

`TRULIC6006` advises labels when two positional inputs have the same exact
declared type, even when other parameters separate them. A bare input that
echoes its parameter name does not trigger the advisory. The rule applies to
function `verify` and `verify … forall` rows. Transition and alias rows keep
their existing forms. `trulic compile fix` labels the first ambiguous input
and the positional suffix.

Labels make a row's binding visible. They complement
[argument-transposition mutation](#612-mutation-analysis), which checks whether
the verification surface detects swapped same-typed inputs, and
[attached examples](#8-attached-examples), which give constructed inputs stable
domain names. Neither replaces explicit labels at the call-shaped row.

### 6.1.1 Comparison Expectations

Verify inputs and expected values do not bind the enclosing function's parameters.
This includes fields of a constructed expectation. A row's input is a value,
and a call in a row that rejects or emits is refused outside the handling form
(§4.3): write the value the call returns, or a `match` over a call that has a
handling form (§4.2); to test with a value a rejecting function builds, test
the composition in a function of its own. A whole-subject `is { … }`
predicate reads fields of its result; its local binders take precedence.
`UndefinedReferenceAnalyzerTests.ClosedRoots_DoNotInheritUnrelatedValueBindings`
and `VerifyPredicateEmitGridTests` pin these scopes.

Function verify rows accept `!=` and the four ordering operators `<`, `<=`, `>`, `>=` in addition to `==`. A row orders its two values through one implementation — for two `String` values, the one §3.1.2 names — so a row like `(2) <= 5` passes when the actual value is `≤ 5`, a row over text gives the same verdict on every machine, and the failure message includes the operator so a mismatch is unambiguous.

Each comparison row states one outer comparison. The row operator separates the
subject call from one full expression on its right. In a proof that binds `n`, `(n) >= 0 || (n) <= 0` means
`it(n) >= (0 || (n <= 0))`: only the row-leading `(n)` applies the subject, while
the inner `(n)` groups the variable (§6.1.2). Its expected-expression AST is
`0 || (n <= 0)`.

That ordering compares an `Integer` with a `Boolean`, so analysis reports
`TRULIC2117`. The equality form `(1.0) == 1.0 || (1.0) == 2.0` similarly reports
`TRULIC2116`. These diagnostics follow from the operand type mismatch. A
Boolean comparand may legally contain `&&` or `||` when the outer comparison's
operand types agree.

`is v` and `is not v` are retired spellings of `== v` and `!= v`, and they are
**`TRULIC2220`**. `trulic compile fix` and the editor write `==` or `!=`. `is`
starts a pattern (§6.3).

An entity compares by its identity fields ([ADR-0021](adr/0021-sameness-is-entity-identity.md)), so an expected value
that writes another field of an entity does not check that field. The
compiler follows the compared value through a `with` and its base, each
result of a `?:`, a `match` or a `table`, a list, an `Option`, a case payload,
an event and a rejection payload. A field that the row writes there and
does not compare is **`TRULIC2222`**. A condition or a call argument in the
expected value is not compared, so the compiler does not report it. To check
the field, name it in a pattern, `is { Paid: true }`, or read it through
`it(…)` in a predicate (§6.3.1). To compare by identity on purpose, name an
example of the entity, or check only its identity fields in a pattern. In an
event or a rejection payload, name the field in the payload's braces,
`rejects Late { Bill.Paid: true }` (§6.1.3). For a `==` row whose expected
value constructs the function's own entity result and writes every identity
field, the editor offers an opt-in action that writes `is { … }` with the
same fields.

Separate rows assert separate obligations, and all rows must hold. A `where`
clause restricts the input domain of a `verify … forall` (§6.9.1). Neither
form expresses an arbitrary disjunction between output claims.

```trulic
pure Double(n: Integer): Integer
{
  return n * 2

  verify "bounded result" {
    (2) <= 5     // passes: Double(2) = 4 ≤ 5
    (10) > 0     // passes: Double(10) = 20 > 0
  }
}
```

### 6.1.2 The `it` Subject (ADR-0012)

`it` denotes the block's **subject** — the attached function or transition —
and may appear anywhere in an expectation or a law, any number of times. A
function row starts with its inputs: `(args)`, or `()` when the subject takes
none. The leading list applies the subject, so a one-argument row is
unambiguously an application, never grouping. Parentheses inside the comparand
group an expression and do not apply the subject (§6.1.1). Writing `it` before
the leading list repeats that application and is **`TRULIC2214`** at the `it`;
`trulic compile fix` and the editor's quick fix delete the `it` and keep the
rest of the row.

Inside the expectation, `it(args)` takes one positional argument for each
parameter. Optional capability labels follow in any order.
A bare `it` applies a
subject that takes no argument, wherever a row takes an expression, a `match`
arm body among them; only the row-leading application keeps its parentheses,
`()`. A pattern compares with a constant, so `it` in a pattern,
bare or applied, at the top of an arm, in a payload, a list, a table cell or
after a comparison operator, is **`TRULIC2158`** at the `it` (§3.15.12);
compare with it in a guard, `v when v == it => …`. Another count, or a bare `it` over a function
that takes arguments, is **`TRULIC2128`** at the `it`; write `it(…)` with the
arguments.
A parameter label in an `it(…)` call or in the call of a transition row, as in
`it(y: 1, x: 9)`, is **`TRULIC2182`** at the label, and its help gives the order of the parameters.

A row fixes the [declared capabilities](#available-capabilities) once, from
the labels on the row and the [verification defaults](#handling-contextual-logic-in-verifications).
A bare `it`, an `it(…)` call and a named function call in the expectation
inherit those values. For a function `Net` with parameters `x` and `y`,
`it(9, 1)` and `Net(y: 1, x: 9)` pass the same values. Only `it(…)`
accepts a capability override in an expectation.
In `it(x, Moment: t)`, only this call uses `t` for `Moment`. It inherits
the other capabilities. A comparison of the same
call with the same inputs after inheritance gives `TRULIC2188`.

An explicit capability requires its exact label on a function row, a
transition row or an `it(…)` call. A positional capability gives
`TRULIC2217`. The editor and `trulic compile fix` insert the label when
the declaration and the former `using` order identify the slot. They leave
ordinary positional arguments in place. Duplicate and unknown labels are errors.

Alias construction rows have the separate, restricted form in
[§6.1.4](#614-alias-construction-verification); `it` is not in scope there.

Explicit `it` is needed only where the sugar cannot express the claim — most
often an **algebraic property** that applies the subject more than once:

```trulic
pure Sum(a: Integer, b: Integer): Integer
{
  return a + b

  verify "addition commutes" forall (a, b) {
    (a, b) == it(b, a)
  }
}
```

Here the row-leading `(a, b)` is the first application and `it(b, a)` the second,
so the row claims `Sum(a, b) == Sum(b, a)` rather than restating the body. `it`
resolves to the subject for LSP hover, references, and signature help. A claim
that is not one call compared with one value is an `assert` law (§6.9.8).

A comparison of the subject with itself on the same inputs holds or fails
whatever the function does: `(10) == it(10)`, `(n) == it(n)`, and
`it(n) == it(n)` in a law or a predicate are **`TRULIC2188`**. Two calls are
the same when they pass the same written value to each parameter and
capability; a capability that one call writes and the other leaves to its
default is a different input. Distinct inputs (`it(b, a)`) and nested calls
(`it(it(n)) == it(n)`, idempotence) are not the same call.

### 6.1.3 Rejection Expectations

A function, transition, or row-of-facts `rejects` row asserts that the call
rejects with the member the row names. The row can also check fields of the payload.
Alias construction rejections follow [§6.1.4](#614-alias-construction-verification).

| Spelling | Example | What the row asserts |
| --- | --- | --- |
| Bare member | `(11) rejects TooBig` | the call rejects with `TooBig` |
| Qualified member | `(11) rejects LimitError.TooBig` | the same claim, with the error type written out |
| Positional payload | `(11) rejects TooBig(10)` | `TooBig`, and its payload field equals `10` |
| Braced payload | `(11) rejects TooBig { Max: 10 }` | `TooBig`, and its `Max` field equals `10` |
| Payload pattern | `(11) rejects TooBig { Max: >= 10 }` | `TooBig`, and its `Max` field is at least `10` |

```trulic emit
module Docs.Verify.Limit

error LimitError {
  TooBig(Max: Integer)
}

pure Accept(n: Integer): Integer
  rejects LimitError
  check n <= 10 rejects LimitError.TooBig(10)
{
  return n

  verify "limit" {
    (10) == 10
    (11) rejects LimitError.TooBig { Max: 10 }
  }
}
```

A bare member resolves in the subject's rejection channel. When one member matches the bare name, it names that member.
When several owners carry the name, qualify it to name the owner (§4.2).
A transitions block's channel carries the block's `NotAllowed` and the
members of the union its arrows reject (§3.6.1 item 8). A group of facts
carries the error union its checks declare. A positional
payload names one field, because a variant of two or more fields takes the
braced form only (ADR-0013).

A qualified member may carry an import qualifier in front of the error type —
`L.LimitError.TooBig`. The qualifier and the type resolve together: the
qualifier names a module, and the type is that module's declaration of that
name. So a local `LimitError` and an imported one are two owners rather than
one, and a qualifier reaches only the names its import brings in.

**What is compared.** The member always. A payload field only where the row
writes one: each field the row names is compared with the field the rejection
carries, under that field's declared equality (§3.7.5). A row that writes no
payload says nothing about the payload, and a braced row that names some fields
says nothing about the rest — the same partial rule an `emits` event follows
(§7.5). An expectation is not a construction (§3.5.1): it states which fields
must match, so it owes no field it does not name. A braced payload that names
NO field — `rejects TooBig { }` — states the member alone, and a field named
twice is refused, because an expectation states one value per field.

**A pattern in the braces (#1861).** The braces of an expected rejection or
event also hold the items of an `is { … }` pattern (§6.3.1), which read the
case the call produced: a path (`Holder.Label: "main"`), a comparison chain
(`Max: >= 10`), a nested block (`Holder: { Label: "main" }`) and a bare
predicate over the payload's fields. So a row checks a field of an entity
payload by naming it. A plain `Field: value` keeps its declared equality. The
row checks the member first, then each plain field, then each item, so an item
never reads another member's payload. An item follows the rules of §6.3.1: a
name the payload does not hold is `TRULIC2010` or `TRULIC2002`, a colon-less
comparison of a field is `TRULIC2068`, and a predicate that reads no field of
the payload is `TRULIC2215`. A failing item reports the site
`<Member>.<path>` for a rejection and `events[i].<path>` for an event.

Declared equality is the whole rule, so an ENTITY payload compares by identity
(§3.7.5, ADR-0021). A row that names one example passes against a different
example with the same identity, and says nothing about the other fields. The
example below shows it.

**What a failing row reports.** A call that rejects with another member reports
the member it produced against the member the row named. A payload mismatch
reports the two values, with `<Member>.<Field>` as the site.

**What analysis refuses.** The member resolves against the subject's
rejection channel. Analysis refuses these rows:

| Refused row | Code |
| --- | --- |
| An owner no visible declaration names, or one behind a qualifier the module does not bind | **TRULIC2001** |
| A member the channel does not carry | **TRULIC3004** |
| A plain payload field the member does not declare | **TRULIC2070** |
| A payload field named twice | **TRULIC2036** |
| A member applied to more than one argument list — `TooBig(9)(10)` | **TRULIC2070** |
| A positional payload over a member of two or more fields | **TRULIC2067** |
| A positional payload of the wrong length | **TRULIC2096** |
| A payload value at a governed scalar slot the same rule refuses for a construction | **TRULIC2115** |
| A row whose subject declares no rejection channel | **TRULIC2007** |

Applying a member twice would specify two payloads for one rejection. The compiler rejects that form.

A member of ANOTHER visible error type is a claim the call can never meet
rather than a malformed program, so it compiles and the row reports `Failed`,
naming both members.

**A payload field is a target-typed position.** The value the row writes is
lowered into the field's DECLARED type, the same way a field of a body
construction is, and compared under that type — so the conversions a slot takes
are the ones the language already gives it, and a value the slot cannot hold is
refused wherever a construction at that slot would be refused. A slot whose
conversion refuses the value at run time — a `type` alias whose `check` rejects
it — leaves the row `Unverified` naming the field, because nothing was
compared.

```trulic emit
module Docs.RejectsRows

entity Account {
  Id: Uuid
  Label: String

  example Main {
    Id: "11111111-1111-1111-1111-111111111111"
    Label: "main"
  }

  example Renamed {
    Id: "11111111-1111-1111-1111-111111111111"
    Label: "renamed"
  }
}

error LimitError {
  TooBig(Max: Integer, Holder: Account)
}

pure Clamp(n: Integer): Integer
  rejects LimitError
{
  if (n > 10) {
    reject LimitError.TooBig { Max: 10, Holder: Account { Id: "11111111-1111-1111-1111-111111111111", Label: "main" } }
  }
  return n

  verify "every spelling names the same member" {
    (5) == 5
    (9) == 9
    (11) rejects TooBig
    (11) rejects LimitError.TooBig
    (11) rejects LimitError.TooBig { Max: 10 }
    // The payload is partial: `Holder` is not named, so the row says
    // nothing about it.
    (11) rejects TooBig { Max: 10 }
    // `Renamed` differs from the rejected `Main` in `Label` only, and an
    // entity compares by identity — so this row holds.
    (11) rejects TooBig { Holder: Account.Renamed }
    // An item names the field the identity leaves out, so this row checks it.
    (11) rejects TooBig { Max: >= 10, Holder.Label: "main" }
  }
}
```

### 6.1.4 Alias Construction Verification

Attach a `verify` block after an alias's checks to exercise its real `Create`
operation. Each row has one input, typed as the alias's direct base type.

```trulic emit
module Docs.AliasVerification

type RadiusKm: Integer
  check value > 0 rejects NotARadius("a radius must be positive")
  verify "boundary" {
    (0) rejects NotARadius
    (1) == 1
  }
```

An equality row compares the constructed alias's `Value` with the expected
base-typed value. A rejection row matches the rejection identity from the
first failed check. A declared error member's identity includes its declaring
module and error type; an opaque shorthand keeps its name. Checks run in
declaration order. For an alias derived from
another alias, input conversion constructs the direct base first; a base check
can therefore reject before a derived check runs.

Alias rows accept only `==` and `rejects`. They do not support rejection payload
assertions, patterns, ordering comparisons, `emits`, tags, or explicit `it`
applications. An alias block carries `fulfills` as a function's does (§6.8),
but not `forall`.
An alias rejection is a function's `rejects` channel only where the function's
clause names it (§3.3). A function with no rejection channel still cannot carry
a rejection row merely because a parameter has an alias type. For a named
rejection, the row can name the member as in `(-1) rejects WireId.OutOfRange`
([§3.3](#33-constrained-aliases-validated-types)).

Correct equality and rejection rows are `Verified`. An unexpected construction
success, a wrong value, or a different rejection identity is `Failed`. An
unexpected exception is `Unverified`. The rows run through the same manifest
used by the CLI, live verification, and the test adapter.

Each block needs at least one assertion. An alias has no per-check row-count
obligation; mutation analysis measures whether its rows distinguish changes to
its checks. Specification rows do not change the alias's production Logic Hash.

## 6.2 Success Rows

Write the success value directly in the row. For example, `(10) is { Units: 10 }`
checks the receipt in [§4.6](#46-typed-net-calls). A rejection fails that row.

## 6.3 Pattern Matching in Verifications

The `is` operator is the shape-predicate member of Trulic's pattern-matching family — alongside `match` (case analysis over one input, or a decision table over several, §4.7). Same mental model, distinct mechanisms. A `match` used in a verification row follows the same **ordered first-match** semantics as anywhere else — arms evaluate top-to-bottom, pattern then guard, guard-false falls through, and capabilities are refused in guards (§4.7.6).

For a scalar result, `value` names the result in a predicate. For example, `(1) is { value > 0 }` checks that the result exceeds zero.

For complex return types (shapes, unions), you can use pattern matching:

```trulic ignore
pure ProcessOrder(order: Order): Receipt rejects OrderError {
  // ...

  verify {
    // Simple equality
    (Order.Standard) == Receipt { Id: "...", Total: 100.0 }

    // Pattern matching
    (Order.Standard) is { Total: 100.0, Status: Confirmed }
  }
}
```

### 6.3.1 The `is { }` Field Binder (ADR-0012)

Inside an `is { }` block the **colon binds one field to an expectation**, and the
expectation slot is wide — a value (equality), a comparison predicate, a
predicate chain (desugaring to a conjunction), or a nested `{ }` block. A nested
block means the same as its items written with dotted names, so
`Home: { City: "Oslo" }` is `Home.City: "Oslo"`:

```trulic
shape Receipt { Total: Decimal }

pure Bill(amount: Decimal): Receipt
{
  return Receipt { Total: amount }

  verify "totals" {
    (35.0) is { Total: > 30.00 && < 100.00 }
  }
}
```

In a concrete row, a field value expectation uses the same comparison
conversion as a whole-result expectation (§3.3.1). The comparison reports
`TRULIC2093` when the two values mix sibling aliases, including aliases
inside containers.

The rule in one sentence: *about one field → colon; about the subject as a whole
→ a bare boolean expression* (e.g. Items.contains(x)).
Name each field once. Two items on one field are `TRULIC2036`, whether each is dotted or in a
nested block; write a range as one chain (`Total: > 30.00 && < 100.00`). A value item
(`Total: 35.0`) or a chain item (`Total: > 30.00`) on a name the subject does
not declare is `TRULIC2010`, at each segment of a dotted item, with a
"did you mean" (§5.6). A whole-subject item is a `Boolean`; another value there
(`is { Total }`) is `TRULIC2004`. A case that carries a payload is not a value
without it, so `Status: Paid` for a case `Paid(By: String)` is `TRULIC2157`:
write the payload.
An item reads the subject's members as a record's fields, everywhere in the
item: on either side of a comparison, under `!`, and as a call's receiver
(#1353). A bare name resolves in this order: a name an inner binder takes (a
lambda parameter, a match arm's binding); a field the subject declares
(§3.12); a member its value carries with no argument (`Length` of a `String`,
`Distinct` of a `List`, `Year` of a `Date`, `Keys` of a `Map`, an alias's
`Value`); then a name in module scope. So over `type Name: String`,
`() is { Length: 2 }`, `() is { Length: >= 2 }`, `!(Length >= 3)` and
`2 <= Length` each read the length of the name in code points. A call such as
`Year(1000)` still calls the function of that name. A qualified name that
names a case or a static value of the type the member is spelled like keeps
that reading (`DayOfWeek: == DayOfWeek.Tuesday` over a `Date`).

A value that is not a record also has the member `Text`, its rendering. A
shape, an entity or a trait has no implicit `Text`: over a record, `Text` is a
field the record declares, or `TRULIC2010` (§5.6).

When a bare name is both a member and a case of the union its slot asks for,
the slot decides, as for any bare case (§3.5.1). Over a record with the fields
`Kind: Markup` and `Text: String`, the slot of `Kind: == Text` asks for a
`Markup`, so that `Text` is the case `Markup.Text`; in `Text != ""` it is the
field. When the member fills the slot too (a field `Text: Markup`), the name
has two readings: `TRULIC2187`. Write `Markup.Text` for the case.

A comparison that reads the same member on both sides (`Text: == Text`,
`Length < Length`) gives the same answer for every result, so the row proves
nothing: `TRULIC2188`.

An expectation must read the result. An `is { }` with no item, and a predicate
item that reads no field or member of the result and applies no `it(…)`
(`is { true }`, `is { 2 > 1 }`), check nothing: **`TRULIC2215`** at the empty
pattern or at the item. The same items in the braces of an expected event or
rejection read its payload (§6.1.3), and a predicate there that reads no field
of the payload is `TRULIC2215` too. The rule reads how the item is written; it does not
try to prove that a predicate can fail. A value expectation such as `== 0`,
a field item, an `emits` list and a `rejects` row keep their meaning.

## 6.4 Table of Tuples

The input list in a `verify` block acts as a **Table of Tuples**, replacing rigid pipe-based tables:

```trulic ignore
pure CalculateDiscount(amount: Decimal, tier: Tier): Decimal {
  // ...

  verify {
    (100.0, Tier.Guest) == 5.0
    (100.0, Tier.Standard) == 10.0
    (100.0, Tier.Premium) == 15.0
  }
}
```

## 6.5 Contextual Capabilities in Verifications

See [§6.1.2](#612-the-it-subject-adr-0012) for the scope of each label and
[Handling Contextual Logic in Verifications](#handling-contextual-logic-in-verifications) for the defaults.

```trulic ignore
contextual ProcessOrder(order: Order): Receipt
  rejects OrderError
  using [Moment, CauseId]
{
  // ...

  verify {
    // Neither supplied - the canonical defaults
    (Order.Standard) == Receipt { ProcessedAt: "2026-01-01T00:00:00Z" }

    // Labelled - overrides that capability for this row
    (Order.Standard, Moment: "2024-01-01T12:00:00Z") == Receipt { ProcessedAt: "2024-01-01T12:00:00Z" }
  }
}
```

## 6.6 Logic Completeness via Contract-Based Verification Obligations

To ensure system reliability and prevent under-specification, Trulic enforces **Logic Completeness** through **Contract-Based Verification Obligations**:

Verification is deterministic and contract-driven. It is objective, stable across codegen changes, and aligned with the function's declared contract.

### 6.6.1 Contract Verification Obligations

**Definition**: Every function owes evidence for its outcomes and rejection contract. Public functions also owe a worked row of their own.

A valid caller row counts where its recorded subject calls the function.
Input expressions, expected expressions, failed rows and unrelated calls do not
provide evidence. A private rejection requires a Verified subject call of the
exact callee that exits with the exact qualified rejection kind. A private
function with no callers still owes each reachable outcome (`TRULIC3005`) and
rejection (`TRULIC3002`); it never acquires an own-row requirement.

**Required Verifications**:

1. **Happy Path Obligation**
   - A public function with a body requires one successful row of its own (`TRULIC3001`). A private function requires zero own rows.
   - The [owner and entry-domain rule](#outcome-owners-and-entry-domains) defines the remaining outcome obligations.
2. **Contract Rejection Obligations**
   - Each kind the function can reject with in Trulic owes a verification that returns that kind.
   - If only an alias check at the host entry can return the kind, the alias owes the row. The function owes neither a row nor a rejection-completeness claim for that kind.

**Contract Enforcement**:

- **Closed Rejection Set**: It is a compile/verifier error if a function rejects with a kind not declared in its contract.
- **No Dead Contract Members**: Each declared kind must have a producer and satisfy its evidence obligation. Remove a kind that cannot meet those conditions.
- **No Unreachable Annotations**: Trulic has no `unreachable` annotation for a declared kind.

**Minimum evidence.** Every project and workspace member must meet these obligations ([ADR-0067](adr/0067-one-verification-standard.md)).
A missing success row (`TRULIC3001`), a missing rejection example (`TRULIC3002`)
or an untaken live outcome (`TRULIC3005`) fails the build.
The same rule applies to a [surviving mutation](#612-mutation-analysis) (`TRULIC3017`).
The editor's quick fix on `TRULIC3001` or `TRULIC3002` adds a row that names each parameter and declared capability, and the rejection kind for `TRULIC3002`. Each value is `___`, so the row keeps the build red until the author states it ([ADR-0086](adr/0086-editor-drafts-leave-the-result-to-the-author.md)).
On a comparison of a parameter with a number or a named constant, the editor offers rows at the threshold and one step to each side. The step is the grid of the parameter's type: one for an `Integer`, or the increment of an alias check such as `value == value rounded HalfUp by 0.01`, which gives 99.99, 100.00 and 100.01 around 100.00. A number type without such a check gets no rows. An input that a `value OP number` check of the alias refuses, or that a row of a one-parameter function already gives, is left out. A function whose evidence a protected value decides gets no rows.
The compiler reports `TRULIC4006` for an override in `trulic.json` and ignores the override.
Neither `diagnostics` nor `verify.failOn` can waive these errors.
A failed or unverified `verify` row also blocks the build under the [green baseline rule](#612-mutation-analysis).
A project can still require more evidence or raise the severity of advice.
The source generator also rejects missing success and rejection examples.

Only reachable results of a branching rejection expression contribute kinds.
A computed value of a declared error contributes the kinds its type can hold.
A binding narrowed to one case contributes that case. A `fold` contributes
the kinds of its accumulator type. A verify row demonstrates a kind when it
runs and observes that rejection.

The rule below declares a rejection kind and produces no row for it, so it does
not build:

```trulic fails TRULIC3002
module Docs.UndemonstratedRefusal

error SplitError {
  DivideByZero
}

pure SplitEvenly(total: Decimal, parts: Integer): Rational
  rejects SplitError
  check parts != 0 rejects SplitError.DivideByZero
{
  return total / parts

  verify "an even split" {
    (20.00, 2) == 10.00
  }
}
```

Adding `(20.00, 0) rejects SplitError.DivideByZero` to that block is the whole
fix, and §4.8.3 shows the rule with the row in place.

**The outcome obligation.** Beside the contract obligations above, every
outcome of every reported owner must be taken by evidence
that meets it: a `Verified` verify row whose path takes it, a proven
`verify … forall` claim whose domain reaches it, or a sampled claim that ran
it (§6.6.3, `TRULIC3005`). The decisions are the sides of an `if` statement
or a `?:` conditional, each evaluated leaf of its `&&`/`||` condition, the arms of a
`match`, the leaves of a `when` guard and the rows of a decision table.
Function, alias, shape and entity checks use the same leaf rule
(`TrulicCoverageTests.CheckOwners_RecordEveryLeaf_ThroughSubjectRows`).
A short-circuited leaf records no outcome on that run
(`TrulicCoverageTests.IfCondition_RecordsEveryEvaluatedLeaf`). One verify row can take many outcomes, so the number of
rows a function needs follows from its paths, not from a count: eight `if`s
whose sides two rows take between them meet it
(`OutcomeObligationTests.EightIfsAndTwoRowsTakingEverySide_MeetTheObligation`),
and one row of a twelve-arm match leaves eleven arms owed
(`OutcomeObligationTests.OneRowOfATwelveArmMatch_NamesTheElevenArmsNoRowTakes`).

- A row that `Failed` ran its path, so the coverage report credits it, and
  meets no obligation (`OutcomeObligationTests.AFailedRow_IsCreditedByTheReport_AndNotByTheObligation`).
- An outcome Z3 proves no input reaches is dead code (`TRULIC3022`) and owes
  no row (`OutcomeObligationTests.ADeadOutcome_OwesNoRow`). So is the side of
  a last arm's guard that would leave the match, which exhaustiveness rules
  out (`OutcomeObligationTests.TheSideThatLeavesTheMatch_IsDead_AndOwesNoRow`).
- A row counts wherever it runs: a row of `Price` that calls `Clamp` takes
  `Clamp`'s outcomes too, and the report counts them as by example, with the
  caller's rows named.
  An outcome some input reaches and no caller's row takes stays owed, by a
  row of the function's own. A call to an `extern`
  function ends the recorded path: the host's body is C# and records no
  outcome, while the caller's outcomes after the call are still taken.

#### Outcome owners and entry domains

Each command is an outcome owner. Each fact group is one owner shared by its `Apply` and `Replay` routes. Every selected arrow and `otherwise` is an outcome; guards and checks retain a false/true pair for each short-circuit leaf. An outcome with logic needs evidence under TRULIC3005, even when another arrow enters the same state. Plain arrows count in the report but owe no evidence: they have no guard, update, payload, event or check. Missing evidence remains visible. A proven claim credits only outcomes satisfiable under its `where` domain. Dead-outcome analysis ranges over executable entry routes, including rejected calls, rather than a successful claim's restricted domain.

A check owner counts its check conditions and rejection expressions under §6.6.2. A command or fact group counts arrow alternatives, guards, checks, expressions for targets, updates and events, and local fallback rejection payloads. Inherited arrows contribute only the decorating owner's clauses. The `outcomeOwners` array in `docs.json` records each executable owner's target, kind and CC.

The report covers function bodies, function, alias, shape and entity checks, commands and fact groups.
Outcome owner keys preserve the language's two declaration namespaces:
`Module.Function` names a function and `check:Module.Type` names a checked alias,
shape or entity. A checked type and a function may share a source name without
sharing evidence, branch tables or cached outcome reports. The checked-type key
is also the call graph's check-node key. Independent helper call records name
one zero-based `CheckClause`; they enter no function body and imply no progress
through earlier clauses. Display names and source locations stay as written.
A body's outcomes assume its parameter types' checks, the function's checks,
and the conditions, callee checks and earlier rejections on the path.
A check's own condition is never an entry assumption for its outcomes. A decorating command reaches its own outcomes only after its union entry succeeds.
The compiler's code-root enumerator supplies the guards of each evaluation route:
function checks and alias conversion, `Create` and `Validate` checks sequence;
alias boundary parsers accumulate checks independently. Record parsers also
accumulate checks independently, subject to field availability; draft parsing
skips cross-field checks. Short-circuit leaves still require the operands that
let evaluation reach them.

An outcome is dead only when no legal input of any emitted evaluation route
reaches it. A later alias check can therefore remain live even when conversion
cannot reach that side: its parser can evaluate it after an earlier failure.
`BoundaryParserCoercionTests.AliasParser_RecordsEveryIndependentCheck` and
`BoundaryParserCoercionTests.RecordParser_ChecksKeepAvailabilityAccumulationAndDraft`
pin the parser's owner identities, paths, accumulation and availability gates.

A suggested row must reach its outcome through the row's own entry route:
a function call or an alias conversion. Parser-only inputs are not suggested
as conversion rows. Alias suggestions use the existing alias verify syntax
and leave the expected side blank; shapes and entities gain no verify syntax.

**Total required verifications.** A public function owes at least one happy
path of its own (`TRULIC3001`) and evidence for each of its reported outcomes
(`TRULIC3005`, [owner and entry-domain rule](#outcome-owners-and-entry-domains)).
The [contract evidence rule](#661-contract-verification-obligations) sets its
rejection obligations (`TRULIC3002`).

#### Caller diagnostic history

TRULIC3005 names former caller rows when the same unchanged outcome loses
current evidence. Each public label names the caller, verify block and original
row position. History replaces a protected caller’s identity with “a protected example”,
even if the author protects the caller after the first build.
History explains the diagnostic and never meets an obligation.
The suggested row still belongs to the callee.

CLI processes replace a versioned `.trulic/caller-context.json` snapshot after
complete verification. The editor retains context during its session. The
snapshot stores identities and labels without input, expected or result values.
It retains the latest caller set per outcome while that outcome remains unmet.
Fresh evidence replaces that set. Changed owner hashes, deleted owners and a
changed toolchain invalidate context. Missing, malformed or inapplicable history
leaves the ordinary diagnostic.

The `proofs` report bypasses the proof cache and preserves caller history at
the supplied root.

Open-file callbacks supply a partial population and reconcile only measured
owners. Only a complete current workspace population prunes absent owners.
`CallerRowGatingTests.PartialCallbacks_KeepClosedWorkspaceHistory` crosses
closed callees and closed dependencies with an unrelated judged module.
The coordinator validates captured generations and module references under its
lifecycle lock before it admits history. Shared diagnostic wording reads the
admitted context; it does not replace it.

### 6.6.2 Cyclomatic Complexity (CC)

Trulic measures the decision paths in each executable owner's source.
For a function with a body, start at one and add the contributions below.

| Source | Contribution |
|---|---|
| A `check`, `if`, `else if`, conditional value (`? :`) or `when` guard | 1 |
| Each short-circuit AND or OR in the chain that controls one of those conditions | 1 |
| A `match` on one input | Number of retained arms minus one |
| A table over several inputs | Number of retained rows minus one |

A Boolean value such as `return a || b` adds no decision by itself.
In `if (a || b)` the condition adds one for the `if` and one for the OR.
Nested decisions count separately. A decision in a lambda body contributes
to the enclosing function. A called function has its own count.

Omit [arms and rows the compiler drops](#31512-patterns-are-checked-against-their-position). For example,
`match b { true => 7, false => 8, _ => 99 }` adds one.
An outcome that the solver later proves unreachable still counts.
See [Cyclomatic complexity](guide/complexity.md) for a worked count.

**Configured ceiling.** `trulic.json` accepts `"complexity": { "max": 6 }`.
`max` is an optional integer from 1 through 2,147,483,647. An absent section or `max` sets no ceiling.
TRULIC3023 warns once per executable owner whose CC exceeds `max`.
The ordinary `diagnostics` overrides accept `warning`, `error`, `info` and `none`.
The ceiling has no owner-local syntax or exemption. It changes no coverage obligation.

**Coverage and complexity.** CC sets no number of rows. The
[outcome obligation](#661-contract-verification-obligations) determines which
outcomes need evidence. For example, `return a > 1 && b > 1 ? 1 : 0` has six
outcomes. The conditional value has two, and each comparison has two.
When `a` is 1, the runtime records no outcome for `b > 1`.
An `if` without an `else` still has a false outcome. See [source coverage](coverage.md).

### 6.6.3 Verification Rules and Diagnostics

**Verification Failures**:

The build fails if any of the following conditions are not met:

1. **Untaken Outcome** (TRULIC3005):
   - An outcome of a decision in the body has no evidence that meets it
     (§6.6.1). The rows run first, so it is judged after execution. One
     diagnostic names each such outcome at its source location.
   - If a failed example reached it, the diagnostic points to that row.
     For a function example, the CLI and editor show the arguments, expected
     and actual results, and decisions in the subject call and its helpers.
     A passing row on the same path meets the obligation. The failure remains.
   - For an unvisited outcome, Z3 can suggest inputs with `___` as the expected value.
     Resolve failed examples before you use `compile fix` to add rows.
   - Example: ``TRULIC3005: Sign: then branch of `if (n < 0)` (line 8) is reached by no verify row. The inputs (n = -1000) reach it: `trulic compile fix` adds the row `(-1000) == ___`, and the expected value is yours to state``
   - `trulic compile fix`, and the editor's quick fix, insert that row into
     the function's first verify block, by one plan
     (`CompileFixCommandTests.Default_AddsTheSuggestedRow_WhoseBlankKeepsTheBuildRed`,
     `SuggestedRowQuickFixTests.QuickFix_AddsTheRowTheMessageNames_AsCompileFixDoes`).
     The expected value is never read from the code: a row that states what
     the code does is a snapshot of it, not a claim about what it should do.
     `___` is reported (`TRULIC2002`) until the author writes the value, so
     the build stays red.
   - When no input a row can write is found, no row is suggested, and the
     message says so: ``The verifier could not name inputs a row can write
     that reach it, so no row is suggested``. That is the case for an input
     such as a `String`, which the encoder knows only by equality,
     for a body that holds a form the encoder does not model (a
     decision table, a relational match pattern such as `< 0`, or a match with no
     closing arm),
     and for a question Z3 does not decide.
   - When a decision on the path reads a protected value (§9.6), the message
     names no input: ``An input reaches it, but the hint leaves it out, because
     a protected value decides it``. Neither `compile fix` nor the editor adds
     a row.
   - The [minimum evidence rule](#661-contract-verification-obligations) applies even when the project requests a lower severity.

2. **Missing rejection example** (`TRULIC3002`). Add a row for the rejection that the function produces.
3. **Rejection contract**. Remove an unused rejection (`TRULIC3003`) or declare a missing one (`TRULIC3004`). See [rejection obligations](#rejection-obligations).
4. **Untaken decision outcome** (TRULIC3005). Each live arm needs evidence (§6.6.1).
5. **Unreachable table row** (TRULIC2013). An earlier set of rows already covers every input.
6. **Incomplete decision** (TRULIC3027). [Coverage](#473-semantics--tooling-guarantees) fails or the verifier cannot establish it.

7. **Unreachable Outcome** (TRULIC3022, #1276):
   - The [owner and entry-domain rule](#outcome-owners-and-entry-domains) defines reachability. For function-body outcomes, the function's `check` clauses, its parameters' alias checks, the `check` clauses of a shape or entity parameter's type, or of the record an alias parameter type names (and of each record nested in it, §3.6; every type is the declaration it binds where it is written, so a same-named declaration in the function's module is never read in its place), the conditions on the outcome's path, the `check` clauses of the functions it calls before the outcome and the earlier rejections that did not fire decide it, and the message names each one Z3 used (for example ``the condition on line 25 and the check of `Id` on line 9 leave no input for it``). Dead code is a bug, so it is an ERROR by default; `diagnostics` in `trulic.json` can lower it. Code inside a dead outcome is reported once, at the outcome, and an outcome the solver cannot decide is never reported. For a `match` without arm guards, the verifier considers dead arms in source order. It gives no removal advice if the patterns still need the arm to cover the full domain after earlier removals (§4.7.3). A function with a parameter whose checks cannot be stated (a check of another module that calls a function or reads a name besides its fields and `value`, among others the coverage rules list) reports no dead outcome at all. `trulic compile fix` removes the outcome in a system that analyzes with no error, where the result still does (a dead `else`, a dead `then` of an `if` without `else`, a dead match arm, a dead table row) and the removal keeps what the function does: a removal that drops the condition is made only when the condition cannot throw or reject (no call and no arithmetic). A lowered `TRULIC3022` keeps the outcome, and nothing removes it. The editor reports the same diagnostic with a quick fix that makes the same removal, and fades the dead code: the diagnostic spans the branch body, the match arm, the table row, the guard condition, or the code after an `if` to the end of its block (the continuation passes out of an enclosing branch when its sibling exits; a terminal chain without dead following statements names its redundant condition instead, or its unreachable false outcome without a fade range when evaluation can fail), tagged `Unnecessary`, at the severity `trulic.json` gives the code (a code set to `"none"` shows nothing). Coverage leaves a dead outcome out of its totals ([docs/coverage.md](coverage.md#what-a-proof-covers)).
   - Example: `TRULIC3022: Sign: else branch (line 14) is unreachable: the conditions on lines 9 and 12 leave no input for it. Remove it.`

<a id="rejection-obligations"></a>

**Landings and alias rejections** (ADR-0041). The obligations count a
rejection that a landing raises (§3.3) as they count a `reject` statement and a
`check`. Each rejection the function raises needs a `rejects` row
(**`TRULIC3002`**). A raised rejection that the clause does not carry is
**`TRULIC3004`**. A declared rejection kind with no producer in the body,
the callees, or the host entry checks is **`TRULIC3003`**, an error by default.
`diagnostics` in `trulic.json` can change its severity. Rejection
completeness (`vc.reject.*`, ADR-0010) runs for each channel that names a whole
declared error. Its result for a member is `vc.reject.F.Low`. When two owners in
the clause each owe a result for a member of that name, as in `rejects E2 | L.E`
with `L` for `P.Lib`, those results name the declaring module and owner:
`vc.reject.F.P.App.E2.Low` and `vc.reject.F.P.Lib.E.Low`. A kind the function only hands on from a call has no site of
its own for the solver to read, so only a passing row of the function that
rejects with it verifies its completeness claim. A row of the callee does not.
Without the row, the claim fails and names the row to add.

A temporal call contributes the rejection kinds its argument can produce. The
constructor rules for `plus` and `at` are in §3.1. The compiler follows immutable
`let` bindings to those constructors. Parameters, fields, function results and
other expressions keep the declared channel. A `match` arm for a kind the call
cannot produce is an error. Hover describes the decision for the call.

A rejected error value contributes every member its bound type can hold to
these obligations, including through an alias or a call. A check head also
hands on a callee's rejection, as a body call does. The type alone does not
prove a member producible: without a passing witness row, completeness can
return `Refused` ([ADR-0010](adr/0010-witness-first-rejection-completeness.md)).

**Rationale**: This contract-based approach is:

- **Objective**: Based on function signature and AST structure
- **Deterministic**: Same code always produces same obligations
- **Contract-Aligned**: Directly reflects the function's declared behavior
- **Stable**: Not affected by codegen implementation details
- **Simple**: Straightforward mapping from contracts to required verifications
- **Hard to Game**: Cannot be satisfied with artificial verifications that bypass actual logic

### 6.6.4 Example

```trulic ignore
// CC = 5. The obligation is the outcomes: both rejections, and every arm of
// the match, each taken by a row (§6.6.1)
pure ProcessOrder(
  order: Order,
  inventory: Inventory
): Receipt rejects OrderError
{
  // CC breakdown (§6.6.2):
  // Start: 1
  // +1 for if (empty order check)
  // +1 for if (stock availability check)
  // +2 for match with 3 cases (3-1=2)
  // Total CC = 5

  if (order.Items.Length == 0) {
    reject OrderError.EmptyOrder
  }

  if (!hasStock(order, inventory)) {
    reject OrderError.InsufficientStock
  }

  match order.Status {
    Draft => return processAsDraft(order)
    Confirmed => return processAsConfirmed(order)
    Shipped => return processAsShipped(order)
  }

  verify "Order Processing" {
    // Happy path verification 1: Draft order with stock
    (Order.DraftWithItems, Inventory.Sufficient) is { Status: Success }

    // Happy path verification 2: Confirmed order with stock
    (Order.ConfirmedWithItems, Inventory.Sufficient) is { Status: Success }

    // Happy path verification 3: Shipped order with stock
    (Order.ShippedWithItems, Inventory.Sufficient) is { Status: Success }

    // Rejection verification 1: Empty order
    (Order.Empty, Inventory.Sufficient) rejects OrderError.EmptyOrder

    // Rejection verification 2: Insufficient stock
    (Order.DraftWithItems, Inventory.Insufficient) rejects OrderError.InsufficientStock
  }
}

// Outcomes the rows must take (TRULIC3005 names any they miss):
// - the then side of each `if`: the two rejections
// - the false side of each `if`: every happy path passes both
// - each of the three match arms: Draft, Confirmed, Shipped
// Total: 5 rows, because no row takes two arms
```

## 6.7 Logic Hash

The [Logic Hash](../CONTEXT.md#verification) identifies the executable logic
of a declaration, including the logic it calls. Changes to comments, business decisions or
`verify` rows leave that hash unchanged. The proof cache uses it to check
whether a proof still applies. Mutation evidence also depends on the rows
(§6.12).

For event replay, see [read models](#314-read-models).

## 6.8 The `fulfills` Keyword (Requirement Traceability)

The `fulfills` keyword links a `verify` block, `pure` function, or transition arrow to one or more external specification references — such as issue tracker IDs, ticket numbers, or URLs. This creates a machine-readable chain from business requirement to executable proof.

### Syntax

`fulfills` accepts one or more string literals as reference IDs. It attaches directly to a function signature, a transition arrow, or the header of a `verify` block on a function, a type alias (§6.1.4) or a transitions block:

```trulic emit
module Docs.Traceability

// Attached to one verify block
pure ShippingFee(weightKg: Integer): Integer
{
  return weightKg > 50 ? 100 : 20

  verify "Heavy surcharge" fulfills("SPEC-104", "GH-123") {
    (60) == 100
  }
  verify "Standard rate" {
    (10) == 20
  }
}

// Attached to a type alias's verify block
error WeightError { NotPositive }

type WeightKg: Integer
  check value > 0 rejects WeightError.NotPositive
  verify "Positive weight" fulfills("SPEC-105") {
    (0) rejects WeightError.NotPositive
    (1) == 1
  }

// Attached to a function signature
pure IsFreeShipping(orderTotal: Integer): Boolean
  fulfills("SPEC-201")
{
  return orderTotal >= 500

  verify "Free from 500" {
    (500) == true
    (499) == false
  }
}

// Attached to a transition arrow
union Status {
  Draft
  Confirmed

  transitions {
    Confirm: Draft => Confirmed
      fulfills("JIRA-42")
  }
}
```

`examples/Governance.trulic` uses both the function and the verify-block form.

### Semantics

- **Multiple references**: `fulfills` accepts any number of string arguments. Each is treated as an opaque reference ID — an issue key, a URL, or any identifier meaningful to the project.
- **Scope**: When attached to a `verify` block, only that specific proof is linked. When attached to a function or transition, the entire function/transition is linked.
- **Documentation output**: `trulic compile` lists the IDs on each module page and groups every fulfilling site by ID on a `REQUIREMENTS.md` page.
- **Verification coupling**: The module page shows the outcome of each `verify` block beside its IDs, and `REQUIREMENTS.md` shows it beside the block under each ID, so a failing block names the requirements it leaves unmet.

### Linking IDs to a tracker

The `trackers` map in `trulic.json` maps an ID prefix to a URL template with an `{id}` placeholder:

```json
{
  "trackers": {
    "JIRA": "https://jira.example.com/browse/JIRA-{id}"
  }
}
```

The generated docs then render `fulfills("JIRA-42")` as a link to `https://jira.example.com/browse/JIRA-42`, on the module page and on `REQUIREMENTS.md`. The same substitution links `JIRA-<n>` tokens in `rationale` blocks and `because` text. A template without `{id}` is a config error (`TRULIC4003`). On a module page, an ID shaped like `PREFIX-<n>` whose prefix has no entry stays an unlinked code span, with a warning (`TRULIC4007`).

### Coming from Gherkin, SpecFlow, or Reqnroll

A `.feature` file names a business rule, its scenarios name business outcomes, and its tags or links point at requirements. In Trulic, the function or transition is the rule, each `verify` block title is a scenario name, its rows are the examples, and `fulfills` carries the requirement links. Move the links when you move the scenarios; `REQUIREMENTS.md` then replaces the review path from requirement to scenario.

### Tooling Guarantees

- The compiler extracts all `fulfills` references and includes them in the JSON documentation artifact.
- If a `pure` function carries `fulfills` but has no `verify` block, the compiler warns that the requirement link is unverified (`TRULIC2025`). Transition arrows are not checked this way.

## 6.9 Universal Claims (`verify … forall`)

`verify` rows are example-based. A `verify` block with `forall` asserts a **universal** claim — the law must hold for every input in the bindings' domain — and the compiler is obligated to answer it. The [prover](adr/0047-internal-smt-solver-and-z3-cross-check.md) attempts the claim first. When it cannot model an operation exactly, the sampler can try the claim (§6.10).
Each claim carries one badge.

| Badge | Meaning |
|---|---|
| `proven` | Every assertion has a reachable input. The prover establishes the claim and the modeled defect checks over the domain |
| `sampled(N)` | Each assertion held on at least `N` sampled cases. The reason proof was unavailable still warns |
| `failed` | The run confirmed a counterexample |
| `unverified` | The claim has no certified answer (§6.9.3) |
| `refused` | The sampler declined or could not finish after proof was unavailable (`TRULIC3008`) |

A successful `verify` row without `forall` is `verified`, rather than `proven` or `sampled(N)`. Its other states follow §6.9.3. `forall` is allowed on a function's `verify` block and on a `transitions` block's (§6.9.6). The keywords `proof` and `conjecture` are removed: writing either is a parse error whose hint names the `verify … forall` spelling.

Which tier a claim belongs in, and what neither upper tier can state, is in the usage guide under [When to use which](guide/modeling.md#when-to-use-which).

```trulic
pure ApplyDiscount(item: Decimal, rate: Decimal): Rational
{
  return item * (1.0 - rate)

  verify "concrete" {
    (100.00, 0.10) == 90.00
  }
  verify "zero rate is identity" forall (item) {
    (item, 0.0) == item
  }
  verify "discount never exceeds the input" forall (item, rate) where item >= 0.0 && rate >= 0.0 {
    (item, rate) <= item
  }
}
```

### 6.9.1 Syntax

```
verify "<label>" [ fulfills("<req>", ...) ] [ because "<reason>" ] forall (<binding>, ...) [ where <condition> ] {
  ( <args> ) <op> <expr>
  ( <args> ) is { <predicate> }
  ( <args> ) never rejects
  ( <args> ) rejects <kind>
  assert <condition>
  ...
}
```

- The enclosing function is implicit; each row's `(args)` tuple is the call site, exactly as in `verify`.
- An `assert` row is a **law**: a `Boolean` condition that must hold for every input. It has no call site of its own, so the condition applies the function with `it(…)` as often as the claim needs (§6.9.8).
- A binding that writes a type uses it, even when its name matches a parameter. A binding without a written type inherits a same-named parameter's type or, with no match, takes its type from its uses. Write a type to state it explicitly (`x: Bytes`).
- A claim reads only the names its `forall` list binds. Reading an omitted enclosing parameter in a row or `where` clause is **`TRULIC2184`**; `trulic compile fix` and the editor's quick fix append every missing name in parameter order. A listed binding may shadow or retype a parameter. A name listed twice is **`TRULIC2003`**.
- The optional `where` clause restricts the domain to inputs satisfying the predicate.
- Comparison rows use the syntax and semantics in §6.1.1.
- The optional `fulfills(...)` clause links the claim to one or more external requirement IDs; references surface in the Requirements Coverage view (§6.8) under `kind: "verification"`, as a `verify` block's do.
- `<op>` is one of `==`, `!=`, `<`, `<=`, `>`, `>=`. The ordering forms are also accepted in `verify` rows without `forall` (§6.1.1); a `forall` block additionally accepts `forall`-bound names in `<args>` so the same row is answered over a domain rather than a single tuple.
- `never rejects` requires success on every admitted input. `rejects Fault.Negative` requires that rejection kind on every admitted input. A different kind or a success fails the assertion. Check a payload in a concrete example (§6.1.3).
- For functions, check events in concrete rows. The solver and the sampler refuse function claims with `emits`. Command claims follow §6.9.6.
- Each label names one verification entry, so labels that name the same entry are an error, **`TRULIC2156`**. A label is unique within its declaration: a function (with or without `forall`), a type alias, or a shape's, entity's or union's transitions (its rows of facts among them). Labels that differ only where the entry name drops them also name the same entry: a `forall` entry turns every character that is not a letter or digit into `_` (`a-b` and `a b` are both `forall_F_a_b`), a `verify` entry drops punctuation (`a-b` and `ab` are both `F_ab`) and numbers the rows of a block with more than one row (`x` and `x Case1` share `F_x_Case1`), and the owner and label join with `_` (`c` on `A_b` and `b c` on `A` are both `A_b_c`). The message names both labels. The same label on two declarations is fine when the entries differ.

### 6.9.2 Discharge

After a proof refusal, a completed sample must reach every assertion (§6.10).
If it misses one, the claim is `unverified` (**TRULIC3007**) unless a counterexample or defect fails it.
This result says nothing about whether the domain is empty. Section 6.9.7 describes the separate check of a proof.

The SMT tier covers linear arithmetic over `Integer`, booleans, equality and ordering, member access (as uninterpreted projections), and conditional expressions. It reads a payload-free variant as a value (`Status.Draft`), and an equality with one as that variant's recogniser over the other side, whatever the union's other variants carry. It builds a case with a payload, written as a call (`Hold(n)`) or as a record literal (`Checking { Rid: 1, Nights: n }`, bare or owner-qualified), as the case's constructor over the field values in field order: its recogniser holds, each payload accessor reads its value back, and an arithmetic value must fit its field as a `with` update must. It builds a shape's or an entity's record literal that names each declared field once (`Room { Count: 0, State: Free }`) as the record whose fields are the literal's values. A field declared as an `Option`, a `List`, a `Map` or a `Set`, or at a type parameter, has no sort this tier builds a value of, so a case or a record literal with one (`Hold(Some(n))`, `Bag([n])`) is `refused` and the sampler answers, and so is one whose field value is a form the tier does not read. It reads a `with` over a shape's or an entity's declared fields as the record whose named fields are the updates and whose other fields are the base's; a nested path or an index in a `with` refuses. An `is { … }` row compares each named field by its declared equality, and a predicate item reads the result's fields by name. A returning guard clause uses the rest of its block as the false branch, so `if (c) { return a } return b` encodes like `if (c) { return a } else { return b }`. Function calls are inlined for visible in-module functions, in a `check` clause and a decision-table guard or `let` as well as in a body: the callee gets a fresh lexical frame, its arguments and its return answer to their declared slots, and its own `check` clauses are assumed as facts under the path that reaches the call. A callee whose body this module cannot see — imported, or reached through an extern — is refused because its body is opaque under the encoding, and so is a recursive callee, which is a finite unfolding with no fixed point this tier builds. A `rounded` operation (§4.8.5) encodes in these positions too, in every rounding mode, as the proof tier encodes it. It reads a `match`: the subject is encoded once, the arms the emitter keeps (§3.15.12) fold into a conditional chain in source order, a literal arm compares against the subject, a wildcard or a variant arm matches, a payload binding reads an uninterpreted accessor, and a `when` guard conjoins to its arm. A union subject keeps its uninterpreted sort — a wider reading is not a wider equality (§3.7.5) — and gains two facts the tier asserts about it: it is one of the union's variants, and it is not two of them. A statement `match` encodes each arm as the body that holds it: a block arm as a block, and a `reject` arm as a path on which no value is produced, as a `reject` in an `if` is (below). Six forms the encoder does not state produce an encoder gap, with the form named; their public claim result is `Unverified` (`TRULIC3007`): a nested pattern, a payload slot that is itself a pattern, arms naming two unions, arms that do not close the subject's domain, a match over a rejecting call (the handling form, §4.2), whose subject is an outcome this tier has no sort for, and a union whose effective variant list the binder cannot pin. `RefusalCause.UnencodedMatchExpression` in `src/Trulic.Verification/SmtEncodingPolicy.trulic` carries the same list, and the refusal census counts what the corpus reaches of it. It reads a decision table as it reads a `match`: each input is encoded once, the rows the emitter keeps fold into a conditional chain in source order, and a row is taken when each cell holds as a pattern over its column, so where two rows hold the first one gives the result. A column whose patterns name a union gains the same two facts as a union subject. The rows close the inputs' domain as arms close a subject, a union input by its cases. Rows that do not close it produce an encoder gap, `Unverified` (`TRULIC3007`), as such arms do; when an input has no row, the coverage check of the table (§4.7.3) names that input. A [structural fold](#structural-folds) causes a refusal before the encoder examines its arms. Outside such a fold the encoder does **not** read a lambda anywhere a claim reaches: a claim whose row, `where` clause or inlined body holds one, outside an arm the emitter drops (§3.15.12), is `Unverified` with **TRULIC3007**, whatever the expression is made of. Only a Z3 `refused` result can give a claim the `sampled(N)` badge. Trulic also uses samples to check a proof (§6.9.7). It runs the claim on the Core-IR evaluator ([ADR-0049](adr/0049-core-ir-evaluator.md)), so it runs a `match` with the arms the emitted program keeps. The one arm-local binding of the subject is the handling form's success binding (§4.2), and the encoder reports that form as `Unverified` with `EncoderError`, so the dispatcher does not ask the sampler. The encoder does not read a binding arm as a variant arm. The sampler can draw a union when it can draw the payload of every case (§6.10). A subject no arm takes is `Unverified`, and it is not a defect: the emitted program throws there, and the defect set is closed (§3.11). An encoder gap for a lambda prevents a sample.

In a row or a function body, the proof assumes each callee check **under the condition that reaches the call**. In the written `where` clause the proof must establish that check under the same condition (§6.9.3). A `check` is a fact about the arguments the callee accepts, so it holds wherever the callee's value is used and says nothing about a path the call does not lie on. The tier writes that condition — the *guard* — as it descends, and assumes `guard ⇒ check`:

| The call sits in | The guard is |
|---|---|
| an expression under no branch | always true |
| the `then` branch of an `if` | the `if` condition |
| the `else` branch of an `if` | the negated `if` condition |
| the right operand of `&&` | the left operand |
| the right operand of <code>&#124;&#124;</code> | the negated left operand |
| a nest of those | the conjunction of them |

`&&` and `||` are on the table because they short-circuit: the right operand runs only when the left lets it through. The left operand runs whenever the expression does, so a call there is unguarded.

The same guards apply to arithmetic. For example, `x >= -1000 && x <= 1000 && x * x < 1000000` bounds both sides of the product. A bound after the product cannot protect it.

A guard applies only to the operations it reaches. A branch in one assertion supplies no fact to a sibling.
A call that can reject under the right operand of `&&` in a function body follows §4.3 (`TRULIC2139`).
That restriction does not apply to a `forall` row or a `where` clause.

A value assertion applies where the calls it needs return a value. The guide, `docs.json` (`narrowedBy`) and `trulic compile -v` identify each such call in the row that can reject. They give the row number, the declaration and the source position. A call can appear here even if `where` guarantees its success.

A rejection assertion observes the subject before its checks or body can exclude an input. Bindings, `where` and the requirements for a valid argument still apply. For example, if `Price` checks that `n > 0`, `(n) == n` says nothing about zero. On the same domain, zero disproves `(n) never rejects`. See [ADR-0090](adr/0090-rejection-claims.md).

A `reject` statement, and a landing that rejects on the function's `rejects` clause (§3.3), are paths on which no value is produced, so a value claim is answered on the domain without them, as for a `check`: `if (i < 0) { reject E.Neg } return i` and `check i >= 0 rejects E.Neg` get one verdict. The payload of a `reject` runs before the path ends, so the tier reads each part of it that can fail on that path. A failed `check` evaluates its rejection payload after the earlier checks pass. This applies to the function, each inlined callee and each alias or record that the function constructs. The proof tier checks the payload on that path. The sampler and the counterexample replay evaluate it before they exclude the rejected input from a value claim. A defect that the run confirms fails the claim.

The proof tier assumes a callee's checks only for what runs after the call. It reads the operands of a statement and the parts of a payload in source order (§4.3), so an operand to the left of a call does not assume the call's checks. If the tier cannot read a payload on a reachable path, it refuses the proof and the sampler answers.

A claim false on an input the function returns on still fails. An inlined callee's landing rejects on the callee's own clause, so a landing in a callee without one adds no rejection to the caller. A landing in a position the tier does not encode, in the function or in any callee it inlines, refuses the claim. A row's `is { … }` runs after the function returns, so no `rejects` clause carries a record it builds, and a failing check of that record rejects the row. When the tier reaches a checked shape or entity construction it can otherwise encode in an `is { … }` row, it refuses the claim before it reads the record's checks (#1592). This rule covers literals and `with` updates, also in an inlined callee's arguments, checks or body. The refusal names the record's declaration and where the row builds it, and the sampler answers the claim (§6.10). A record the function's body builds is read as above.

In a value assertion the sampler (§6.10) follows the same rule. It evaluates the branch each sample takes, so a callee it does not call imposes nothing, and a callee it does call rejects the sample when the sample fails the `check`. A landing reads the same way: the sampler evaluates `.Value` of an alias value, and a landing whose rejection the function's clause carries rejects the sample when the value fails the alias's check. A row argument first lands on its parameter slot, so both tiers exclude an input that fails the slot's alias or record checks before the function runs. Both tiers therefore answer under the same precondition.

Each assertion must have at least one input on which the expectation runs. A rejection counts for a rejection assertion.
Different assertions can have disjoint domains.
If one domain is empty, the claim is `unverified` with **TRULIC3025**.
If the verifier cannot establish reachability, it withholds proof without calling the domain empty (§6.9.7).
After a proof refusal, a completed sample that misses an assertion gives `unverified` with **TRULIC3007** (§6.10).

`Rational` and `Decimal` encode as Z3 `Real`, with different typed domains (§4.8.8). Decimal inputs retain their finite coefficient, scale and range constraints. Rational arithmetic has no Decimal bounds. Division requires a nonzero divisor. Grid operations select an exact Rational point; explicit representation conversions require exact representability and range. Integer-only arithmetic retains checked overflow obligations.

Real UNSAT can establish permitted universal claims over Rational. A SAT answer needs complete exact Rational inputs and validation of refinements, path and observed outcome. Algebraic-only models provide no Rational witness. Unsupported Real quantifiers refuse honestly. Operational allocation, cancellation and solver failures grant no proof or domain outcome. The same evidence admission applies to inhabitation, alias landing, coverage, reachability, invariants, rejections and mutation comparisons.

The proof tier uses whole numbers for the time types marked `Int` below (ADR-0029). A time LITERAL encodes to the whole number its unit gives, read by the runtime's own boundary parser, so a `where` clause can state a concrete bound. The count comes from the type the literal names, as `Date("2026-01-01")` does, or from the position of a bare text — a parameter slot, a sibling operand, a call argument, or a declared return. A text the literal rule refuses (§3.3) reaches no count and the claim is refused; a literal of a name off the `Int` rows below reaches none either.

Reading a civil COMPONENT off a time value refuses: `.Year`, `.Month`, `.Day`, `.DayOfWeek`, `.DayOfYear`, `.StartOfMonth`, `.EndOfMonth`, `.DaysInMonth`, `.Hour`, `.Minute`, `.Second`, `LocalDateTime.Date`, `LocalDateTime.Time`, `.StartOfDay` — every zero-argument member of the temporal table in §3.1. Civil conversion is not linear integer arithmetic, so no term over the count the value encodes as gives the component. `daysUntil` is a difference rather than a component and still discharges. A shape's own declared field of the same name is unaffected: the refusal is keyed on the receiver's declared type, not on the member's name.

| Name | SMT sort | Unit |
| :--- | :--- | :--- |
| `Instant` | `Int` | ticks from `1970-01-01T00:00:00Z` |
| `LocalDateTime` | opaque | equality discharges by value; arithmetic and ordering refuse |
| `Duration` | `Int` | ticks |
| `Date` | `Int` | days from `1970-01-01` |
| `Time` | `Int` | ticks from midnight |
| `CalendarDuration`, `Zone` | uninterpreted | — |

Each timeline input is assumed inside its host range, on both sides of the discharge (ADR-0029).

- **On the input side**, the range restricts the quantified domain. A difference of two dates then cannot overflow, and a claim true of every `Date` does not fail on a day number the type excludes. The range is a fact about the host type's REPRESENTATION: no `DateOnly`, `TimeOnly`, `System.DateTime` or `DateTimeOffset` value lies outside it, and that fact alone carries the bound. Every emitted member also normalises an `Instant` parameter with `ToUniversalTime()` on entry (ADR-0022), so the encoded ticks are UTC ticks. An `Integer` input is held to its range as well, so a claim that fails only for a number that no `Integer` holds is true. A computed `Integer` outside the range is a different question: it throws, so it is a reachable defect (ADR-0008). The range is asserted on a value that ENTERS the claim — a parameter, a `forall` binding, and a field projection through the bullet below — never on a derived arithmetic term, whose bound is the obligation side's question instead. A `forall` binding takes the range of its written type. Only an untyped binding inherits the range of a same-named parameter; an untyped binding with no match takes the type inferred from its uses. The binding's type must agree with the SLOT the row fills. The test there is the timeline NAME rather than the range, because two timeline names may share a range and still differ in the arithmetic table: a row filling a timeline slot with a different timeline name is refused, as is one the encoder cannot type. A comparison and a `?:` whose branches disagree take the same test, with no exception. A `?:` whose branches have NO common sort refuses as well, naming both types rather than letting the solver report incompatible sorts — but two arithmetic branches always have one, so an `Integer` beside a `Decimal` still discharges: Z3 coerces the `Int` to a `Real` exactly, and the emitted C# widens the `long` to a `decimal` exactly.
- **On the obligation side**, the range is what a timeline result is checked against. `Instant + Duration` is checked against the `Instant` range, not against the 64-bit `Integer` range: an `Instant` holds far less than an `Integer`, and `checked` does not catch a shift past the end of it. The obligation reads the **result** type, so `Instant - Instant` keeps the whole 64-bit tick range — a `Duration` really does span it. The timeline travels with the encoded term, so an instant that reaches the operator through a `?:` — or through a callee whose body is an `if`, which inlines to the same conditional — is checked against the same range as a direct one.
- **A timeline FIELD carries the range too.** A field read is an uninterpreted projection rather than a quantified input, so its bound is asserted as a domain axiom beside the one that makes `.Length` non-negative.
- **A field of refined-alias type carries its `check` clauses the same way.** Every clause along the alias chain of the field's declared type is asserted against the projection, so a claim over `order.Total` with `Total: Money` and `type Money: Decimal check value >= 0.0` is not answered with a negative total. A `forall` binding of an alias type carries them already; the projection is the other place a value of the type enters a proof.
- **A record carries its type's checks the same way (#751).** No path builds a shape or an entity its checks refuse: the guard runs at every literal, every `with` and every host entry, and an extern's wrapper re-checks a record its host body returns. So a record parameter, a `forall` binding of a record type and a field that holds a record each carry their type's `check` clauses as domain facts, and a claim over `a.Limit - a.Balance` with `check Balance <= Limit` is not answered with `Account { Balance: 1, Limit: 0 }`. A check reads the record through its fields, so each fact is stated over the projections the check reads, and a record nested in a field carries its own checks to a depth of three. A check this tier does not read gives no fact and refuses nothing, and a record without checks carries none.

`at.in(zone)` refuses: a `Zone` carries a table of transition dates, and no term over an instant's ticks gives the civil label.

`a.plus(span)`, `a.plusClamping(span)` and `a.calendarDurationUntil(b)` refuse for the sibling reason: a `CalendarDuration` carries months, and a month is not a fixed number of days, so no linear term over the day count a label encodes as gives the shifted label. That refusal is the whole reason the model carries two duration types — the `Duration` row above reaches `Int` and discharges, and this one does not. `CalendarDuration` still compares by value: the name carries an uninterpreted sort, and `=` over two elements of one such sort says exactly what the emitted comparison does.

`==` encodes as the operand type's declared equality (§3.7.5): a shape field-wise, an entity by its identity projection `eq(a, b) ⇔ id(a) = id(b)`, and a union by case, `a == b` exactly when both are the same case and each payload field of that case is equal by its own declared equality (a type case by the value it holds). A position with no expandable declared equality — a collection, envelope, a union that holds itself, trait, bare type parameter, a type this module cannot see, or a name two visible modules declare differently — is refused rather than compared as an opaque sort element. A counter-example names a union input by its variant (`state = Candidate`), followed by what the variant carries where the model gives it: an inline case's payload fields (`reply = Text { Size: 4 }`), the fields of the shape or entity a type case holds (`a = Card { Number: 10 }`), or the value a type case over any other type holds (`a = Integer 2`). The structured witness the editor and `trulic compile` render holds the same, the case as a variant whose fields are those values, a held scalar under `value` as the JSON form writes it. A value the model gives no readable form for, such as a held union with a payload, whose values are elements of a sort the solver cannot show, is left out, and a case left with none is named alone (`a = Inner`). The value a type case holds carries what its declared type admits, as an inline case's payload field does: `Positive n` over `union Only(Positive)` binds a positive `n`, a field read off a held shape carries its own alias checks, and a held union's held value carries its type's in turn. A guarded chain's fallthrough witness shows a union input as a counter-example does (`delay = After { Seconds: 0 }`). A shape or entity input is shown by the fields the claim reads off it, nested records the same way (`w = Window { A: 0, B: 1 }`, `o = Outer { In: Window { B: 2 }, C: 0 }`), and its structured witness is a shape of those fields. The solver's own functions are not inputs and are not listed: a field projection (`Field_A`), which gives one value for no input when two inputs of one type are read, and a case constructor.

`<`, `<=`, `>` and `>=` encode as the solver's ordering, which this tier states over the whole-number and `Real` sorts alone. A legal scalar or temporal ordering over another sort, such as `String` or `LocalDateTime`, is **refused**, and the reason names that type. Two operands whose sorts do not meet are refused as a mismatch naming both types. An aggregate or container operand never reaches this tier, except an `Option` the language orders (§3.10): analysis reports TRULIC2126 before it creates an obligation, and the tier refuses an `Option` ordering.

The refusal says what the TIER can state, not which types the language orders. A `String` ordering is a legal program (§3.1.2) this tier cannot express. A `Boolean`, a `Uuid` and a `Bytes` carry no ordering in the language at all, and neither does a `CalendarDuration`: the language rejects such a program before any obligation exists. A `verify` ROW, with or without `forall`, states a comparison without writing one, so it is lowered to the comparison it states and answered by the same rule its `where` form is. A mismatched equality reports **TRULIC2116**. An ordering reports **TRULIC2117** over a governed scalar pair or **TRULIC2107** over a temporal one. Forall comparands use the scope rules in §6.9.1. The two spellings of one claim therefore get one answer, with one exception: a row's subject takes the type the DECLARATION gives it, while a `where` clause calls the function and reads the callee's return type, which is not the success type for an `extern` or a `rejects`-bearing function. Over one of those, a row is answered and its `where` twin is not.

The rules divide by who owns the answer. The language refuses an ordering over
an orderless scalar with TRULIC2117 or TRULIC2107. It refuses a relational
operator over an aggregate or container with TRULIC2126. The language grants
ordering to `String`, aliases over orderable scalars, temporal scalars such
as `LocalDateTime`, and an `Option` of an orderable payload (§3.10), although this
tier can still refuse to encode them. It refuses every `Option` ordering: a
typed operand has a sort with no order, and `ProofRefusalPredicate` refuses an
ordering with a `Some(…)` or `None` operand before the encoder runs. Shapes and
unions have an internal order for map keys and sort selectors, but source
relational operators do not expose it. Entities, traits, and containers have
no language order.

### 6.9.3 Four-state outcome

| State | Meaning | Default severity |
|---|---|---|
| `verified` | Each assertion has an input and Z3 proves the claim and defect-freedom (`proven`), or Z3 refused and every assertion had samples and held on all of them (`sampled(N)`) | — (`TRULIC3006` warns on a sampled claim) |
| `failed` | The prover or sampler supplied an admitted concrete counterexample, with numeric evidence validated under §4.8.8, or a sample falsified a claim Z3 proved (`TRULIC3024`, §6.9.7) | error |
| `unverified` | The claim has no certified answer: the solver returned `unknown` or timed out, Z3 cannot read the construct, an assertion lacks a witness, a helper rejected in the filter, a `verify` row's execution raised, Z3's counterexample held when run (`TRULIC3024`, §6.9.7), or no value can stand for it; operational allocation, cancellation or budget loss grants no proof or domain outcome | error |
| `refused` | Z3 declined — unsupported encoding or evidence (including an algebraic-only Rational model, a zone conversion or an opaque callee), an unexpandable equality position (§3.7.5), an ordering over a sort the tier cannot order (§6.9.2), or an undischarged defect-freedom side-condition — and the sampler could not answer either: it has no generator for a binding or it could not finish (a sample raised an exception naming no defect, or a fault occurred before any sample was drawn) | warning (`TRULIC3008`) |

For declared claims without result rows, the module rollup follows [ADR-0002](adr/0002-unified-verification-runtime.md#four-state-model).

Operational resource loss leaves the claim `unverified`.

The state is the four-state vocabulary every surface shares; the badge (§6.9) says which tier answered. Only a `refused` row from Z3 is answered by the sampler. The run checks a Z3 `failed` or `proven` row (§6.9.7), and a Z3 `unverified` row is final.

The project can change diagnostic severities in `trulic.json` except for locked errors (§6.9.7).

`trulic compile` defaults to one concurrent SMT worker per available processor.
Set `verify.maxParallelSmt` to a positive integer in `trulic.json` to override
the limit. The editor defaults to one fewer worker than the available processor count,
with a minimum of one and a maximum of eight.
[ADR-0004](adr/0004-live-verification-lsp-integration.md#worker-pool) explains why the editor reserves capacity for edits.

For eligible ground linear, boolean, exact-`Decimal`, and bounded uninterpreted-function queries, the verification runtime discharges in-process through a pure-C# internal SMT solver and falls back to Z3 child-process workers for all other queries, tracked unsat cores, optimization, and proof artifacts ([ADR-0047](adr/0047-internal-smt-solver-and-z3-cross-check.md)). Every internal `SAT` model is self-validated against the original assertions, and `TRULIC_SMT_SOLVER=cross-check` verifies internal solver verdicts directly against Z3 (run in unit tests on every PR and across the verification suite and dogfood gate in `main` CI). This fast path does not change the four-state verdicts, refusal boundary, or the runtime check in §6.9.7.

Set `verify.collectProofEvidence` to `true` in `trulic.json` to inspect a
verified proof's assumptions. After the primary solver returns unsatisfiable
and the defect-freedom checks pass, Trulic runs a separate tracked solve for
each assertion. This second solve cannot change the verdict. It reports an
informational **TRULIC3018** when the assumptions are contradictory or when an
encoded source assumption is absent from that assertion's returned core.
The verifier checks every assertion for reachability even with this option off (§6.9.7).

If the evidence solve returns `unknown`, the report says that evidence is
unavailable. It does not present the assumptions as clean. With collection
disabled, the result has no evidence report.

Evidence-enabled verification reuses the proof cache. A run with collection
disabled ignores cached evidence.

The report is per assertion. Absence from one core means that the remaining
formula already establishes that assertion; it does not mean the assumption is
unused by another assertion, caller, runtime check, or defect-freedom check.
The toolchain reports only assumptions that the encoder encoded. The result,
proof cache, LSP Problems panel, and generated Markdown
and JSON documentation carry the same evidence.

**A proof covers defects (ADR-0009).** A `proven` claim establishes the law and rules out [defects](#311-defects-vs-rejections-adr-0009) across its quantified domain.
A `sampled(N)` claim can also have state `verified`. It establishes only what held on the sampled inputs.

The proof tier discharges these defect-freedom side-conditions over ℤ for a
whole-number term and over ℝ for a `Decimal` one, assuming
the function's `check` preconditions and refined-alias constraints. The bound a
term is checked against is its own runtime range: an integer width, a timeline
host domain, or §3.1.4's `Decimal` value bound. Where Z3 finds an input that
breaks a side-condition — e.g. an unbounded arithmetic claim that overflows —
the run replays that input (§6.9.7). If the run meets the same defect there, the
claim is `failed` with Z3's input, and the message names the defect:
`arithmetic overflow is reachable — counter-example: n = 9223372036854775807`.
Where the run does not meet it at Z3's input, or Z3 cannot decide the
side-condition, Z3 refuses the claim with **`TRULIC3016`** and a hint to bound
the input (a `where` clause or a precondition), and the sampler answers it: a
reachable defect is a counter-example that keeps Z3's refusal beside it, and a
claim with samples that satisfy each assertion is `sampled(N)`, never `proven`. A third
bound needs no hint because the code already carries it: a term on the right of
`&&` is discharged under the left operand, and one on the right of `||` under its
negation, because both short-circuit (§6.9.2).
Bounding the claim is the trap made visible, not new friction. The hint names the range
the term left, so a timeline term reads `Instant`, not `Integer`.

**The written filter must return a Boolean.** A binding admits only values of its declared type.
That includes its alias checks, the checks of a record and those of its fields.
The verifier checks `where` on those inputs before it uses the filter to narrow the claim.
Only `false` excludes an input. A helper that rejects gives the filter no value.
The verifier withholds proof if it cannot rule out that path.
A counterexample or defect on another input still fails the claim.
Otherwise a reachable rejection leaves the claim `unverified` with **TRULIC3007**.

For example, the partial filter `where n * n >= 0` over `Integer` overflows at `4000000000`.
Use a guard such as `where n >= -1000 && n <= 1000 && n * n >= 0` if that is the intended domain.
The right operand of `&&` runs only when the left is true. The right operand of `||` runs only when the left is false.

A function's own `check` runs after the filter and the row arguments.
The proof of each check can use only earlier checks.
A rejection can exclude a row only after the payload evaluates safely.
A confirmed defect anywhere in the claim gives `failed` and **TRULIC3026**.
The diagnostic points to the filter when the defect occurs there.
See [ADR-0009](adr/0009-defects-throw-verified-means-defect-free.md).

### 6.9.4 Relationship to obligations

A `forall` block can supply outcome evidence under §6.6.1. It does not replace a public function's own successful row or a rejection demonstration: only the concrete row demonstrates the specified example or rejection.

The [JUnit and TRX reports](guide/getting-started/README.md#ci-reports) include build checks. These checks do not count as examples or proofs.

### 6.9.5 Checked proof artifacts

`trulic compile --report proofs=<DIR>` can preserve the canonical primary SMT
query, its Z3 proof log, and a check result for each proven claim. Only the
[manifest for this build](guide/tooling/README.md#checked-proof-artifacts) identifies
the current proofs. This opt-in artifact covers the claim query. It does not cover the separate defect-freedom
solve and does not strengthen the `Verified` verdict.
A query states the rule with each literal it reads, even a literal that a tag hides elsewhere, so keep the folder as private as the source.
[ADR-0035](adr/0035-opt-in-z3-proof-artifacts.md) defines the format and trust
boundary.

### 6.9.6 Claims about a transition

A `transitions` block (§3.6.1) may hold `verify … forall` blocks beside its `verify` blocks. The block in §3.6.1's guarded-arrow example states one: `verify "three attempts need a person" forall (reason, attempts) where attempts >= 3 { Fail(DeletionCandidate, reason, attempts) == NeedsManualDeletion }`.

- **One transition per block.** Every row of a block calls the same transition, with the state first and one argument for each parameter; a creation transition takes no state. A row that calls a second transition is a parse error at its name: move it to a block of its own. A row that calls no transition of the block is the error `TRULIC2002`, and a row that passes the wrong count is the error `TRULIC2128`, since a claim row is never emitted for the host compiler to refuse. Where the transition's name is overloaded, the block is about the overload its rows' arguments select, as a `verify` row's call is, with the same two errors. Rows that select two overloads leave the claim `refused`.
- **Bindings.** A binding that writes no type takes the type of the transition's parameter of its name; a binding named `state` takes the host's type, the union for a union's block and the record for a shape's or an entity's. Any other binding writes its type. A row may name a union's variants bare where a value of that union goes, as a `verify` row of the block does.
- **What is claimed.** A value assertion checks the result when the transition succeeds. The first arrow whose guard holds supplies the target. For a record the result includes the governed field and the arrow’s `with` updates. `unchanged` keeps the state. An `is { … }` row reads the record’s fields.
- **Rejections.** `never rejects` requires the transition to succeed. `rejects NotAllowed` checks a refusal. A named error checks the rejection from the selected arrow or the `otherwise` clause. A defect in a guard, a check or a rejection payload can still fail the claim.
- **Events.** A success assertion can add `emits [...]` (§7.3). Z3 compares the selected arrow’s list in order, including case identity and each payload field. The sampler checks a payload form outside the solver’s range or a command that a shape takes from its union. If the sampler cannot draw the inputs, the report gives the reason.
- **Inputs from the block's rows.** Before it draws, the sampler tries the arguments of each `verify` row of the block that calls the same transition (§6.10). A binding that the claim passes directly as a parameter takes the row's argument for that parameter, and a `state` binding takes the row's state. The claim keeps its other inputs, its filter and its expected result, and the row's expected result gives no verdict. A row with a named argument, or one that selects another overload, supplies no input. The row `Retry(Failed, 2, "x") == DeletionCandidate` supplies `attempts = 2` to `forall (attempts) { Retry(Failed, attempts, "x") == … }`, so a claim that expects `Failed` at 2 fails there. An input that the transition rejects supplies no sample for a value assertion. A rejection assertion checks that outcome.
- **Discharge and report.** The claim is answered as a function's is (§6.9.2), with the same badges, cache and evidence. It is reported under its host and its label (`forall_DeletionStatus_three_attempts_need_a_person`), and its label must be unique among the block's labels (`TRULIC2156`). A row compared with a payload-free state, `== Paid` or `is Paid`, is that state's recogniser over the result, also where another state of the union carries a payload: every value of a payload-free variant is that value (§3.7.5). If Z3 refuses a claim over a union `state`, the same rules for union inputs apply as for a function (§6.10).
- **States that hold a value.** An arrow may leave a state with a payload and name what it holds: `Hold(n) => Hold(n + 1)`, `Hold { Until: u } => Free when u < 3` or `Hold h => Free when h.Until < 3`. Its guard, checks, target, updates and events read the names off the state the row starts from. An arrow into such a state (`=> Hold(until)`, the record form `=> Checking { Rid: rid, Nights: n }`, or a value of a type case) builds the case. Z3 compares it field by field: a true claim is proven and a false one is `failed` with the counter-example.
- **What the tiers refuse.** A claim states no value for a capability. So a claim about a transition that reads one, itself or through a function it calls, is `refused` (**TRULIC3008**), and neither Z3 nor the sampler answers it. Other transitions of the same block are not affected. A `String` literal in a row is a value Z3 cannot state (ADR-0028), so a claim that writes one is `refused` with that reason when the sampler cannot draw its inputs either. Z3 also declines a transition a shape takes from the union it decorates (§3.6.1), because the shape's entry runs the union's guards and checks through the union's entry. The sampler answers that claim.

### 6.9.7 The run checks Z3's answer

Z3 answers a claim from its encoding, and the sampler answers it from the program, on the Core-IR evaluator ([ADR-0049](adr/0049-core-ir-evaluator.md)). Both implement the same semantics, and a defect in the encoder makes them differ. So every answer Z3 gives a claim is checked against a run (#1049), in `trulic compile` and in the editor, with no option to turn it off:

- **A failed claim's counterexample is run.** The sampler runs the claim on Z3's input. When the run fails too, the counterexample is confirmed. Z3 does not know the characters of a `String` or the items of a `List`. It names the value by a symbol, and gives its length where the claim reads it, so the run builds a value of that length. Where Z3 leaves a part of the input without a value, the run fills it with a value of its type. When no value can stand for the symbol, no input breaks the claim and it is `unverified`.
- **The run checks each assertion of a proof.** A sample counts only for the assertions it reaches. The verifier asks Z3 for an input to each assertion that has no sample.

When the run contradicts Z3, the run wins, because it executes the program and Z3 does not:

| Z3 says | The run says | Result |
|---|---|---|
| `failed` | the counterexample holds | `unverified`, reason `ToolchainDisagreement` |
| `proven` | a case fails | `failed`, with the case as the counterexample |

Both report **TRULIC3024**, an error that `trulic.json` cannot lower. The program is not at fault, the toolchain is: report the claim with the message. A `proven` badge that a run contradicts must not ship.

When a sample reaches only some assertions, the run lists the counts and names the assertions it replays.
The combined result has no single case count.
The query includes the binding types and their refinements, the filter and that assertion's own preconditions and rejection paths.
An input establishes reachability only. The proof must still establish the assertion for every input in its domain.

- **An input exists.** The run checks that assertion on the input. If the model omits a field, the run can try a concrete value and check it against the same constraints. A contradiction on a complete input gives **TRULIC3024**.
- **No input exists.** The claim is `unverified`. **TRULIC3025** identifies the assertion. Check its arguments, the filter and the checks on the function.
- **The solver cannot answer.** Without a witness the claim is `unverified`. An abstract value alone cannot establish reachability. An algebraic Real value supplies no Rational input (§4.8.8).

Neither a severity override nor `verify.failOn` can turn **TRULIC3025** or **TRULIC3026** into a successful build.
An unverified claim supplies no proof, outcome credit or evidence against a mutation.

A domain query or crosscheck stopped by operational resources leaves the claim `unverified`, grants no outcome credit, and is not cached. It does not establish an empty domain. A resource stop while the run judges Z3's input counts the same way, and the claim keeps no witness. When the outcome query that credits a proven claim (§6.6) stops after the proof and its cross-check finished, the claim stays `proven` with reason `OperationalResourceFailure`: it credits no outcome and is not cached, so a later run asks again. A default `trulic compile` run prints the claim with that message.

When the encoding guarantees a representable input but the run cannot replay it, the CLI prints `not cross-checked:` and the reason.
The summary counts confirmed, disputed, unchecked and empty domains separately.
The result records `CrossCheck` and the site of a confirmed filter defect (verification result schema 0.17).

### 6.9.8 Laws (`assert`)

A row compares one call with one value. A claim that does arithmetic on the
result, or relates several calls, is a law:

```trulic emit
module Docs.Verify.Max

pure Max(a: Integer, b: Integer): Integer
{
  return a >= b ? a : b

  verify "rows" {
    (a: 2, b: 5) == 5
    (a: 5, b: 2) == 5
  }
  verify "an upper bound of both" forall (a, b) {
    assert it(a, b) >= a && it(a, b) >= b
  }
  verify "one of its inputs" forall (a, b) {
    assert it(a, b) == a || it(a, b) == b
  }
}
```

An input on which an `it(…)` call rejects says nothing, as in a predicate
(§6.3.1); Z3, the sampler and the cross-check answer a law as they answer a
row. A law reads its bindings and calls the function through `it`, so the
function's checks do not narrow its domain the way a row's own call does:
write a `where` clause for that.

`assert` is a row form only in a function's `verify … forall` block. In a
`verify` block without `forall` it is a parse error, since an example states
one input; and a transition claim calls its command by name (§6.9.6), so
`assert` there is a parse error too. A law must apply the function itself,
with `it(…)` or by its name (`Max(a, b)`): a law that does not
is **`TRULIC2216`**. The rule reads the law as written, so a helper that
applies the function does not count; write the helper's condition in the
law. The docs
show a law as `law` and its condition, and redact the condition like a
predicate.

## 6.10 Sampling When Z3 Refuses

When Z3 refuses a `verify … forall` claim, the sampler tries the same claim on concrete inputs.
For example, the [verification guide](guide/language/verification.md#which-inputs-can-a-sample-cover) checks whether an optional limit stays the same.
A refusal from both tiers gives no verdict (**TRULIC3008**).

**Input order.** The default budget is 200 attempts. Before the usual boundary sweep and random draws, the sampler tries two sources.

- It tries up to 50 assignments from the function's own examples. Each binding must directly fill a parameter of the same type.
  The sampler reads the example inputs by parameter. It evaluates the claim with its own capabilities, filter and checks.
  A claim about a transition takes its examples from the rows of its block that call the same transition (§6.9.6).
- It tries up to 50 values per binding from comparisons between that binding and a signed numeric literal in the claim.
  It includes the literal and the adjacent representable values for `Integer` and `Decimal`. A `Rational` has no nearest neighbor.
  For several bindings the sampler cycles through the lists together. It does not try every combination.

A boundary or random draw of a constrained number is one that the number's own checks admit, where the sampler finds such a value.

**Evidence.** Each assertion counts only the assignments on which it ran. The assertions can accept different assignments.
A held claim reports `sampled(N)`, where `N` is the smallest count.
If an assertion has no sample, the run lists the counts in source order and reports `unverified` (§6.9.2).
A counterexample or defect takes priority. [ADR-0065](adr/0065-evidence-for-each-sampled-assertion.md) explains the rule.

The sampler draws within each binding's domain. It draws the **full runtime width** of each type, so a sampled input that triggers a defect (§3.11) renders the claim **Failed** with the defect named as the counter-example — a sampled claim is defect-checked exactly as a proven one is. An explicit conversion of a Rational result to `Decimal` outside §3.1.4's range is one such counter-example.

The sampler evaluates `is { … }` rows, with Boolean predicate items and named field expectations. The predicates read the returned value's members and the `forall` bindings under the row's normal scope (§6.3.1). Each `it(args)` call evaluates its own arguments and checks. `PropertyVerificationIntegrationTests` checks the same predicate path for proof cross-checks, witness replay, and fallback sampling.

**A sample never ends the run.** The sampler classifies every exception a sample raises while evaluating the CLAIM, and the closed defect set is the whole of its vocabulary. A defect is a counter-example, so the row is `failed` with the defect named. Anything else is a limit of the sampler rather than a verdict about the claim: the sampler answers nothing, Z3's refusal stands, and the row is `refused` with **TRULIC3008**, a warning. Its message carries Z3's refusal, then the exception's type, its message and the drawn assignment.

**Options and closed unions.** For an `Option<T>` binding, the first two draws after the examples and comparisons try `None` and `Some` in that order.
For a union binding, the sampler tries each case in turn while the budget lasts. This includes the built-in unions `DayOfWeek` and `Locale`.
It uses the seed to choose later cases and cases inside another value.
A payload can hold a type case's value or the fields of a named case. A generic case uses its actual type arguments.
The sampler must have a generator for every payload before it can try even the examples.
One unsupported payload, such as a raw `String`, rules out the whole binding (**TRULIC3008**).
Records, options and unions with payloads share a limit of three nested levels. A union with no payload, such as `DayOfWeek`, adds no level.
At the limit the sampler omits cases that require a direct child of the same type.
It ends a recursive list with `[]` and an optional chain with `None`.
This limit applies to generated samples. Examples can supply deeper trees.

**A record is drawn field by field, and kept only when its checks pass (#751).** No path builds a shape or an entity its checks refuse (§3.3), so a binding of a record type draws each field from its own type's generator — a refined alias's checks filtering it as for a binding — and keeps the record only when each of the record's checks holds. The same rules apply to nested fields. A `List` field holds up to three items. At the depth limit, the sampler draws an empty list of records. It still checks that it can draw the element type. This lets a record hold a list of itself. A generic record is drawn at its arguments, so `Box<Integer>`'s `Item: T` draws an `Integer`. A field is drawn at the type its record's declaration writes, read in that record's module: an imported `Account`'s `Amount: Signed` is drawn within its own module's `Signed`, not an alias of the claim's module that shares the name, and a check of an imported record that calls a function runs the function of the record's module, not the claim's module's function of that name. A field whose type the sampler has no generator for (a raw `String` or a `Map`) refuses the binding, with the field and its type named (**TRULIC3008**). The numbers a record's checks name are boundaries of its numeric fields, as an alias's are of its value. A check across fields is FILTERED, not solved: each binding gets 256 draws per case, nested records and items included, and a case whose budget ran out before a draw passed is left out and COUNTED on the row (`N sample(s) left out — no input drawn within the budget passed its checks`), so the row never reads as a clean run; a completed sample that misses an assertion follows §6.9.2. The sampler builds a record from a literal (a field left out takes its default) and from a `with`, as the emitted program does, and compares two records by their declared equality (§3.7.5). A literal or a `with` runs the record's checks where it stands, as a landing does: a failing check the function's `rejects` clause carries rejects the sample, and any other throws on the host, so it is a counter-example. A row's `is { … }` runs outside every function, so there a failing check rejects the sample for that row.

**The sampler checks the filter before the assertions.** A draw outside a binding's type supplies no input.
After admission, the filter follows §6.9.3. A defect fails the claim even when no assertion has run yet.

A sampled claim is **never** labelled `proven`. The state stays `verified` for unified reporting, but its badge is `sampled(N)`, its message keeps the "sampled N cases" framing, and `TRULIC3006` still warns, so the epistemic difference from a proven claim stays visible.

Generators cover `Integer`, `Decimal`, `Rational` and `Boolean`, plus constrained aliases. Rational fixed samples include signed thirds, signed 1/1000003, zero and a large whole value; random numerators range from -1024 to 1024 and denominators from 1 to 1000003. Decimal random samples use coefficients from -1024 to 1024 and scales from 0 to 28. These are finite sampling distributions, not mathematical bounds or exhaustive evidence. Exact Rational witnesses serialize as fraction text and suggested rows use exact division expressions; replay preserves skips, exclusions and resource losses. A raw `String` binding is refused (`TRULIC3008`): when Z3 refuses a claim over one, the claim is `refused`. A string claim needs a recognised predicate on a constrained alias to be sampled. [Exploration](#input-values) draws texts, so it can still find an input that breaks a refused claim.

### 6.10.1 Explore extra inputs

`trulic compile` checks extra inputs for pure rules, contextual rules and [transition histories](#6105-explore-transition-histories) in each project.
The search uses each rule’s declared domain, including private rules. A check in a caller does not restrict a helper’s inputs.
It treats each capability of a contextual rule as one more input.
The summary gives the input count, seed, engines, failures and any gaps.
A gap counts a question without a confirmed failure where the search was incomplete, unavailable or checked no input.
This includes calls that exceed the [numeric budget](#488-smt-evidence-and-operational-limits).
Each project has its own summary. Below it, the build names up to three rules that nothing checked, each with the reason:

```
Exploration: 1000/1000 inputs, seed 42, engines evaluator, 0 failures. 2 gap(s).
  Shop.Order: no initial entry
  Shop.Send: the rule emits events
```

Use `--explore` to see each result or `-v` to see the plan as well. The build always shows confirmed failures.
Use `--no-explore` to skip this search for one build, even if the project specifies a rule.
You cannot combine it with `--explore` or any `--explore-*` option. Verification and mutation analysis still run.
Run an ordinary build before you commit the generated guide so it includes exploration results.
Command options override individual fields of `verify.explore` in `trulic.json` for this build.
A member's `verify` object replaces the workspace object.
The workspace reports when this removes its rule selection.
If you request exploration in another member, the command explains why it skips the inherited rule.
Use `--explore-rule` to select a rule in that member.

| Command option | Field in `verify.explore` | Default and limits |
| --- | --- | --- |
| `--explore-rule` | `rule` | All rules and transition owners in the project. Give one full name such as `Examples.MutationStrengthened.ParcelFee` to select its owner. |
| `--explore-budget` | `budget` | 1,000 candidate inputs per project, from 1 to 100,000 |
| `--explore-seed` | `seed` | 42, from 0 to 2,147,483,647 |
| `--explore-engines` | `engines` | The default is `evaluator`. Use `both` to compare generated C# with the evaluator. |
| `--explore-claims` | `claims` | `on` or `off`. Use a Boolean in JSON. The default is `true`. |

An unknown selector or invalid option fails the build.
The [project budget](adr/0098-exploration-budget.md) covers histories, rules and unproved assertions.
After the share for histories, the search divides the rest among the rules and their assertions.
Each supported question gets up to seven turns before the search gives extra turns to open questions.
If the budget cannot cover one turn each, the seed selects where the first turn starts.
A complete comparison releases its unused share. An unsupported input type costs no turns.
The search also reserves no turns for rules that emit events or assertions that need host code.

Use `-v` to see the allocation, the number of independent inputs and the strongest signal for each question.
A disagreement in a prior check or a surviving variant gets four turns per round.
A solver gap or a missed outcome gets three.
A rule over a type with a multi-step history or a change since the mutation baseline gets two.
Other questions get one. A mutation result can guide the plan only when the edit catalog,
transitive logic hash and verification rows match. A build checks the inputs again even if earlier builds checked them.

The same seed repeats the search for the same project, baseline and toolchain.
An edit in another module can reduce a rule’s share. [Replay a failure](#6102-replay-a-failure) to check that input again.
The search uses the baseline at the start of the build.
If `--update-baseline` changes it, run `trulic compile` again before you commit the guide.
The second build records the allocation for the new baseline.

The search first reserves one tenth of each allocation, rounded down, with at least one draw for a positive allocation.
It draws each parameter independently without examples, solver hints or targets from the rule.
The number of distinct draws can be lower if a draw repeats an input.
The guided search uses the rest of the allocation.
It tries examples, complete proof witnesses and inputs from calls inside verified rows.
A witness can supply a call when the assertion maps each parameter to a binder.
The search tries the inputs that the build found for missed outcomes before it uses traces.
It skips protected callers and calls with protected arguments.
At most one tenth of the allocation, rounded down with a minimum of one, can come from distinct trace inputs.
It checks each input in the current domain before it asks the solver for paths that remain open.
This order can change the case number of a failure. Replay refuses cases from an earlier generator version.
Each question counts a distinct input once, even when a check or filter excludes it.
A proof control can use inputs from the rule without a separate search.
Ordinary examples, proof checks and fresh confirmation retain their own limits.

#### Input values

The search builds each input from its type.

| Type | Drawn values |
| --- | --- |
| `Integer` | Small numbers, numbers across the 64-bit range and numbers between limits |
| `Decimal`, `Rational` | Numbers with up to two decimals between limits, and fractions with many decimals |
| `String` | Texts that the rule or its types write, and random texts of up to 12 characters |
| `Instant`, `Date`, `LocalDateTime` | Half lie within 400 days of 1 January 2026. The rest lie within 70 years. |
| `Time`, `Duration`, `CalendarDuration`, `Uuid`, `Bytes` | Common values and random values |
| `Zone` | UTC, fixed offsets and two named zones |
| `Boolean`, `DayOfWeek`, `Locale`, enums and cases without a payload | Every value |
| `Option`, `List`, `Map` | Values of the item types, with up to three items |
| Shapes, entities, errors and unions | Values of each field, up to three levels deep |

Limits come from the checks of the types and from comparisons in the claim filter. They can be literals or unprotected constants.
Without two limits, the search draws `Decimal` and `Rational` values up to one million.
The guided search also tries the values on each side of a literal that the rule compares with an input.

A value must pass the checks of its own type. The search tries again when a check rejects a draw.
For a constrained `String`, it starts from the texts and lengths in its checks and rows, and then changes a few characters.
For any other constrained scalar, it adds the literals and constants in the checks. If all of these fail, it tries the values in the rows of the type and of the rule.
A scalar type leaves a gap if the search finds no value that passes its checks. Add a row to the rule to give the search a value.
When checks relate several fields, the search starts from the records in the rows of the rule and changes one or two fields at a time.
It uses each attached [`example`](#8-attached-examples) in the same way. Write one if no row of the rule holds the shape or entity.
If the module or its imports use a redacting tag ([§9.6](#96-generated-documentation-governance-406)), a search that shows its inputs does not start from a row or an example.
It still tries the unprotected arguments that a rule passes on while its row runs.
An `Integer` with a lower and an upper limit in its checks is finite. The search visits every value if the budget allows it.

A contextual rule reads `Moment` as an `Instant` and `CauseId` as a `Uuid`. The search uses only the default `Collation`.
The search cannot generate a value from a trait alone. The rule then leaves a gap that names the type.

Read each line separately. `Exhausted` means the search visited the full finite population.
`Empty` means the full traversal admitted no input.
`Budget` gives bounded evidence only. `Incomplete` and `Unavailable` leave gaps.
A permitted rejection can satisfy an assertion that expects it. A different assertion can exclude the same input.

The build fails if fresh execution confirms a defect or a violated assertion.
A confirmed disagreement between engines or a contradiction of a proof fails as a toolchain error.
These failures also appear in JUnit and TRX. They block a new mutation baseline for that project even with `verify.failOn` set to `[]`.
A gap alone does not fail the build. Protected evidence omits the seed and case position.
See [ADR-0102](adr/0102-default-exploration.md) for the limits of this evidence.

#### Read the guide

The front page starts with **Weakest evidence**. It names the rules that the build checked least, with one next step for each:

1. **Nothing checked it.** The search checked no input, or a claim has no answer and its search checked no input.
2. **A change survives.** Every example and claim accepts a [deliberate change](#612-mutation-analysis) to the rule.
3. **The search stopped at its budget.** It checked some inputs, and the rule has no proof. The rules with the fewest inputs come first.

Each rule has one row, with the first cause that applies. A proof or a full search removes the third cause.
The list leaves out a search that a larger budget cannot extend, such as a history that reached its depth.
The build already reports a confirmed failure, so a rule with one is on the list only for a surviving change.
The page shows ten rules. In `docs.json`, `weakEvidence` lists them all. It counts [protected rules](#96-generated-documentation-governance-406) without their names.
A short list does not show that a rule is right. The list covers only what this build checked. See [ADR-0108](adr/0108-weakest-evidence-first.md).

On a module page, read the guarantees and the build verdict first. **Verification work** shows the result for each rule and each assertion that exploration selected.
The rule uses its argument domain. Each assertion uses its own bindings and filter.
Population counts the possible tuples before the checks and the filter apply. An `Integer` counts the values between its limits.
A full comparison covers only the admitted inputs for that question.
A proof control checks prior inputs and spends no additional budget.

Each search counts distinct inputs. An example can also be an independent draw or an enumerated input.
Checked, excluded and lost inputs plus defects in the filter account for the full input count.
The evaluator and emitted code each count their own calls. Agreement, a shared defect and disagreement are separate results.
These counts exclude fresh confirmation, failure reduction and draft comparisons.
A failure can show its original input. The guide applies the same disclosure rules as replay. The guide and diagnostics withhold a failed sample’s position when it could identify a protected input.

The module's `work` in `docs.json` holds the claim checks, searches and totals. The system totals count only modules with recorded work.
The guide withholds the details for protected implementations but counts their searches, failures and unresolved questions.
No entry means no current result. The guide omits stale evidence.

### 6.10.2 Replay a failure

For each confirmed exploration failure, the build prints a command of the form
`trulic compile replay <file>`. Run it from the same directory.
The project keeps the original case in `.trulic/replays/`. A workspace uses the member's directory.
The file contains the rule or assertion, input source, typed values, observation, generator version, seed and case number.
It also identifies the source revision, configuration, toolchain and runtime.
A protected failure produces no file. If any search in the project protects its evidence, all files omit the shared seed.
The build reports when it cannot save a case or the file exceeds 1 MiB.

Replay checks the original input first. It bypasses observation reuse and repeats the checks of admission.
It then tries up to 128 smaller inputs. It can remove list elements, simplify a field or case and reduce numbers, dates and text.
It keeps a change only if the original question still fails in the same way.
For example, an overflow at another operation or a different rejection cannot replace the original failure.
The best input can still have a smaller reproduction. Replay leaves the source, build evidence and original case unchanged.

| Result | Exit | Meaning |
| --- | ---: | --- |
| Confirmed | 0 | A fresh run reproduced the failure. The original build still fails. |
| Stale | 1 | The source, a dependency, the verification settings or the execution environment changed. Repeat the search. |
| Incomplete | 1 | The file or the project could not supply a complete check. |
| Irreproducible | 1 | The original input no longer shows the recorded failure. |

[Compact text and JSON](guide/getting-started/README.md#repeat-a-failure) call a confirmed failure `reproduced`.
See [ADR-0099](adr/0099-replay-original-input.md) for the choice of evidence.

### 6.10.3 Choose an example

After mutation analysis, an exploration can suggest up to three examples per project.
Each `Draft` line shows how many additional surviving variants and missed outcomes the input could address.
It also shows how many of those gaps an earlier draft already addresses.
The last line counts gaps in scope for which the build offers no draft.

For example, the [parcel fee](../examples/MutationUnderConstrained.trulic) has a surviving change from `>` to `>=`.
Explore that rule to see the draft `(20) == ___`. Decide the expected fee from the business rule.
Add the completed row to the rule and compile again. The build applies the usual independence checks.
A draft gives no credit and cannot make a build pass.

The build replays inputs from the selected rules in the evaluator.
Each replay counts the missed outcomes the call reaches, including those in helpers.
A change inside a helper counts only if it changes the result the caller exposes.
This includes helpers that a record or alias check calls inside the rule.
A check that runs only to prepare an input earns no outcome for that row.
The build skips dead outcomes, equivalent variants and inputs it cannot disclose or express.
An incomplete comparison leaves the outcomes and other confirmed differences intact.

The project can also compare up to one surviving function edit per unit of the project budget.
Rules with such edits share the comparisons equally. Unused comparisons pass to later rules.
The build first tries distinct inputs from mutation comparisons on the selected rule.
When exploration runs, the build can keep a complete, public input with the survivor in the editor’s local results.
The draft can use a public input even when Trulic has no literal for the result.
A repeat build can use that input only when the mutation evidence is current and the hint still permits disclosure.
It checks both calls again. The build never reads a value from the text of a hint.
It tries other new guided inputs before random draws and existing rows.
It reserves enough comparisons for all applicable edits or counts only the outcomes the input reaches.
A finite population limits distinct inputs. It does not limit how many edits the build can compare.
These replays generate no new inputs.

The next draft covers the most gaps left open. Each gap counts once.
Ties favour the shorter row, then the rule name and row in ordinal order.
See [ADR-0100](adr/0100-example-suggestions.md) for the limits of this choice.

### 6.10.4 Exploration in the editor

Hover over the rule name after a build with exploration.
The hover lists confirmed failures first. It names each claim by line and assertion number.
It shows the checks that remain open and any differences between the evaluator and emitted code.
A protected check shows only its status and the kind of failure.

Each draft lists the variants and outcomes it could address. Shared gaps refer to an earlier draft in the same project.
Use **Add draft** in the rule to insert the input. Supply the expected result yourself and compile again.
The editor offers only drafts that the build replayed. It never applies an edit on its own.

The build stores this report in `.trulic/exploration.json` in the project directory.
The next build clears it. A change to the project sources, imported sources, verification settings, toolchain or runtime invalidates the report.
The editor waits for analysis to catch up with unsaved edits.

If the project sets `verify.explore`, the editor can sample pure rules in the edited file after 500 ms of idle time.
It uses the selected rule and seed, with at most eight inputs per rule and 24 per batch, within the configured budget.
A newer edit cancels the work. **Local evaluator** marks these observations.
Confirm a possible defect with a build. Only the build can use the solver or emitted code for exploration.

### 6.10.5 Explore transition histories

Select the owner of the transitions. For example, run this command on the [Orders example](../examples/Orders.trulic).

```sh
trulic compile --explore-rule Commerce.Orders.Order --explore-budget 50
```

Each history costs one input. Each owner gets up to 128 inputs from its share of the project budget.
Each history starts at a declared initial value, a creation command or a record example with the initial status.
The search tries up to four commands or facts. It favours commands with surviving variants, missed outcomes or guards.
It tries values near guard limits, including fields of the current record.
For example, the search can try one cent below the total, retry at the total, repeat the payment and ship.

Each engine starts again at the entry. A rejection leaves the previous state available for the next step.
With both engines, the search compares every field, the rejection, the events and the decisions at each step.
With claims on, the evaluator checks applicable transition assertions with the state and arguments of that call.
The guide gives the depth, step count, rejections, assertion checks, unsupported operations and gaps.
The step count includes repeated prefixes. This sample cannot prove that a state is unreachable.
The build skips it for a machine that the [search for states](#states-that-can-occur) covered, unless you compare engines or the block has a claim.

The sample skips a machine with capabilities, and commands with overloads or unsupported argument types.
It applies facts to existing instances only. It checks the events they emit but does not deliver those events to other instances.
It reports a gap when it cannot bind a claim to the call.
A public history from a named example can supply a draft. Replace each blank with the expected result or rejection.
The draft earns no credit. If the module or its imports use a redacting tag, the search withholds histories and drafts.
[Replay](#6102-replay-a-failure) tries shorter histories and simpler arguments from the same entry.
See [ADR-0101](adr/0101-transition-histories.md) for the limits of this check.

#### States that can occur

The arrows show which routes the source declares. A guard, a check or an update can close such a route.
On every build with exploration, Trulic takes each command and fact from each legal start and follows the states that result, the shortest histories first.
It compares every field, so two locked doors with different approvals are two states. A cycle ends when it returns to a state that the search visited.

A legal start is the record in `init { … }`, the state that `init` names in a union, or a creation command.
With `init Draft` on a field, every record in `Draft` that passes its checks is a start. An example is not necessary.

| The guide says | What Trulic established |
|---|---|
| After 3 steps: `ApproveFirst → ApproveSecond → Unlock` | This is a shortest history to the state among those that the search took. The build repeated it from the start. |
| Cannot occur | Trulic took every history. None enters the state. `TRULIC3028` names the arrows that seem to. |
| Not reached | The search did not enter the state, and it did not take every history. The state is open. |

The line above the table says how far the search went.

- **Every history.** Each input is a `Boolean`, an enum, a union, an `Option` or a record of these, or a value that no rule reads.
  Trulic lists the values of a small constrained type, such as an `Integer` from 0 to 6, when a rule reads one.
  A value that the rules only store, such as a note, counts as one value. The guide names each such input.
  A record check that reads the value is a rule too.
- **Every history of up to N steps.** The search stopped at its limit of 20,000 steps for each machine. A counter without a maximum always reaches it.
  Large steps, inputs or states end the search earlier. An example is a list that takes one more item on each step.
- **Some histories.** A rule reads an input with too many values, such as an amount or a time. The guide names it.
  The search also skips overloaded commands and a fact that creates its recipient. It can reach its limit before it takes each first step.
- **No search.** The machine declares no `init`, Trulic cannot build its start state, a record extends the machine of its union, or the exploration budget is spent. A build without exploration has no table.

Trulic makes no search when the whole record is the state (`transitions { … }` in a shape), because such a state has no name.
If the module or its imports use a redacting tag, the guide gives only the answers. The length of a history could tell a protected limit, so the verification work counts the machine as one protected question.

`TRULIC3028` is a warning. [`trulic.json`](guide/configuration.md) can make it an error or turn it off.
`never ever` keeps its meaning: it bans a route of arrows, even when a check closes that route.
`Final states` also reads the arrows alone. A record that `DomainRestorer` loads can have a state that no history enters.
See [ADR-0132](adr/0132-search-every-state-of-a-machine.md) for the reasons.

### 6.10.6 Compare two rules

Run [`trulic compare rules LEFT RIGHT`](guide/tooling/README.md#compare-two-rules) with two module-qualified pure functions from one project.
The command reads the current source. It needs no previous build and makes no change to the guide or the review record.

Parameter names and declared types must match, in any order. The return types must match.
Each rule can have its own checks and rejections. An input must pass the checks of its types.
The comparison reads every result field, including fields outside an entity’s identity, and the full rejection kind and payload.
For a trait result, the concrete record type also matters. Two modules can each declare a different `Bill`.

[Exploration](#6101-explore-extra-inputs) proposes examples, boundaries and other inputs from each rule with the project's seed and budget per rule.
The command counts a common input once. It repeats a difference on both rules before it tries smaller inputs.
A smaller input must preserve both answers. The report gives no guarantee that this input is the smallest.

| Exit | What the comparison established |
|---|---|
| 0 | Both rules agreed on the stated number of distinct inputs. This cannot prove equivalence. |
| 1 | Both rules repeated different answers on the same input. A reviewer decides which answer the policy requires. |
| 2 | The comparison was invalid or incomplete. Examples include incompatible inputs, protected evidence, a call to host code, events or an evaluation failure. |

A run that stops at the draw limit reports how many distinct inputs agreed.
If a rule raises an arithmetic fault, the report names the rule and the fault.
A fault in an input type’s check can stop the search with `input evaluation failed`.
Even the same fault in both rules cannot establish agreement.

See [ADR-0128](adr/0128-compare-two-rules.md) for the assumptions.

### 6.10.7 Compare two revisions

[`trulic compare revisions BASELINE CANDIDATE RULE [--json]`](guide/tooling/README.md#compare-two-revisions) reads two directories with a `trulic.json` each.
Select the same qualified pure function or transition in both. The command needs no Git history and writes no review, approval or guide.

The [rules for shared inputs](#6106-compare-two-rules) also apply across revisions.
Each complete input must pass both sets of type checks. A rule’s own checks can reject the call.
The comparison includes the initial state of a transition and all fields of the result or rejection.
It skips an input that it cannot safely reconstruct. It withholds protected comparisons. If a tag protects different places in the two projects, the command declines the comparison.
This limit also applies to unrelated declarations because an old example or report can name a value that the other project protects.

The command tries concrete examples from both sources, including approved examples. It keeps all origins and expectations for each distinct input.
A removed example can still supply an input from the other revision. Approval text alone cannot supply an executable input.

- For each pure function, take boundaries and enumerated inputs from up to 128 exploration trials or the project budget, whichever is smaller.
- For a transition, use examples from either project to reach comparisons in the transition itself.
  Try a numeric parameter against a literal, constant, field or another parameter. Skip computed operands and comparisons inside helpers.
  Try the threshold and one step below and above it. The step is 1 for an Integer and 0.01 for a Decimal or Rational.
  Generic owners, creation, delegation, capabilities and events are outside this comparison.

A confirmed difference gives exit 1 even if other inputs could not run.
Otherwise, invalid input, skipped cases, incomplete search or zero completed replays give exit 2.
Exit 0 means the tested inputs agreed. Agreement cannot establish equivalence.

JSON version 1 includes both source digests, signatures, direct Trulic callers, review and approval records, structural changes and wording changes.
`replay.cases` holds the completed comparisons. `changed` counts the differences among them. `skipped` lists gaps and `limits` describes the search.
An invalid request returns `version` and `error`.
`projectEvidence` lists findings from [evidence comparison](guide/tooling/README.md#compare-the-evidence-of-two-builds).
It is null when either build report is absent, stale or unusable.
Only replay sets the exit code. See [ADR-0131](adr/0131-replay-across-revisions.md).

### 6.10.8 Discover limits

`trulic compile` looks for limits that a rule keeps and that no claim states.
A **discovered limit** describes the current code. The author does not require it, so an edit can move it and the build still passes.
[Find limits that no claim states](guide/tooling/README.md#find-limits-that-no-claim-states) shows how to turn one into a requirement.

The search takes each pure rule in the project's own modules that has an input, returns a number and gives a number or a named constant as a result.
It asks whether every result is at most the largest of those numbers, and at least the smallest.
A claim without a filter states a limit when it compares the result with a number for every input, as in `(kg) <= 9`, `assert Fee(kg) <= 9` or `(kg) is { value <= 9 }`.
A claim states no limit for the whole rule if another call in it rejects some of the inputs.
The search skips a limit that a claim states, and it leaves out a limit that the result type alone gives.
It does not search an external module, a rule that emits events or a rule that reaches host code.

A limit needs two answers. The solver proves it for every input that the rule accepts.
The evaluator then runs the rule on [sampled inputs](#610-sampling-when-z3-refuses), or on one input from the solver if it cannot sample the types.
A limit without both answers is not confirmed, and the build does not show it.
The solver cannot read [some calls and types](#692-discharge), such as a function from another module, so a rule that uses them gets no limit.
If the answers disagree, the build reports a possible fault in Trulic.
A confirmed limit can be one that no input reaches.

A discovered limit has no effect on the build verdict, the outcomes, the mutation results or the claims.
The build prints a count, and `-v` lists each limit. The guide shows them below the rule, and `docs.json` gives them as `discoveredLimits`.
`--compact` and `--json` leave them out. If a [redacting tag](#redaction) protects a rule or a value that it uses, the build searches no limits for that rule.

Each project has a limit of 1,000 candidates. Each module gets its first candidate before any module gets a second. The build says when it stops at the limit.
A candidate gets a tenth of the solver steps of a claim. An answer that needs more stays unconfirmed.
The build saves the answers under `.trulic/`. It checks a rule again after an edit to the rule or its example inputs, or to a rule, type or constant that it uses.
Another step limit or another solver also repeats the checks. A new label or comment does not.

Use `--no-discover` to skip the search for one build. Set `"discover": false` under `verify` in `trulic.json` to skip it for the project.
The guide of such a build shows no limits, so run an ordinary build before you commit the guide.

**The wider search.** Run `trulic discover` for the project or `trulic discover Postage.Fee` for one rule.
It reads the current source and changes no file. It also compares each result with zero and with each input of the same numeric type.
Each candidate gets the full solver steps. The command lists what it confirmed, what it disproved with an input, and what it could not decide.
A search of the project gives the number of protected rules and does not name them. A search for one protected rule says that a tag protects it.
If an input holds a value that a redacting tag protects, the command prints `[redacted]` instead of the input.

| Exit | What the search did |
|---|---|
| 0 | It finished. It can still leave a candidate undecided. |
| 2 | It could not start, or it stopped at 10,000 candidates in a project. Examples are a source error and a rule that it cannot search. |

[ADR-0133](adr/0133-discovered-limits.md) explains why a discovered limit is no requirement.

### 6.10.9 Check a change

Both commands read two source directories and the same qualified pure function.
The [input and disclosure rules for replay](#6107-compare-two-revisions) apply.
Each command uses the current toolchain. Neither needs saved build reports, Git history or prior approval.
Reviewers must establish that the same names still have the same business meaning.

**[Check a policy](guide/tooling/README.md#check-a-policy-change).**
`trulic compare policy BASELINE CANDIDATE RULE --policy PROJECT [--json]` reads a separate Trulic project.
It must share no source files with either revision, even through a link. Give each function below a unique name in that project.
Use the same named inputs and declared types as the rule. All three functions must be pure.

| First applicable condition | What the candidate must do |
|---|---|
| `Required` returns true | Return the value of `Expected`, whose result type matches the rule. The baseline may already give that value. |
| `Required` returns false and the optional `Permitted` returns true | Return any value if the baseline returns a value. Reproduce any baseline rejection in full. |
| Otherwise | Reproduce the full baseline result or rejection. |

The predicates return Boolean. A policy call that rejects or cannot run leaves that input unresolved.
The check tries examples and up to 128 exploration trials per revision and predicate, subject to each project's lower budget.
It tries each distinct input on both revisions. Only exhaustive finite searches can establish success.
At least one common input must reach the required case. If present, permission must apply to a common input outside that case.

**[Recheck limits](guide/tooling/README.md#recheck-a-discovered-limit).**
`trulic compare limits BASELINE CANDIDATE RULE [--json]` runs the [wider search](#6108-discover-limits) afresh on the baseline.
It checks each confirmed bound on the candidate with the same solver settings, original number or named input, and comparison operator.
This includes bounds that the guide omits because the result type already implies them. The check excludes author claims.
Each proof needs a separate evaluator run. A violation needs a common input where both calls return and only the candidate breaks the bound.
A limit covers successful returns. If input checks or the logic of a rule that can reject change, the command can need exhaustive replay to establish the same scope.
A missing limit in the candidate's guide says nothing about the old bound.

| Exit | Verdict | Evidence |
|---|---|---|
| 0 | `satisfied` | All policy obligations hold, or at least one baseline limit exists and every limit still holds in the same scope. |
| 1 | `violated` | A common input confirms a violation. Other gaps remain visible. |
| 2 | `unresolved` | No confirmed violation and insufficient evidence. This includes an invalid request, incompatible inputs, a gap in scope or an exhausted budget. |

JSON version 1 gives the target, both source digests, available business decision IDs, the verdict and gaps.
A policy report identifies the independent project and functions, counts completed and changed cases, and lists search coverage and skipped inputs.
Each case gives the condition, required value when applicable, finding and replay.
A limits report states the scope. Each limit gives the condition, whether the baseline result type implies it, and how many inputs support each proof.
It also gives the finding and any replay or unresolved reason.
An invalid request gives `version`, `verdict` and `error`.
[ADR-0137](adr/0137-check-a-change-against-an-independent-condition.md) explains why a broken limit and a policy violation answer separate questions.

## 6.11 Understanding Failures: Value Trace & Source Mapping

When a `verify` row fails, the question is *why*. Trulic answers it without a debugger.

**Value-level execution trace.** A failed row is automatically re-run with instrumentation enabled, and the parameter and `let` binding values that produced the failure are printed inline beneath it — no flag, no stepping:

```
  FAIL pay.trulic(5,5) Pay_exact_payment_required
       expected 100
       actual   90
       values:
         amount = 90
         total = 100
         shortfall = 10
```

The same trace appears in the editor, expanded under the failing row's hover. Capture is paid only on failure: passing rows run uninstrumented. Re-running is deterministic because functions under verification are pure and verify inputs are fixed.

A trace lists the declared tags of a parameter next to its name. The `Tags` array replaces the `Pii` flag.
A tag with `redacts` hides the value. A protected row can omit the entire trace.
A local `let` binding does not list inferred tags. See [Redaction](#redaction) for the text of a record, a case or an alias.

**Source mapping.** Emitted code carries `#line` directives back to `.trulic`, so a runtime fault from an `extern` (or a compiler diagnostic on generated code) resolves to the originating `.trulic` line, never to the generated `.g.cs`. (Mapping is line-level — the value trace and verification diagnostics carry the precise line **and** column.)

**No breakpoints.** Trulic does not provide step-debugging, breakpoints, or a debug-attach surface — verify blocks exist so you reason about *what is true*, not step through *how it runs*. A `forall` claim is explained by its counter-example witness, and a sampled one also by its reproducible seed (§6.9, §6.10), not by stepping.

## 6.12 Mutation Analysis

Alongside the contract obligations, the build checks the [outcome obligation](#outcome-owners-and-entry-domains), [explores extra inputs](#6101-explore-extra-inputs) and runs **mutation analysis**. Mutation analysis measures semantic *sensitivity* — whether the verify surface would notice if the logic changed. The mutation step of `trulic compile` derives **variants** of every executable declaration (one deliberate edit each: relational/arithmetic/boolean operator swaps, with an `Integer` `*` swapped to `+` because `/` would change its type, one operand removed from a `check` connective, a sole check predicate replaced by `true`, negation removal (`!x` and `-x` to `x`; a negative literal is not edited), rounding-mode flips, rounding precision steps (`to N` to `to N-1` and `to N+1`, `by inc` to a tenth and ten times), rejection-kind substitution, variant steps and Boolean literal flips in a decision-table cell, a match arm result or any other value position, guard deletion (an `if` without `else`, or a match arm's `when` guard), the negated condition of an `if` with an `else` whose condition holds no comparison, connective or negation, transposition of two adjacent same-typed arguments at a call or parameters in a body, a new order of two `match` arms or `check` clauses, a removed or changed field update, a typed intrinsic replacement through compatible member substitution, receiver replacement, or flattened-result reversal, or collated-sort capability elision from `sort(key, Collation)` to `sort(key)`). A variant step takes the next declared variant whose payload has the same shape, and a transposition the declaration reads symmetrically (`a + b`) is not derived. The step judges each variant against its **oracle**: the verify rows entitled to judge it. An edit the type system rejects, such as Integer-only `+` replaced by `/` at an Integer return slot, leaves the denominator as distinguished by analysis. See [ADR-0019](adr/0019-mutation-analysis-native-model.md).

The claim is deliberately modest: a machine-checked, **empirical lower bound on specification strength**. Mutation analysis detects *under-constraint* — rows that fail to pin behavior — never *wrong-constraint*: a row transcribed from flawed output distinguishes variants perfectly. Only `fulfills` traceability and human review catch that.

**Events.** The mutation step removes one command `emits` clause or function `emit` statement. It also exchanges two adjacent events whose expressions differ. A survivor identifies the event or pair that the examples and claims did not distinguish.

**Decision boundaries.** Mutation analysis exchanges `<` with `<=` and `>` with `>=` in both `match` arms and table cells.
An example at the threshold can distinguish an edit that examples on either side miss.

**Order of decisions.** The mutation step moves a `match` arm after the next arm that can take one of its inputs. It also exchanges two adjacent `check` clauses that reject differently. An input decides the order when it matches both arms or fails both checks. A pair with one result, or that an earlier arm or check hides, has no such input. An input on which the original order faults does not count, because no row can state a result there. The equivalence check looks for an input that decides the order. For the checks of an arrow, it reads the state, the guard, the earlier arrows and the shape's own checks. No run replays an arrow or a shape on its own, so the error names the input and drafts no row. When the check finds no input and proves no equivalence, and no row notices the new order, the build does not measure the exchange. This happens for the arms inside a lambda, and for the checks of an arrow whose state or fact binds a payload. `--verbose` prints how many exchanges the build left out.

```trulic emit
module Examples.DecisionOrder

error EntryError {
  Closed
  TooYoung
}

/// The price of a ticket. A closed park gives no other reason.
pure Ticket(open: Boolean, age: Integer): Integer
  rejects EntryError
  check open rejects EntryError.Closed
  check age >= 18 rejects EntryError.TooYoung
{
  return 25

  verify "enters" {
    (true, 18) == 25
    (false, 18) rejects EntryError.Closed
    (true, 17) rejects EntryError.TooYoung
    (false, 17) rejects EntryError.Closed
  }
}
```

Without the last row, the build reports the exchange of the two checks.

**Field updates.** The mutation step removes each update of a `with`, in an expression and on an arrow. It also adds one to a number that an update writes, and replaces a text with the empty text. A removed update of an arrow changes nothing when the field holds the written value already, and the equivalence check proves that.

**Green baseline rule.** A `Failed` or `Unverified` verify row fails the build even with `verify.failOn` set to `[]`. The build reports the row and skips mutation analysis of its declaration. It discards any earlier measurement for that declaration. It still reports survivors on other declarations. An untaken outcome fails the build but leaves other variants eligible for measurement. The build skips variants that require that outcome. Other error diagnostics stop mutation analysis. `Refused` rows are permitted but excluded from every oracle; the reported **effective oracle** counts only `Verified` verify rows — honesty applies to the denominator too.

**Oracle closure.** In a [history](#361-declarative-state-transitions-transitions-block), each step can judge a variant. A disqualified command or list of facts also disqualifies later steps in that history. A disqualified query leaves those steps independent. An observation can detect a change inside a branch that produced its state. A receiver fixture depends on its type checks. A command in the fixture also depends on the transitions it calls. A row whose input construction or expected side references the edited declaration is disqualified from that variant's oracle (it would judge the edit with the edit); rows whose *subject* is the edited declaration remain — they are the test, not entanglement. A variant whose every candidate row is disqualified reports **no independent oracle**: the mirroring tautology made visible.

**Outcomes.** Each variant classifies to one native outcome (`MutationPolicy.trulic` owns the fold):

| Outcome | Meaning | In denominator |
|---|---|---|
| Distinguished (by row failure) | A valid oracle row failed on the variant | yes |
| Distinguished (by defect) | The variant introduced a runtime defect a row surfaced | yes |
| Distinguished (by proof) | A `forall` claim that passed on the original fails on the variant. A refusal or timeout gives no credit | yes |
| Distinguished (by analysis) | Analysis rejects the variant or finds a counterexample to a required landing or transition | no |
| Indistinguishable | No valid oracle row separated the variant — the under-constraint finding | yes |
| No independent oracle | Every candidate row was entangled with the edited declaration | no |
| Unassessed | The run was lost to infrastructure (compile failure, wall-clock expiry) | no |
| Equivalent (Z3) | Z3 establishes equal modeled fault domains and equal successful observations over the declared runtime input domain | no |
| Equivalent (exhaustive) | Both versions return the same result for every combination in a complete finite comparison | no |

The **denominator** column is the distinguishing-power population; a ratio over it may print as context, but it is never a gate. An **indistinguishable variant** fails the build with `TRULIC3017`, including on a private helper. Caller rows can distinguish the variant. A library-internal extern is exempt. It is rendered as a source-level diff with its span, the edit (before → after), and the count of oracle rows that ran and passed, and it ends with what the equivalence check found:

- **Disproved.** Z3 or deterministic sampling found a candidate input. The run compares both complete subjects there by result or rejection identity. Every comparison reads each field of an entity, as a row's `is { … }` does, and not only its identity (§3.7.5). The run renders the original outcome as a row, parses the row, and runs it in equivalence mode against both versions. The error offers the row's input only when the row passes the original and fails the variant, with the result left blank for the author: `(20) == ___` ([ADR-0086](adr/0086-editor-drafts-leave-the-result-to-the-author.md)). The validated row, such as `(20) == 5` or `(0) rejects PickError.TooSmall` when a check rejects, stays in the mutation results and the docs as evidence. When the subject reads a protected value or returns a protected result, the error names neither the input nor the row (§9.6). An offered row is source text and uses only type spellings that resolve in its owner's scope. Inputs and observed outcomes are display text, not source. The input is spelled in literals: whole numbers, exact fractional expressions, `Boolean` and `String`, dates, times and durations as their texts, and a shape or entity as a construction of its fields (`Price { Amount: 0.0, Currency: "A" }`). A row for a contextual function names each capability whose value is not the default. Z3 treats a string as an opaque value, so a string in the input is a placeholder letter that only says which strings are equal. Otherwise the error names the input alone. The only generated source is an offered draft; the edit quotes the author's own code. The language server's quick fix **Add verify row** inserts the draft into a function's last verify block or an alias's first verify block, and opens a boundary block when the owner has none. The blank keeps the build red until the author states the result the rule requires. A check operand drop renders as a removal, such as ``drop `&& value <= 1.0` from its check``. A disproved survivor remains an error.
- **Refused or inconclusive.** Agreement on samples leaves a survivor, except for an open exchange of two arms or checks. The build reports `TRULIC3017` even if you silence `TRULIC3006`. The report retains the refusal, seed, checked inputs and limits. Its cause names what Z3 reported and then what the sample found. A helper that moves to another module can cost a proof, because Z3 does not see the body of an imported function (§6.9.2). The variant then stays a survivor, and its cause names the call. A predicate difference alone cannot establish a difference between the complete subjects. An extern-tainted function uses only the row oracle. The baseline provides no human acceptance path.

Z3's verdict is checked against a run, as a claim's is (§6.9.7). A variant Z3 proves equivalent is sampled with the sampler's constants, and the baseline keeps the samples as the proof's cross-check, or the reason they could not run. A variant Z3 tells apart is run at Z3's input. When the run contradicts Z3, the variant is a survivor and the build fails with the locked error **TRULIC3024**, whatever the declaration's visibility: a sample that tells apart a variant Z3 proved equivalent is a survivor at that input, and a variant whose two versions agree at Z3's input, or whose complete input the run puts outside a parameter's type, is not counted as told apart. An operational resource loss leaves the comparison refused and retains its reason; it grants no equivalence or distinguishing input.

The SMT check restricts body comparisons to the function's check domain and compares a check edit where earlier checks pass. The two versions must have the same modeled fault domain and equal values or rejection payloads where neither faults. The capabilities of a contextual function are inputs of the comparison. A function that emits an event is not compared. After a refusal or `unknown`, the build can exhaust a finite set of cases for a pure function. It checks every combination of payload-free union cases and representative String values, up to 16,384 combinations. Strings must act only as names throughout both functions and their callees. The comparison includes each literal and one fresh name per String parameter. This covers equal and distinct unknown names. A function that reads `name.Length` falls outside this rule.

If the comparison remains open, the sampler searches for differences unless either version reaches an extern. The sampler uses the constants in `MutationPolicy.EquivalenceSampling`, shared assignments, numeric boundaries, the numbers that the compared code names, compared String literals plus an unseen name, and the input types that [exploration](#6101-explore-extra-inputs) can build. A number counts whether a literal states it or a module constant holds it, so a threshold that moves into a named constant keeps its boundary input. A date, time or duration that the code names counts too. It records actual compared cases, domain exclusions and loss. Unsupported evaluations cannot agree merely because both fail to execute. Ordinary `forall` claims still require defect-freedom. See [ADR-0019](adr/0019-mutation-analysis-native-model.md).

**Tiers.** Verify rows, the mutated declaration's baseline-verified forall claims, proven and sampled alike (re-discharged against an otherwise-indistinguishable variant, at full SMT cost), and the equivalence check judge each variant. A sampled claim is re-sampled under the seed the baseline drew it with, so the variant is judged on the same cases. Module VCs do not judge a variant.

For a check edit, a predicate disproof supplies only a candidate input. The run first confirms the predicates differ where earlier checks pass, then compares the complete subjects there. Checked aliases retain their base and parent domains; the edited check is not assumed. This also supports an unchanged rejecting function body. Changing a rejection label remains unsupported. See [ADR-0044](adr/0044-exact-rational-arithmetic.md).

For an operand drop, a killing row also gives the deletion alternative for the candidate's observed outcome. The guidance derives that outcome from the replay evidence, not the row text or an enclosing negation. Deletion is the whole advice only after whole-subject sampling finds the same result or rejection identity.

**Speed.** A variant is analyzed, compiled and run over its scope only: the mutated module, every module that imports it directly or through another (a module whose extern host C# names the module's last name segment counts as an importer), every module those import, and each module whose extern returns a `Result` over an error of the scope (the extern gives that error its `Unexpected` case). A variant whose scope has extern host C# compiles and runs over the whole system, because host C# can name any module; the modules outside its scope keep their baseline analysis. No other row outside the scope can reach the variant, so no such row judges it. A variant that changes the body of one function is analyzed over that function only, with the rest of its scope's analysis reused; its diagnostics are the ones a full analysis gives. A variant of a scope with no extern host C# runs on the Core-IR evaluator, not as compiled C#. Before the first variant, the evaluator runs every baseline row of the scope and its evidence must equal the emitted C#'s; when a row differs, no variant of the scope runs on it. A variant that selects a row the evaluator refuses, and every variant of a scope with extern host C#, compiles to C# and runs in a collectible load context. Each verdict is the one compiled C# gives. See [ADR-0049](adr/0049-core-ir-evaluator.md). The executed rows of each variant, from the evaluator or from compiled C#, are stored in `.trulic/mutation-cache/` under the system root (gitignored), keyed by the toolchain, the process globalization, the mutated declaration's Logic Hash, and each row subject's logic and the spec blocks and examples it reaches, so a second run over unchanged source does not execute the rows again. A variant whose scope has extern host C# is not cached, because host state can make an outcome depend on the order of the rows. Every verdict is the one the whole system gives, except where a row outside the scope only shared a name with the mutated declaration. See [ADR-0037](adr/0037-mutation-variants-share-one-load-and-a-cache.md).

**The ratchet.** `mutation-baseline.json` schema 0.5 stores each declaration's `Logic`, `Rows`, `Verdicts` and full typed `Variants`. Counts distinguish rows, defects, analysis, proofs, Z3 equivalence, exhaustive equivalence, survivors, missing oracles and unassessed variants. Sample records retain the actual attempted, compared, excluded and lost counts, fixed seed, boundary assignments, parameter domains, complete input-schedule digest and the prover's refusal. The build rejects a baseline if the compared, excluded and lost counts do not add up to the number of attempts.

`Logic` follows the declaration and type identities the binder resolves in source scope. `Rows` includes the specification blocks and the logic of callers that can judge the declaration. It also covers the specifications that supply named examples and the untaken outcomes that exclude variants. A change to a caller or an example can change the inputs that reach the declaration. An unrelated same-named type changes neither hash. See [ADR-0019](adr/0019-mutation-analysis-native-model.md).

The documentation links a mutation to each disclosed example that passed on the original and failed on that variant. In `docs.json`, `caughtBy` identifies those examples. A proposed `row` for a surviving variant has no such credit.

Declarations run mutation again when their hashes change, the catalog changes, or their current-producer measurement is missing, expired or incomplete. Committed counts alone never certify the current producer. A matching complete live measurement retains its verdicts and sample provenance; the toolchain identity includes the loaded numeric runtime implementations. See [ADR-0044](adr/0044-exact-rational-arithmetic.md). A stored survivor still fails the build under the [minimum evidence rule](#661-contract-verification-obligations). The build measures schema 0.4 declarations again. Run `trulic compile --update-baseline` to replace the old baseline. The editor ignores results from the old build until you compile again. Schema 0.1–0.3 and the retired `Accepted` or `Reason` key are refused with #1285 migration guidance; there is no human acceptance escape.

```bash
trulic compile                   # check mutations with or without a baseline
trulic compile --update-baseline  # write the current typed evidence
```

`trulic compile` runs mutation analysis even without a baseline file. An absent or empty baseline names no declarations, so each build measures them again, except a declaration whose own rows fail (the green baseline rule above). If mutation analysis cannot run, the build fails. Only `--update-baseline` writes the baseline. It refuses a failing original program or unmeasured verify rows. It can record a mutation finding, which later builds continue to report.

**Progress.** Before the step measures, the build prints its plan: `Mutation: measuring 280 variant(s) in 12 declaration(s), reusing 900 from 30 unchanged declaration(s).` On a terminal a live display follows, with a row for each phase (checking the evaluator against each scope, preparing, looking up the outcome cache, running, assessing) and the killed, survived and equivalent counts. A row's detail lists the time first, then the counts with survivors first, and a narrow terminal cuts it at the edge. In a log, such as a redirected or CI run, the build prints a line when a phase passes into a new tenth and after 30 seconds without one; the first 5 seconds print none, so a fast build prints only the plan. `OutputPolicy.HeartbeatDue` holds that rule. `--verbose` prints each survivor when it is found, and a moved arm that survives after the last variant. It then prints the time of each phase, how many variants ran on the evaluator and why the others did not, how many were analyzed over their changed function only and why the others were analyzed in full, and the five declarations the step spent the most time on. The first Ctrl+C stops the step: the build prints what it assessed and exits 130. The outcome cache (ADR-0037) keeps each finished variant run it can key, so the next build does not run it again; `mutation-results.json` and the baseline do not change. A second Ctrl+C ends the process at once. In a GitHub Actions workflow (`GITHUB_ACTIONS=true`), the step's output folds into a log group, the job summary gets the verdict table, the survivors and the slowest declarations, and every diagnostic the build prints, TRULIC3017 included, is also an annotation at its source line.

The build writes `.trulic/mutation-results.json` for the editor.
The baseline and local measurements can contain raw inputs. Protect both files like the source ([ADR-0077](adr/0077-a-protected-decision-protects-the-inputs-of-its-function.md)).
The build checks disclosure before it saves an input for exploration or offers an edit.
The editor matches the declaration and its source evidence, including caller rows and logic.
It can show the measured variants even when `TRULIC3005` reports a separate gap.
If the build skips a project or declaration, hover says `mutation skipped by build` and drops the previous result.
A workspace retains the results of members it measured.
A type and a function with the same name keep separate verdicts. A failed example on one cannot hide a survivor on the other.

Hover shows the build's exact verdict mix, including "no variants", whenever its stored hashes match the current source (and no host C# or config change superseded it); build evidence outranks live editor evidence for identical hashes. While a build runs, it keeps `.trulic/mutation-progress.json` and deletes it when the step ends; the server shows the step's progress and hover says `mutation measuring now` for a declaration the build measures that has no current result (ignoring snapshots whose process is gone or older than 30 seconds, `ProgressPolicy.MutationProgressIsLive`). The editor places `TRULIC3017` on its current edit and offers **Add verify row** only from the last build's current result when a witness row exists and its hint shows the row (§9.6). Committed baseline counts remain ratchet expectations.

When an edit moves a declaration's Logic Hash, rows hash, configuration, or bound host C# implementation past the last build, the language server schedules a rows-only live mutation check in memory after an idle delay ([ADR-0046](adr/0046-live-editor-mutation-evidence.md)). A pure import closure runs its baseline rows on the Core-IR evaluator, so the check compiles nothing first; a closure with an extern module, or with a row the evaluator refuses, compiles its baseline. The check reads `.trulic/mutation-cache/`, and writes to it only when its baseline was compiled: the build trusts the cache, and only emitted C# checks the evaluator. It never writes `.trulic/mutation-results.json` or `mutation-baseline.json` and never runs proof or equivalence tiers. Hover reports one of four explicit states (`MutationFeedbackPolicy.trulic`): `mutation pending` for a queued check, `mutation checking (rows only)` while it runs, `mutation current (rows only): …` when current (counting unseparated variants as `not told apart by rows`), or `mutation unavailable (<reason>)` when errors exist in the import closure, the declaration's own rows fail, the system uses folder-derived module names (`module_names: folders`), no system root is configured, or a live check fails after its retry. An edit without a live check makes the previous build result unavailable. Under `module_names: folders`, hover suppresses any stored build verdict mix in favour of `mutation unavailable (folder-derived module names)`, while build-time `TRULIC3017` diagnostics in Problems still follow `.trulic/mutation-results.json`.

**Rendered evidence.** Each function, check owner, transition command and fact group carries the strongest coverage-kind mix, mutation-verdict mix and CC. The block replaces the Obligations line. It follows the rows and claims of the declaration that holds the owner: a function shows its own, and a type lists its checks, transitions and fact groups by name. A line prints only the buckets that hold a count; an owner with no outcome reads `no branch outcomes to cover`, and one with no variant reads `No changes tested`. Each module figure prints once, under the page's module evidence, and the index gives the system figure; the trust report repeats neither. A shared edit can name several owners. An edit to an unused initial state has no executable owner. The module counts each variant once in both cases. Pages show counts without percentages; `docs.json` carries every counter, zero or not, and every variant and its sample data. A matrix arrow names each row that reached its source arrow by the row's verify label and one-based position, and each claim by its label, and links to it.

**Every run says what it lost.** `MutationPolicy.trulic` folds the run's counts into one `MutationLoss` value, and the build reads it. Four shapes. `VariantsLost` — the harness dropped a variant, so nothing judged it, which is what a codegen regression that breaks every variant's manifest looks like. `NothingAssessed` — the assessed denominator is empty with at least one **no independent oracle** variant in it, so entanglement emptied the rows entitled to judge. Reading the assessed denominator rather than the derived count is what stops one variant leaving by another door from hiding the emptiness. `NothingDerived` — the catalog derived no variant, so the run measured its own reach rather than the verify surface. `NoLoss` — everything the run derived reached a verdict, which includes a denominator emptied only by analysis-rejected or proved-equivalent variants, because those carry evidence rather than silence.

**Two of those shapes fail the build.** `VariantsLost` and `NothingAssessed` are errors: zero survivors over evidence nothing judged is not the same claim as a clean step. `NothingDerived` is the common build in which nothing changed, and it passes.

**Worked example.** `examples/MutationUnderConstrained.trulic` passes every row yet under-constrains: its rows never pin the boundary at 20, so the variant `>` → `>=` in `ParcelFee` is indistinguishable, and Z3 disproves its equivalence at `weightKg = 20`. The build fails on it and names the input of the row `(20) == ___`, so the repository's root `trulic.json` excludes that file to keep it as the failing half of the pair. `examples/MutationStrengthened.trulic` adds the boundary row and the same variant is distinguished by row failure.

## 7. Domain Events (First-Class Event Emission)

Trulic provides first-class support for **Domain Events** through the `emit` statement. A function produces side-outputs (events) without compromising purity, requiring explicit "Emitter" capabilities, or forcing manual tuple return management.

This implements the **Writer Monad pattern** directly into the language semantics, treating events as accumulated data outputs rather than side effects.

## 7.1 Motivation

Domain events capture significant business occurrences as first-class outputs.

Trulic treats events as **mandatory output data** that is automatically aggregated by the tooling/runtime, maintaining the "Correct by Construction" philosophy while keeping signatures clean.

## 7.2 Emitting Events

A function emits an event with the `emit` statement, which appends the event
to the function's output stream. Emission is inferred, not declared: a
function emits when its body holds an `emit`, or when it calls a function
that emits (§7.4). A signature names no events, and the grammar has no
`emits` clause on a function: `emits OrderEvent` after a signature is
TRULIC1001. In a `verify` row, `emits [...]` states the events a call
emits (§7.5).

```trulic emit
module Docs.Events

/// What happened to an order.
union OrderEvent {
  ItemAdded(Sku: String)
  LimitExceeded
}

/// Why an order refuses an item.
error OrderError {
  TooManyItems
}

/// Adds an item to an order of `count` items, and records what happened.
pure AddItem(count: Integer, sku: String): Integer
  rejects OrderError
{
  if (count >= 10) {
    emit OrderEvent.LimitExceeded
    reject OrderError.TooManyItems
  }
  emit OrderEvent.ItemAdded(sku)
  return count + 1

  verify "add" {
    (1, "A-1") == 2 emits [OrderEvent.ItemAdded("A-1")]
    (10, "A-1") rejects OrderError.TooManyItems
  }
}
```

The rejection discards `LimitExceeded`, so the second row states no event
(§7.2.1).

**Key Points:**

- Functions remain **pure**: an event is output data, not a side effect
- Multiple `emit` statements accumulate events in order
- An `emit` takes a value of a union, and that union becomes an **event
  union**. A case may name its union in any spelling: bare
  (`emit Seen(n)`, the one visible union that declares it, §3.5.1), through
  the union, through an alias of the union or through an import qualifier. A value of no union, a type case's value
  written alone and an error's case are **TRULIC2189** at the value

### 7.2.1 Event Ordering, Duplication, and Rejection (Normative)

The emitted event stream is the **write-side output** of the domain — hosts consume it as an ordered log and commit it atomically alongside the result (outbox pattern). Its shape is a guaranteed part of the contract, not an incidental property of code generation. Three rules hold for every emitting function:

1. **Ordering is guaranteed.** Intents appear in **program-execution order**: source order through sequential statements, through the operands of one statement (§4.3), and through the *taken* branch of any `if` or `match`. Trulic is deterministic, so execution order is well-defined given the inputs. A host may rely on this order as an event log.

2. **No implicit deduplication.** Every `emit` appends. Two `emit Foo(id)` statements — including one reached in a branch — yield exactly `[Foo, Foo]`; identical events never collapse. Duplicates are meaningful (two facts happened). Because identical events have identical content, content alone cannot distinguish two intentionally-emitted duplicates: a host that needs idempotency must include a per-occurrence discriminator in its key — for example the event's occurrence index within the operation's event stream, or a host-assigned per-event id — rather than relying on the language to merge events.

3. **Rejection emits nothing.** A rejected operation returns `Result.Error(...)` carrying **no** events, consistent with the `DomainOutcome` contract that a rejection means nothing was committed. Two distinct paths reach a rejection:
   - A failing `check` with a declared or effective rejection channel returns the error *before the body runs*. Its lowered rejection expression may call an emitting function; the rejection discards those intents (§7.4).
   - A `reject` statement in the body discards any events emitted before it.

   The success path keeps every event emitted before it returns. When a caller handles a callee's rejection in a `match` (§4.2), only the callee's intents are discarded; events the caller emitted before the call remain unless the caller itself rejects.

## 7.3 Transitions and Events

A command arrow can return events with its new state. Write one `emits`
clause per event after the checks and field updates, before `fulfills`.

```trulic emit
module Docs.CommandEvents

union Notice { Added(Amount: Integer), Closed }
union Account {
  Open, Shut
  transitions {
    init Open
    Settle(amount: Integer): Open => Shut
      emits Notice.Added(amount)
      emits Notice.Closed

    verify "settlement" {
      Settle(Open, 10) == Shut emits [Notice.Added(10), Notice.Closed]
    }
  }
}
```

Only the selected arrow emits. Each value must belong to a union
(`TRULIC2189`). It can read the previous state, parameters, source bindings
and capabilities. To include a new field value, write the calculation in
the event as well. A call to an emitting function anywhere in the arrow,
including the payload, is `TRULIC2141`.

Creation commands, whole-record commands and arrows to `unchanged` can
emit. A shape that decorates a union can add clauses under the command name.
Each successful arrow then returns the union's events followed by the
shape's events. Order and duplicates matter. Any rejection, including
`NotAllowed` or `otherwise rejects`, discards the entire list (§7.2.1).
A [fact arrow](#keyed-facts-and-transactions) can also declare events. Only live delivery evaluates those clauses.

The first `emits` on any arrow changes that command's success value to
`DomainOutcome<State>` inside the result. Its other arrows return an empty
list. The host stores the state and outgoing events together. To rebuild
only the state, use `Replay` (§3.6.1).

A successful row can check the exact list with `emits [...]`, including
`emits []` for no events. Omit the list to compare only the state. The
command still evaluates each payload, so a claim must account for arithmetic
defects there. An arrow with events needs [outcome evidence](#outcome-owners-and-entry-domains).
See §6.9.6 for universal claims and §7.5 for payload assertions.

## 7.4 Automatic Propagation

A call to a function that emits makes its caller emit too, and the caller's
caller, up the call graph and across modules.
This includes calls on a function's failed-check rejection branch when its
declared or effective rejection channel enables effect lowering. An extern
rejection branch is the exception: it evaluates and unwraps the callee locally,
discards its intents and returns the error. The extern keeps its `Result`
signature and its passing host path; it does not become an emitting function.
The caller writes no `emit`
and declares nothing: the run merges the callee's events into the caller's
stream at the call, in execution order (§7.2.1). The host sees it in the
signature: every function that emits returns `DomainOutcome<T>` (§7.6).

```trulic emit
module Docs.Propagation

/// What happened to an order.
union OrderEvent {
  ItemAdded(Sku: String)
}

/// Adds one item to an order of `count` items.
pure AddItem(count: Integer, sku: String): Integer
{
  emit OrderEvent.ItemAdded(sku)
  return count + 1

  verify "one" {
    (0, "A") == 1 emits [OrderEvent.ItemAdded("A")]
  }
}

/// Adds two items. It writes no `emit`, and emits through its calls.
pure AddTwo(count: Integer, first: String, second: String): Integer
{
  let once = AddItem(count, first)
  return AddItem(once, second)

  verify "two" {
    (count: 0, first: "A", second: "B") == 2
      emits [OrderEvent.ItemAdded("A"), OrderEvent.ItemAdded("B")]
  }
}
```

A position that lowers as a value with no output stream cannot carry the
call's events, so a call there to a function that emits is **TRULIC2141**
(§4.3): a `check` condition, a transition's `with` update or target payload, a fact,
a block's `init`, a `verify` row and an `example` value. A call that runs
only on some paths (a `?:` or `match` expression branch, a guard, the right
operand of `&&` or `||`, a lambda body or a decision-table row) is
**TRULIC2139** (§4.3): write the statement form of `if` or `match`, or a
`let` before the expression. Whether an ordinary function emits is read from
its body and the failed-check calls lowered through its rejection channel,
not from its signature. Conditional
expression edges inside a rejection expression retain the same restrictions.

## 7.5 Verification Syntax

Function and command `verify` blocks use the `emits` operator to assert on these side-outputs.

**Event Matching Strategies:**

1. **Type-Only Matching**: When you don't care about property values
2. **Named Property Matching**: For readable, explicit assertions (recommended)
3. **Partial Matching**: Check only the fields that matter for the test

```trulic ignore
verify "Order Submission" {
    // 1. Type-only matching - verifies event type, ignores payload
    (Order.Draft, User.Standard)
      == Order.Submitted
      emits [
        OrderEvent.Submitted {}  // Matches any Submitted event
      ]

    // 2. Named property matching (recommended)
    // Clean, readable, uses object initialization syntax
    (Order.Draft, User.Standard)
      == Order.Submitted
      emits [
        OrderEvent.Submitted {
            SubmittedAt: Moment
            SubmittedBy: User.Standard
            Method: "Manual"
        }
      ]

    // 3. Partial matching - check only specific fields
    (Order.Draft, User.Standard)
      is { Status: Submitted }
      emits [
        OrderEvent.Submitted {
            SubmittedBy: User.Standard
            // Omitting SubmittedAt - only verify the user
        }
      ]
}
```

**Verification Features:**

- **Strict Ordering**: Assertions check the exact sequence of events
- **Type Matching**: `emits [OrderEvent.Submitted {}]` matches the case, ignoring
  its payload. A case with no payload is written alone (`emits [OrderEvent.Closed]`);
  a case that carries one, written alone, is **TRULIC2157**
- **Named Properties**: `emits [EventType { Field: Value }]` readable property assertions
- **Positional Payload**: a case with one payload field may state it by position,
  `emits [OrderEvent.Paid(20.00)]`, compared as that field
- **Case Spellings**: an event names its case bare (`Submitted { … }`), through its
  union (`OrderEvent.Submitted`), through an alias of the union or through an import
  qualifier. A bare case takes the one visible union that declares it (§3.5.1), so
  each spelling compares against the same case. When two
  visible unions declare it, the bare case is **TRULIC2157**; qualify it. A function
  named like a case outranks it, so `emits [Seen(1)]` calls the function
- **Type Cases**: a type case holds one value (§3.5.3), so its expectation states the
  value whole through its union, `emits [Ev.Integer(1)]` or
  `emits [Pay.Card(Card { Number: 1 })]`, compared under the type's equality.
  The value written alone (`emits [1]` over `union Ev(Integer)`) is a value of its
  type, which takes no union, and is **TRULIC2189**, naming the union to write it
  through
- **Events Only**: an event union is a union a function, command or fact arrow emits. An `emits`
  value that is no case of an event union is **TRULIC2189** at the value: a literal,
  a record, a type case's value written alone, a `?:` or a `match`, an error's
  case, or a case of a union no function, command or fact arrow emits. A call of a
  function gives the run nothing to compare, so its row is unverified with that
  reason, and the unverified row fails the build (§6.12)
- **Partial Matching**: Omit properties you don't need to verify. An expectation
  states which fields must match, so it owes no field it does not name — the
  rule §3.5.1 states and a `rejects` payload follows too (§6.1.3). Each field it
  does name is compared under that field's declared equality (§3.7.5)
- **Payload Pattern**: the braces also hold the items of an `is { … }` pattern,
  `emits [OrderEvent.Paid { Amount: > 0, Order.Id: 7 }]`, which read the event the
  call emitted, after its case and its plain fields (§6.1.3, #1861)
- **What it may still not do**: name a plain field the event does not declare
  (**TRULIC2070**) or name one field twice (**TRULIC2036**), in the same words a
  `rejects` payload draws them (§6.1.3). An expectation states one value per
  declared field; a condition the run cannot pair with one field would be
  dropped in silence while the row still reported a verdict
- **Empty Events**: `emits []` asserts no events were emitted
- **Combined Assertions**: a success row checks its result with `==`, another
  comparison or `is { … }`, then its events with `emits [...]`. The row fails
  when an event is missing, extra, out of order, of another case or has
  another payload. A row with no `emits` does not check events, and the guide
  says so for a function that emits

## 7.6 Events in generated C#

A function that emits events (§7.4) returns `DomainOutcome<T>` to the host.
`Result` holds the value and `Intents` holds the ordered outputs. Events
implement `IDomainEvent`, which extends `IDomainIntent`. Read `outcome.Events`
to select the events. The project that declares the union must emit a case or take the union in a keyed group
to give it the event interface. Otherwise a different project that emits it gets **TRULIC2189**.
A keyed group alone supplies no evidence of an emission.
A function that can also reject returns
`Result<DomainOutcome<T>, E>`. A rejection carries no intents.

A host can build an outcome itself, for example in a test. A null `Intents`
throws `ArgumentNullException`, and a null entry throws `ArgumentException`
with its index. A copy with `with` follows the same rule. `Result` accepts null,
because a [keyed fact group](#keyed-facts-and-transactions) returns it for a
permitted absence. [ADR-0074](adr/0074-dotnet-caller-contract.md) explains why.

**Trulic Source:**

```trulic ignore
pure DoWork(): Data
  rejects Error
{
  // ... logic ...
  emit Event.Something
  return data
}
```

**Illustrative Host Output (C# Example):**

```csharp
public static Result<DomainOutcome<Data>, Error> DoWork()
{
    var __intents = new List<IDomainIntent>();

    // ... logic ...
    __intents.Add(Event.Something());

    return Result.Ok<DomainOutcome<Data>, Error>(
        new DomainOutcome<Data>(data, __intents));
}
```

## 7.7 Benefits

1. **Clean Signatures**: No infrastructure concerns (`Emitter<T>`, per-kind lists) pollute function signatures
2. **Automatic Aggregation**: Tooling merges events from nested function calls automatically
3. **Type Safety**: An emitted value is a case of a union, checked at compile time (TRULIC2189)
4. **Maintained Purity**: Functions remain pure — events are data outputs, not side effects
5. **Automatic Propagation**: A caller emits its callees' events without restating them
6. **Verification Integration**: Events can be verified alongside business logic

For a complete example, see `examples/EventsAndProjections.trulic`.

## 8. Attached Examples

To provide canonical test data without polluting the global namespace, Trulic introduces **Attached Examples**. Examples are defined _inside_ the shape or type definition using the `example` keyword. A `///` comment describes one.

```trulic ignore
shape Order {
  Id: Uuid
  Email: Email
  Status: OrderStatus

  example Standard {
    Id: "11111111-1111-1111-1111-111111111111"
    Email: "test@example.com"
    Status: OrderStatus.Draft
  }

  /// High-value order
  example Premium {
    Id: "22222222-2222-2222-2222-222222222222"
    Email: "vip@example.com"
    Status: OrderStatus.Confirmed("2024-01-01T12:00:00Z")
  }
}

shape User {
  Id: Uuid
  Role: String

  example Standard {
    Id: "33333333-3333-3333-3333-333333333333"
    Role: "Customer"
  }
}
```

**Usage in Verifications:**

Examples are accessed via dot notation: `TypeName.ExampleName`

```trulic ignore
pure ExampleUsingAttachedExamples(order: Order, user: User): Receipt {
  // ...

  verify {
    (Order.Standard, User.Standard) == Receipt { ... }
    (Order.Premium, User.Standard) is { Total: 1000.0 }
  }
}
```

**An example sets each field whole.** It builds its record from nothing, so a
path such as `H.P: 1` is `TRULIC2010`; write `H: { P: 1 }` (§5.6).

**Examples of a generic declaration.** An example of a generic shape or entity
is a value of one instantiation, so it spells its type arguments after its name:
`example One: Box<Integer> { ... }`. The type must be the declaration's own name
with one argument for each type parameter. An example without it, or with another
name or arity, is `TRULIC2145`. Its fields take the types the arguments give
them, so `Payload: "x"` in `example One: Box<Integer>` is `TRULIC2115`.
`Box.One` is a `Box<Integer>`, so a `Box<String>` slot refuses it as
`TRULIC2146`. A non-generic declaration's example may write its own name
(`example Standard: Order { ... }`) or leave the type out.

**Each row builds an example on its first read.** A second read in the same row
uses the same value. Another row runs the checks again, even if it reads the
example through an import. A failed check affects that example alone.
A replay starts fresh. The generated C# keeps examples in the verification
manifest. They add no members to the domain type.

The build judges every example (§3.3). It checks constant examples during
analysis and the others at run time. A failed check gives `TRULIC2173`
even if no row reads the example.

```trulic emit
module Docs.GenericExample

shape Box<T> {
  Payload: T
  Label: String

  example One: Box<Integer> {
    Payload: 1
    Label: "one"
  }
}

pure Doubled(b: Box<Integer>): Integer
{
  return b.Payload * 2

  verify "the example's payload" {
    (Box.One) == 2
  }
}
```

**Benefits:**

- **Namespace Hygiene**: Examples don't pollute the global namespace
- **Discoverability**: Examples are co-located with their type definition
- **Type Safety**: Examples are validated at compile time
- **Refactoring Safety**: Changing a type automatically breaks invalid examples

## 9. Typed Tags & Governance Metadata

Trulic supports typed tags to encode governance metadata (PII, ownership, security) in the type system with compile-time enforcement.

## 9.1 Tag Definitions

```trulic ignore
// Marker tags
tag Public
tag PII propagates redacts blocks [Public]
tag Credential propagates redacts

// Structured tags
tag DataOwner {
    Team: String
    Contact: String
}
```

Trulic supplies no default tags. A plain marker records metadata.
`propagates` follows a value. `redacts` hides it. Use either modifier alone or both in that order.
When you upgrade, review each declaration of `PII` and `Secret`. Add `redacts` where values must stay hidden.
This also hides synthetic examples. A rename preserves the modifiers.

## 9.2 Applying Tags

Tags apply to shapes and entities, their fields, trait and tag fields,
union and error variant fields, function and transition parameters,
function return types, `pure` and `contextual` declarations, and module constants ([§4.9](#49-module-constants)). These fragments show some of those positions.

```trulic ignore
@DataOwner(Team: "Compliance", Contact: "dpo@example.com")
shape User {
    @PII
    Email: Email
    @Credential
    PasswordHash: String
    Name: String
}

// Parameters and return types
pure Anonymize(input: @PII String): @Public String

// Event/error variant fields — declares which fields legitimately carry tagged data
union AuditEvent {
    CustomerContacted(OrderId: Uuid, @PII Email: String)
}
```

A tag can mark a declaration, a field, a parameter or a return. It is not a type, and no value has a tag as its type, so a tag in a type position (a field type, a parameter or return type, a type argument, an alias base, a `let` annotation or a construction) is `TRULIC2150`.

An `@Tag` application that names no declared or imported tag is `TRULIC2047` (error, non-overridable): a typo'd tag would otherwise silently disable tracking.

A structured tag declares fields of type `String`, `Integer` or `Boolean`
(`TRULIC2063`). Supply each field once by name. The compiler lists missing
fields at the tag (`TRULIC2153`) and reports a wrong type at the value
(`TRULIC2115`).
Names resolve in the module that applies the tag. A missing name gives
`TRULIC2002`. A qualifier that names both an imported module and a type
with the same case gives `TRULIC2130` (§3.5.3).

On shape and entity fields and on function and transition parameters, the
compiler writes .NET attributes. Supply a constant expression of the declared
type. You can combine literals with operators or a conditional. A function
call in either branch gives `TRULIC2207`, even if the condition is constant.
Use `@Owner(Team: "Payments")` on this field instead.

```trulic fails TRULIC2207
module Docs.TagOwner

tag Owner { Team: String }

pure TeamName(): String
{
  return "Payments"

  verify "owner" { () == "Payments" }
}

shape Invoice {
  @Owner(Team: TeamName())
  Amount: Integer
}
```

Other declaration tags can use resolved calls, including imported calls in
a return tag. The compiler checks the expression without executing the call.

## 9.3 Enforcement Mechanisms

##### Propagation

Tags marked `propagates` flow through transformations:

```trulic
tag PII propagates redacts
tag Secret propagates redacts

type Email: String

pure ExtractDomain(email: @PII Email): Option<String> {
    return email.split("@").get(1)  // Return is @PII Option<String>
}

pure Combine(a: @PII String, b: @Secret String): String {
    return a + b  // Return is @PII @Secret String (union rule)
}
```

Propagation is structural: binary operators, branches of `?:` and `match` expressions, list literals, `with` updates, and local `let` bindings all carry the union of their constituents' tags. A call carries the declared propagating return tags and the tags that reach a return through the body. An argument contributes its tags only where the result depends on it. A fixed replacement therefore carries no tags from the replaced argument. An `extern` with return tags supplies the trusted contract below.

A name a `match` arm binds has the type its case narrows to (§3.5.3): over `union Pay(Card, Invoice)`, `Card c` binds a `Card`, so `c.Number` carries the tag `Card` puts on `Number`, as `card.Number` does, and a card that `Some(c)` unwraps from an `Option<Card>` case is a `Card` too. A field of an inline case bound whole, `Cash c => c.Note`, carries the field's tag and the subject's taint, as the same field bound by position, `Cash(note)`, does. A type case destructures through the fields of the type it holds, so `Card { Number: n }` binds `n` with the tag `Card` puts on `Number` and the subject's taint, a held entity's tagged field the same way, and a record pattern nested in it (`Holder { Inner: Card { Number: n } }`) reads the inner type's fields in turn. A pattern without a type name, `{ Number: n }`, and a dotted pattern, `{ Inner.Number: n }`, read the same fields.

Data flowing into a field not tagged for it — a shape construct, a `with` update, or an event or error in `emit`, command `emits` or `reject` — is reported as `TRULIC2023`:

```trulic ignore
union AuditEvent {
    UserSeen(Email: String)            // field not tagged @PII
}

contextual Track(user: User): String using [Moment] {
    emit AuditEvent.UserSeen(user.Email)  // ⚠️ TRULIC2023: @PII leaks into untagged field
    return "ok"
}
```

A `with` update writes the fields of the value it updates, so it answers to
the construction rule. The two spellings of one flow draw one diagnostic each:

```trulic ignore
shape User {
    @PII
    Email: String
    Note: String
}

pure ViaWith(u: User): User {
    return u with { Note: u.Email }            // ⚠️ TRULIC2023 on 'Note'
}

pure ViaConstruction(u: User): User {
    return User { Email: u.Email, Note: u.Email }  // ⚠️ TRULIC2023 on 'Note'
}
```

The rule reads the declared type of the updated value to name the fields it
writes. Where no declared type answers, the compiler reports nothing rather
than name a type it did not resolve.

##### Prohibited destinations

List one or more local or imported tags after `blocks`. Write `propagates` first and any `redacts` before `blocks`.
Trulic resolves each name in the module that declares the source tag. A duplicate gives `TRULIC2003`.
An unknown name or a capability gives `TRULIC2047`.

```trulic fails TRULIC2235
module Shop.Activity

tag Analytics
tag Contact propagates blocks [Analytics]
union Metric { Viewed(@Analytics @Contact Label: String) }

pure Track(email: @Contact String): Metric {
    return Metric.Viewed(email.Trim)
}
```

The build fails at the argument. A field, parameter or return with a destination tag cannot receive the data,
even when it also declares the source tag. Trulic checks explicit data dependencies through calls, updates and nested values.
A condition alone does not carry the tag to the result. For example, two fixed labels can depend on a test of the email.
If Trulic cannot check a relevant dependency, such as a result from an untagged `extern`, it reports `TRULIC2236`.
Trulic trusts the declared result tags of an `extern`. The host controls actual delivery and storage.

An older `blocks` clause that named capabilities has no effect on disclosure. Replace those names with destination tags.
Add `redacts` separately to hide the data. See [the public badge](guide/language/governance.md).

##### Redaction

Use `tag Credential redacts` to hide sample values in generated documentation
(§9.6). Add `propagates` before `redacts` if the tag must also follow data.
Neither modifier restricts the destinations of a call.

A redacting tag on a shape or an entity protects the value of each of its
fields, as the same tag on each field does. `propagates` still follows data
only from a field, parameter or return that declares the tag.

A type alias hides a tagged value from its text. When the base of the alias
holds a value with a tag that declares `redacts`, the alias reads
`<redacted Name>`, and the message of a failed check leaves the value out. A
shape, an entity, a case and a command hide each tagged field in the same way:
`User { Email = <redacted>, Note = a }`. The generated C# and the editor give
the same text. A failed row whose two values differ only there says so. The
host still reads the field itself, and JSON carries its value.

##### Declassification

Return-type tags are a **checked contract**: on every return path, the inferred tags of the returned value must be a subset of the declared tags. Declaring a clean return type does not remove tags by itself — the return paths must actually be clean, or the compiler reports `TRULIC2046`:

```trulic ignore
tag PII propagates redacts
tag Public

pure Anonymize(input: @PII String): @Public String {
    return "REDACTED"       // ✅ a literal carries no tags — contract holds
}

pure Leak(input: @PII String): @Public String {
    return input            // ❌ TRULIC2046: @PII violates the declared contract
}
```

Genuine declassification — turning tagged data into clean data — happens at the `extern` boundary. An extern function's declared return tags are trusted: the host implements the redaction, hashing, or anonymization:

```trulic ignore
extern module Standard.Privacy impl "Privacy.impl.cs"

import Company.Tags { PII, Public }

// The host implementation is the trusted declassifier.
extern Redact(input: @PII String): @Public String
```

A bodied function can then build on it; its own contract is checked against the extern's declared output:

```trulic ignore
pure Caller(input: @PII String): @Public String {
    return Redact(input)    // ✅ Redact's output is @Public by contract
}
```

## 9.4 Governance Verification

A tag is static information. A run observes values, not the flow of a tag, so
a verify row does not claim a tag. `tagged [...]` and `not tagged [...]` on a
row are **`TRULIC2221`**. The guide shows each tag's flow. To have the
compiler check that a result is clean of a tag, declare a return tag
(§9.3, `TRULIC2046`), and check the value with `==`:

```trulic
tag PII propagates redacts
tag Public
type Email: String

pure Anonymize(_input: @PII String): @Public String
{
    return "REDACTED"

    verify "Anonymize returns a placeholder" {
      ("sensitive@example.com") == "REDACTED"
    }
}
```

The editor removes a tag claim one row at a time, after you choose to. It
keeps the value check: `is "REDACTED" not tagged [@PII]` becomes
`== "REDACTED"`. `trulic compile fix` does not remove a tag claim.

## 9.5 Implementation

At the sites in §9.2 that emit .NET attributes, the host can read the tag
name, its declared modifiers and the typed arguments in declaration order.
The guide lists declared tags separately from the results of flow analysis.
For example, `propagatesThrough` in `docs.json` lists signatures that declare
the propagating tag. The guide can hide a result that depends on a protected
input even when the signature has no return tag.

## 9.6 Generated-Documentation Governance (#406)

`docs.source` controls source access in every format. `trulic compile --docs-source MODE` overrides it for one invocation.
The workspace request applies to each member. An explicit member setting caps that request in the order below.
When you compile a project directly, the CLI can override its setting.

| Mode | What the guide can show |
| --- | --- |
| `none` (default) | Signatures, descriptions, formulas, calculations, cases, checks and evidence. No listings, whole bodies, nested blocks or source links. |
| `links` | The same details plus eligible local source links. |
| `embedded` | Also whole bodies in the rule and declaration listings in HTML, including verification blocks. |

A formula can express the entire business rule. All modes include private declarations, revision digests and evidence locations.
Relative paths can remain in diagnostics, workspace names and host file references.
Trulic withholds links, listings and whole bodies for modules with protected tags, syntax errors or missing imports, and for their importers.

Put a tag with `redacts` before a `pure` or `contextual` function to protect its implementation in every mode.
Keep the tag before `private` if present. An extern has no body to protect.
The guide retains the signature, description and counts by verification result.
It omits the rule, preconditions, individual examples, claim text, mutation edits and caller quotes that could disclose the implementation.
The tag does not mark the inputs or result. A value tag does not protect the function itself.
Callers and helpers keep their own rules. Mark sensitive helpers separately.
The guide hides generated inputs that could reveal a protected callee’s boundaries.
If a failed public example calls a protected function, the CLI and editor omit local values from the trace.
They hide branch choices within the protected call, including calls to helpers.
The public caller keeps its own branch choices, arguments and results.
It credits protected examples without a row link. The requirements index links their identifiers to the function.
Failed guides retain diagnostic codes and locations. They omit diagnostic text for modules with protected implementations and for files that fail to parse and contain a tag.
Trulic treats an unresolved tag on a function as confidential.
Review public examples, names, tag arguments and prose for facts readers could infer. See [ADR-0094](adr/0094-guide-disclosure.md).

The living-documentation emitters treat tagged sample data by a fixed,
non-configurable policy:

- For a tag with **`redacts`**, sample values and
  verify literals are **always redacted**. A page shows `[redacted]`; `docs.json`
  holds the value as `{ "kind": "redacted" }`, and inside a shown value a tagged
  field reads `[redacted]` without quotes. A row keeps its operator and hides
  the expected result if the return declares a protected tag or the result
  depends on a protected value. Only declared tags appear in `returnTags`.
  A tag protects the field it is on, in each shape, entity or case that
  declares the field. A trait field and the field that a shape gives for it,
  by name or in an `implement` block, hold one value, so a tag on one protects
  both. A field with that name in another type stays visible. If
  the guide cannot tell which type holds a field, it hides the value.
  A rejection keeps its own field tags. A transition hides protected command
  arguments and writes to protected fields in `init` and `with`. A rejection
  or a transition result also hides each field that receives a protected
  value. Other fields stay visible. An event or a rejection that a row
  expects hides each payload field that the function fills from a protected
  value, directly, through a `let`, in a branch or in a `check … rejects`
  clause. A rejection that a called function forwards follows the rule of
  that function, with each argument in place of its parameter. A name that
  a `match` arm binds from a rejection keeps the protection of its field.
  This applies when the arm returns the value, passes it to another function
  or raises a new rejection. A value that
  lands at a type with checks can raise each error those checks name, so a
  protected value there hides every payload field of those errors. A row
  that expects such an error for a protected argument that fails the checks
  of its parameter type hides the same fields. The case, the
  other fields and a case with no payload stay visible. When the guide hides
  a field of an event or a rejection, it also hides each expected field that
  the function does not fill, such as a field of a case that the function
  does not produce. For calls to functions that emit, for other `emit`
  positions and for other calls that forward a rejection, the guide checks
  the whole function. If it receives or reads a protected value, or a called
  function puts one in its payload, the guide hides every payload field of
  each expected event, or of each error that such a call raises. The
  evidence of a private function hides the same fields in the rejection
  that a run observed. A pattern item that reads a tagged field hides its
  condition, as a `check` condition does, in a result pattern and in an
  expected payload. In a payload the item keeps its path:
  `Bill.Token: != "…"` shows `Bill.Token: [redacted]`.
  A comparison with a protected value states that value. The guide hides the
  whole filter of a `forall` claim and the whole condition of an `assert` law
  that read a protected value, including a binding that the claim passes to a
  protected parameter or a tagged field. A binding that a condition of the
  filter reads together with a protected value is protected too, so
  `where n >= Pin && n <= Pin` hides the `4711` of `(n) == 4711`. A named
  example or a constant carries the protected values that it writes, field by
  field: `(Box.Sample.Value) == 4711` hides the number when `Sample` takes
  `Value` from `Pin`. A row that keeps a protected name as its expected value,
  such as `(4711) == Pin`, hides each literal of its inputs instead, and the
  filter of its claim. An expression in an input, an expected value or a field
  of a named example keeps the protected name and hides the values beside it:
  `Pin == 4711` shows `Pin == [redacted]`, and `[4711].contains(Pin)` shows
  `[redacted].contains(Pin)`. The counterexample of a claim that has a row
  with a hidden part is hidden too.
  The same rule applies to checks,
  caller quotes, search and failed builds. The help of `TRULIC2067`,
  `TRULIC2222` and `TRULIC6006` and the messages of `TRULIC2188`, `TRULIC2215`,
  `TRULIC2216`, `TRULIC2220`, `TRULIC2221`, `TRULIC6001`, `TRULIC6002` and
  `TRULIC6003` write a row or a definition again. They show `[redacted]` for each value that the guide hides
  there, in the build output, the reports, the guide and the editor. Their fixes
  keep the source. See [ADR-0017](adr/0017-spec-honesty-cuts-and-rejections.md).
  A module constant follows the same rule, and so does a constant whose value
  reads a protected one ([§4.9](#49-module-constants)).
  In a rule, the guide hides each condition, calculation and result that reads a
  protected value, and each pattern of a protected `match` subject. The number in
  `card.Pin == 4711` states as much as the field, so the whole condition shows
  `[redacted]`. A `TRULIC3005` hint and a mutation edit hide the same parts. The
  guide also hides an edit that could disclose a protected result. A row that a survivor suggests shows each value
  as the same row written in a verify block of its function shows it. The
  rejection that the variant raises hides the payload fields that a rejection
  of the function hides. Operators, modes and precisions stay visible.
  A `TRULIC3017` hint in the build output, the job summary and the editor hides
  the same text: it says that an input tells the variant apart, but names no
  input or row, and the editor offers no row. A decision that reads a protected
  value, directly or through a `let`, protects the inputs of its function: an
  `if`, a `?:`, a match subject, pattern or guard, an input of a decision table, or a
  `check` condition. A call
  to such a function protects the inputs of the caller too.
  A generated input can reveal a threshold from a type check.
  The build checks the types of parameters, expressions and claim bindings,
  including nested fields and list elements. It withholds generated inputs
  when a type check or a comparison depends on a protected value.
  A protected value in a rejection payload alone hides that value
  and leaves the input visible.
  In these cases the `TRULIC3005` hint names no input.
  Neither `compile fix` nor the editor adds the row. A
  `forall` claim or a module claim of such a function keeps its verdict, its
  assertion and the outcome of the replay in the build output, the annotations
  and the editor, and shows `[redacted]` in place of each input. The
  build output and the reports keep each failure and its location. This is
  independent of the tag name. An imported tag keeps the protection its declaration specifies.
- Without `redacts`, a tag alone leaves sample values visible. Use fictional data in all examples.

## 10. Standard Library Modules

Trulic provides specific modules to handle complex domain logic safely.

## 10.1 The `Bytes` primitive

`Bytes` holds a small binary VALUE: a digest, a key, a salt, a signature, a
token. It is not a stream and not a file buffer. A rule reads such a value,
compares it, and passes it on; it does not work through it element by element.

**Immutable by construction.** A host array that builds a `Bytes` is COPIED at
the boundary, so a caller that keeps the array and writes to it later cannot
change the value, its equality, or its hash. Every read gives back a read-only
view or a fresh copy, so the type hands out no writable view of a value. "The
host boundary" below states what still reaches the array behind a read-only
view, and which host code the purity gate stops there. An
`extern` implementation therefore takes and returns the value type and never a
`byte[]` (§4.1), which closes argument mutation — a hole the purity gate does
not check.
[ADR-0033](adr/0033-bytes-is-an-immutable-value-type.md) records the decision.

**Equality is by content**, at every depth and in every position (§3.7.5).
There is no ordering: `<` and friends over two `Bytes` are refused as
**TRULIC2117**.

**There is no length cap.** A domain that needs one states it as an alias, and
the check runs at every construction: the parser, the conversion from the base
type, and the host constructor `new Sha256Digest(…)`. `default(Sha256Digest)`
is the one unchecked value, as for every constrained alias (§3.3).

```trulic ignore
type Sha256Digest: Bytes
  check value.Length == 32
    rejects InvalidSha256Digest("a SHA-256 digest is 32 bytes")
```

**Three total constructors**, each taking one literal and validated at compile
time: `Bytes.Empty`, `Bytes.FromHex("…")` (**TRULIC2042** on a bad literal) and
`Bytes.FromString("…")` (UTF-8). Runtime or partial decoding is
`Standard.Encoding.FromHex`, which returns a `Result`.

`Bytes.FromString` encodes strictly. A string UTF-8 cannot represent is one
holding an unpaired surrogate, which `"\uD800"` writes. The argument is a
literal, so **TRULIC2042** refuses it at analysis and names the offending
position, exactly as it refuses `Bytes.FromHex("zz")`. At run time — where
`Standard.Encoding.ToUtf8` takes a value rather than a literal — the same
string is a defect and throws, because the conversion has no rejection channel
to report it through. The alternative is the encoding of a different string,
reported as a success.

**One literal spelling.** A list of byte values in a `Bytes` slot builds one:
`[0x00, 0xff]`. There is no hexadecimal `Bytes` literal — `0xDEADBEEF` on its
own is an `Integer` (§3.1.1).

**The members a `Bytes` carries.** `.Length` gives the byte count; `.get(i)`
gives an `Option<Integer>` in 0..255; `.contains(b)` answers membership; `.take(n)`,
`.drop(n)` and `.Reverse` each give a `Bytes` back and are total — a count at
or below zero and a count past the length both give an answer rather than a
defect. Each of `i`, `b` and `n` is an `Integer`, and a wider number is
refused where it stands: `d.take(1 / 2)` reports **`TRULIC2076`** and a
`Decimal`-typed operand reports **`TRULIC2115`**. Each takes the result of
another, so `d.take(2).Reverse` is a `Bytes`. An alias over `Bytes` carries
the same members, at any chain depth.

**TRULIC2118 refuses the rest.** The rule refuses every other collection or
string intrinsic on a `Bytes` receiver — `map`, `filter`, `sort`, `fold`,
`reduce`, `any`, `all`, `add`, `set`, `FirstOrNone`, `LastOrNone`, `Keys`, `Values`,
`split`, `toLower`, `toUpper` — because a byte string is a value, not a
sequence to work through. It also refuses a member the byte string DOES carry,
spelled with an arity that member does not take. Both spellings are refused:
`d.map` and `d.map(x => x)` alike. An argument of the wrong TYPE is a different
rule and a different code — **`TRULIC2076`** or **`TRULIC2115`**, as the
paragraph above states. A time member on a byte string splits by SPELLING,
because the temporal rule reads a call and nothing else. The call
`d.plus(CalendarDuration.Months(1))` is **TRULIC2111**, which names the types
the member does live on. The parenless `d.plus` is this rule's, and reports
**TRULIC2118**.

**The rule reads a receiver the binder TYPES, and typedness is INHERITED.** A
parameter and an alias chain of any depth are typed at the root, and so is a
field read inside its own shape's `check`, where the receiver is a BARE NAME
and a member on it is spelled as a dotted name rather than a member access.
That root reaches one member per SEGMENT, which is what the emitter can key a
lowering on: `Data.take(1).Reverse` is three nodes with three spans, and
`Data.Reverse.Length` is one three-segment name whose prefix is no node at
all. The narrowing rule does not read a member's argument slot there either.
A lookup on `List<T>` gives `Option<T>`.
Collection callbacks carry the roles in their intrinsic contract: the element,
the fold accumulator and element, or the two reduce elements. A collection result
keeps the receiver, callback result, map key or value, fold accumulator, reduce element, or
declared scalar result that its contract selects. A `let`
or field hop inherits that type. In the `Some(e)` arm of a match on
`xs.get(0)`, the binder refuses `e.sort()` when the element is a `Bytes`.
A call result takes the declared return type of the callee. The binder
also refuses `H(e).sort()` when `H` returns `Bytes`.

The binder types a `?:`, `match`, or decision-table result only when every
branch or row resolves to the same owned type, including nested type arguments.
It reads each match arm and table row in the binding environment established by
that pattern. A `with` expression preserves its base type. Established scalar
and temporal operators preserve their built-in result identity. A list literal
preserves one owned element type or widens only built-in `Integer` and `Decimal`.
An unknown branch or two different owned branch types leave the result untyped.
The roots the binder does not
type include an unowned lambda parameter, a match arm payload over an untyped
subject, and a qualified value with no owned declaration or example. On one of
those, no site is recorded and the rule says nothing: it determines positively
or declines. The emitter writes an unclaimed member name into C# unchanged.
An incomplete argument conversion plan for a known intrinsic stops emission.

```trulic ignore
pure Prefix(digest: Bytes): Bytes {
  return digest.take(4)
}
```

**The host boundary.** `TrulicBytes` gives a host `AsSpan()`, a
`Memory` (`ReadOnlyMemory<byte>`) for an asynchronous API, and `ToArray()` for
a caller that needs its own array. It declares no conversion to or from
`byte[]`: a conversion out would hand back a writable view, and one in would
make an aliasing construction implicit. A read-only view is read-only against
the TYPE SYSTEM, and no runtime type can be more than that: `MemoryMarshal`
and `Unsafe` reach the array behind either view. What stops them is the purity
gate, which bans both in the one host code a Trulic build compiles and checks —
an `extern` implementation. Host code outside that gate defeats the guarantee
deliberately, exactly as it defeats the generated nullable annotations.

## 10.2 Standard.Security Module

Pure cryptographic and hashing functions, each bound to a pure-BCL implementation in `Security.impl.cs` and purity-checked at verify time (ADR-0005). All randomness is provided by the caller.

Functions are organized conceptually but accessed directly under Security:

**Integrity functions**: `Security.Sha256`, `Security.Sha512`, `Security.HmacSha256`, `Security.HmacSha512`

**Password functions**: `Security.Pbkdf2`, `Security.Pbkdf2Bytes`, `Security.VerifyPbkdf2Bytes`. The derivation functions enforce parameter floors as `check` preconditions — salt ≥ 8 bytes and iterations ≥ 100 000, rejecting `SecurityError.WeakSalt` / `SecurityError.WeakIterations` — so a silently-broken derivation is unrepresentable. The floors are minimums, not recommendations; prefer current OWASP guidance. `VerifyPbkdf2Bytes` is deliberately floor-free so hashes stored under legacy parameters remain verifiable.

**Utility functions**: `Security.Crc32` (non-cryptographic)

**Legacy functions**: `Security.Md5`, `Security.Sha1` (INSECURE, legacy only)

**Types**: `HashAlgorithm` union (SHA256, SHA512)

**Return types**: a hash and a tag have a fixed length, so each function returns
the alias `Standard.Digests` states it in — `Sha256Digest`, `Sha512Digest`,
`HmacSha256Tag`, `HmacSha512Tag`, `Md5Digest`, `Sha1Digest`. Each alias carries
one `check` on the byte count, so a wrong-length value cannot be built. Inputs
stay `Bytes`: an input is whatever the caller has, and the derivation functions
already reject a weak salt through `SecurityError`.

A caller of `Security.Sha256` must handle or declare `ExternFault`.
Compare the result with another `Sha256Digest`. To compare it with `Bytes`, use the digest’s `Value` field.

## 10.3 Standard.Encoding Module

Conversions between `Bytes` and `String`: `Encoding.ToHex`/`Encoding.FromHex`, `Encoding.ToBase64`/`Encoding.FromBase64`, `Encoding.ToUtf8`/`Encoding.FromUtf8`.

## 10.4 Domain patterns (`patterns/`)

The standard library supplies host primitives and the types in their signatures (ADR-0015). Pure-Trulic domain modules — Money first — ship as maintained **templates** under `patterns/` instead. Copy `patterns/money.trulic` into your domain, rename the module, and adjust the decision points marked in the file (signedness, remainder rule, minor-unit scale). Copying is a supported distribution mode, not drift risk: the verification travels with the source — the copied file carries its `check`s, verify rows, and allocation-conservation verifies, and your own build discharges them from the moment of copy.

The Money template provides currency-guarded `Add`/`Subtract`/`Multiply` and comparisons (`LessThan`/`GreaterThan` reject `CurrencyMismatch` rather than answering `false`), plus `Allocate`/`AllocateEvenly` — largest-remainder distribution at the minor-unit scale that never loses or invents a unit. There is deliberately no scalar `Divide`: dividing money is almost always allocation.
