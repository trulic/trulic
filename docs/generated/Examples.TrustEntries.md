# Module: Examples.TrustEntries

## Rationale

> One declaration per kind of trust entry (#1047) that a module of
> examples can show, so the committed docs render each in this module's
> Trust section. The extern-reached kind needs an extern module; the
> examples corpus is built without the stdlib, so the stdlib externs show
> it instead, in the HTML page's extern justifications.

## Functions

### `pure Half(amount: Decimal): Decimal`

Half of an amount. Z3 does not prove claims over Decimal division, so
the claim below is sampled: evidence, not proof.

**Obligations:** Happy paths 1/1

**Verified behaviors:**

- **halves** _[verified]_
  - `4.00` == 2.00
  - `0.00` == 0.00

**Forall claims:**

- **never grows a non-negative amount** _[sampled(90)]_ — `forall (amount) where amount >= 0.0`
  - `amount` <= amount

### `pure Greeting(name: String): String`

A greeting. Z3 cannot see through `toUpper`, and the sampler draws no raw
`String`, so the claim below is refused and stays unanswered.

**Obligations:** Happy paths 1/1

**Verified behaviors:**

- **greets** _[verified]_
  - `"Ada"` == "Hello, ADA"
  - `"ada"` == "Hello, ADA"

**Forall claims:**

- **is never empty** _[refused]_ — `forall (name)`
  - `name` != ""

### `contextual IsPastDeadline(deadline: Instant): Boolean`

Whether a moment is past a deadline. The first block leaves `Moment` to
the canonical default the verification run supplies; the second states it.

**Obligations:** Happy paths 1/1

**Uses capabilities:** `Moment`

**Verified behaviors:**

- **against the run's clock** _[verified]_
  - `"2000-01-01T00:00:00Z"` == true
- **the deadline itself is not past** _[verified]_
  - `("2026-03-01T00:00:00Z", moment: "2026-03-01T00:00:00Z")` == false

## Trust

| Kind | Declaration | Rests on | Reason |
|------|-------------|----------|--------|
| refused | `Greeting` | `is never empty` | `toUpper` is refused: `String` is an uninterpreted sort and no case-mapping axioms exist, so the encoder could only relate two mappings when their inputs are already equal — which refuses the very merge the member exists for (ADR-0028); the sampler did not answer either: binding `name` is `String`; raw String is not in the day-one generator set (#279) |
| sampled | `Half` | `never grows a non-negative amount` | held on 90 sampled case(s); Z3 refused to prove it: `/` over Decimal is refused unless the operands are statically exact |
| contextual default | `IsPastDeadline` | `against the run's clock` | a row observes the canonical Moment default |

