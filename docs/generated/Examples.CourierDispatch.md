# Module: Examples.CourierDispatch

## Rationale

> Collection work as rule code: pick the nearest free courier, total the
> fleet's distance, and decide whether a zone is staffed.
> 
> Each function uses the member that says what the rule means. The first
> match is `filter`, then `sort`, then `Head`, and the `Option` is matched,
> so an empty list is a case the rule names instead of an index that
> throws. A count is `count(p)`, not `filter(p).Length`. A total is a
> curried `fold` with a seed of the result's type.

## Unions

### `Dispatch`

The outcome of a dispatch: the courier who gets the job, or none.

- **`Assigned`(CourierId: String)**
- **`Unassigned`**

## Shapes

### `Courier`

A courier as the dispatch rule sees one.

| Field | Type | Tags | Description |
|-------|------|------|-------------|
| `Id` | `String` | — | — |
| `DistanceKm` | `Integer` | — | — |
| `Free` | `Boolean` | — | — |

## Functions

### `pure Rider(id: String, distanceKm: Integer, free: Boolean): Courier`

A courier, built from the three fields the rules read. Keeps the verify
rows below short enough to read as claims.

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** no variants

**Verified behaviors:**

- **carries its fields** _[verified]_
  - `(id: "c1", distanceKm: 3, free: true)` == Courier { Id: "c1", DistanceKm: 3, Free: true }

### `pure Assign(couriers: List<Courier>, radiusKm: Integer): Dispatch`

The nearest free courier within the radius, or `Unassigned`.

`Head` gives an `Option`, so the empty case is an arm of the `match`.
`[0]` on the same list throws when nothing qualifies (§3.11), and
`get(0)` gives the same `Option` as `Head` with an index nobody needs.

**Evidence:** 2 outcomes · 2 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2

**Mutation:** 3 variants · 3 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **a free courier outside the radius is skipped** _[verified]_
  - `([Rider("far", 9, true), Rider("near", 2, true)], 5)` == Dispatch.Assigned("near") — inferred: `[Rider("far", 9, true), Rider("near", 2, true)]: List<Courier>`
- **a busy courier inside the radius is skipped** _[verified]_
  - `([Rider("busy", 1, false), Rider("near", 2, true)], 5)` == Dispatch.Assigned("near") — inferred: `[Rider("busy", 1, false), Rider("near", 2, true)]: List<Courier>`
- **the nearest of two that qualify** _[verified]_
  - `([Rider("b", 4, true), Rider("a", 1, true)], 5)` == Dispatch.Assigned("a") — inferred: `[Rider("b", 4, true), Rider("a", 1, true)]: List<Courier>`
- **a courier on the radius qualifies** _[verified]_
  - `([Rider("edge", 5, true)], 5)` == Dispatch.Assigned("edge") — inferred: `[Rider("edge", 5, true)]: List<Courier>`
- **nobody free inside the radius** _[verified]_
  - `([Rider("far", 9, true), Rider("busy", 1, false)], 5)` == Dispatch.Unassigned — inferred: `[Rider("far", 9, true), Rider("busy", 1, false)]: List<Courier>`

### `pure ByDistance(couriers: List<Courier>): List<String>`

The ids of the couriers, nearest first, for the dispatcher's screen.

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** no variants

**Verified behaviors:**

- **nearest first** _[verified]_
  - `[Rider("b", 7, true), Rider("a", 2, false)]` == ["a", "b"] — inferred: `[Rider("b", 7, true), Rider("a", 2, false)]: List<Courier>`

### `pure FleetDistanceKm(couriers: List<Courier>): Integer`

The distance the whole fleet would drive to the pickup, in kilometres.

`fold` takes the seed and then a curried step, `acc => c => …`: the
accumulator first, then the element. The seed `0` takes the result's
type, so the total is an `Integer` from the first step.

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 1 variants · 1 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **sums every distance** _[verified]_
  - `[Rider("a", 2, true), Rider("b", 7, false)]` == 9 — inferred: `[Rider("a", 2, true), Rider("b", 7, false)]: List<Courier>`
- **an empty fleet drives nowhere** _[verified]_
  - `[]` == 0 — inferred: `[]: List<Courier>`

### `pure Staffed(couriers: List<Courier>, radiusKm: Integer): Boolean`

Whether the zone is staffed: some courier is free, and every courier is
within the zone's radius.

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 2 variants · 2 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **a free courier, everyone inside** _[verified]_
  - `([Rider("a", 2, true), Rider("b", 4, false)], 5)` == true — inferred: `[Rider("a", 2, true), Rider("b", 4, false)]: List<Courier>`
- **everyone inside, nobody free** _[verified]_
  - `([Rider("a", 2, false)], 5)` == false — inferred: `[Rider("a", 2, false)]: List<Courier>`
- **a courier on the radius is inside** _[verified]_
  - `([Rider("a", 5, true)], 5)` == true — inferred: `[Rider("a", 5, true)]: List<Courier>`
- **a free courier, one outside** _[verified]_
  - `([Rider("a", 2, true), Rider("b", 8, true)], 5)` == false — inferred: `[Rider("a", 2, true), Rider("b", 8, true)]: List<Courier>`

### `pure MostlyFree(couriers: List<Courier>): Boolean`

Whether more than half the fleet is free.

`count(p)` counts the couriers a predicate holds for, in one pass;
`.Length` is the size of the whole list.

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 1 variants · 1 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **two of three free** _[verified]_
  - `[Rider("a", 1, true), Rider("b", 2, true), Rider("c", 3, false)]` == true — inferred: `[Rider("a", 1, true), Rider("b", 2, true), Rider("c", 3, false)]: List<Courier>`
- **exactly half is not more than half** _[verified]_
  - `[Rider("a", 1, true), Rider("b", 2, false)]` == false — inferred: `[Rider("a", 1, true), Rider("b", 2, false)]: List<Courier>`

## Module evidence

**Evidence:** 2 outcomes · 2 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 7

**Mutation:** 7 variants · 7 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

## Trust

**Totals:** 2 outcomes · 2 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 7; mutation: 7 variants · 7 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

No trust entries.

