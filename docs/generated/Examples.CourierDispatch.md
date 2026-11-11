# Module: Examples.CourierDispatch

_Numeric model: `exact-rational-v1` (language reference §4.8)._

## Rationale

> Dispatch rules for a courier fleet. A job goes to the nearest free courier
> within the zone's radius, and of two equally near, to the one listed first.
> A queued job goes to the first free courier in queue order, however far. A
> zone is staffed when some courier is free and every courier is inside its
> radius, and a fleet is mostly free when more than half of it is free. A van
> is loaded from the parcel list in order, and a parcel that does not fit in
> the room left stays behind.

## Unions

### `Dispatch`

The outcome of a dispatch: the courier who gets the job, or none.

- **`Assigned`(CourierId: String)**
- **`Unassigned`**

## Shapes

### `Courier`

A courier as the dispatch rules see one.

| Field | Type | Tags | Description |
|-------|------|------|-------------|
| `Id` | `String` | — | — |
| `DistanceKm` | `Integer` | — | — |
| `Free` | `Boolean` | — | — |

## Functions

### `pure Nearest(couriers: List<Courier>, radiusKm: Integer): Dispatch`

The nearest free courier within the radius; of two equally near, the one
listed first. Nobody qualifying leaves the job unassigned.

**Evidence:** 2 outcomes · 2 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2

**Mutation:** 2 variants · 2 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **a free courier outside the radius does not qualify** _[verified]_
  - `([CourierAt("far", 9, true)], 5)` == Dispatch.Unassigned — inferred: `[CourierAt("far", 9, true)]: List<Courier>`
- **a busy courier does not qualify, however near** _[verified]_
  - `([CourierAt("busy", 1, false), CourierAt("free", 2, true)], 5)` == Dispatch.Assigned("free") — inferred: `[CourierAt("busy", 1, false), CourierAt("free", 2, true)]: List<Courier>`
- **the nearer of two that qualify** _[verified]_
  - `([CourierAt("b", 4, true), CourierAt("a", 1, true)], 5)` == Dispatch.Assigned("a") — inferred: `[CourierAt("b", 4, true), CourierAt("a", 1, true)]: List<Courier>`
- **a tie goes to the courier listed first** _[verified]_
  - `([CourierAt("a", 3, true), CourierAt("b", 3, true)], 5)` == Dispatch.Assigned("a") — inferred: `[CourierAt("a", 3, true), CourierAt("b", 3, true)]: List<Courier>`
- **a courier on the radius qualifies** _[verified]_
  - `([CourierAt("edge", 5, true)], 5)` == Dispatch.Assigned("edge") — inferred: `[CourierAt("edge", 5, true)]: List<Courier>`

### `pure FirstInQueue(queue: List<Courier>): Dispatch`

A queued job goes to the first free courier in queue order, however far.

**Evidence:** 2 outcomes · 2 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2

**Mutation:** 1 variants · 1 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **a busy courier ahead in the queue is passed over** _[verified]_
  - `[CourierAt("busy", 1, false), CourierAt("free", 9, true)]` == Dispatch.Assigned("free") — inferred: `[CourierAt("busy", 1, false), CourierAt("free", 9, true)]: List<Courier>`
- **queue order wins over distance** _[verified]_
  - `[CourierAt("far", 9, true), CourierAt("near", 2, true)]` == Dispatch.Assigned("far") — inferred: `[CourierAt("far", 9, true), CourierAt("near", 2, true)]: List<Courier>`
- **nobody free** _[verified]_
  - `[CourierAt("busy", 1, false)]` == Dispatch.Unassigned — inferred: `[CourierAt("busy", 1, false)]: List<Courier>`

### `pure ByDistance(couriers: List<Courier>): List<String>`

The ids of the couriers, nearest first, for the dispatcher's screen.

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** no variants

**Verified behaviors:**

- **nearest first** _[verified]_
  - `[CourierAt("b", 7, true), CourierAt("a", 2, false)]` == ["a", "b"] — inferred: `[CourierAt("b", 7, true), CourierAt("a", 2, false)]: List<Courier>`

### `pure RoomLeftKg(capacityKg: Integer, parcelsKg: List<Integer>): Integer`

The room left in a van after loading the parcels in list order. A parcel
that does not fit in the room left stays behind, and loading goes on with
the next.

**Evidence:** 2 outcomes · 2 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2

**Mutation:** 2 variants · 2 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **every parcel fits** _[verified]_
  - `(10, [3, 4])` == 3
- **a parcel too heavy for the room left stays behind** _[verified]_
  - `(10, [6, 5, 4])` == 0
- **a parcel that fills the room exactly fits** _[verified]_
  - `(5, [5])` == 0
- **no parcels leave the van empty** _[verified]_
  - `(10, [])` == 10 — inferred: `[]: List<Integer>`

### `pure Staffed(couriers: List<Courier>, radiusKm: Integer): Boolean`

Whether the zone is staffed: some courier is free, and every courier is
within the zone's radius.

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 2 variants · 2 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **a free courier, everyone inside** _[verified]_
  - `([CourierAt("a", 2, true), CourierAt("b", 4, false)], 5)` == true — inferred: `[CourierAt("a", 2, true), CourierAt("b", 4, false)]: List<Courier>`
- **everyone inside, nobody free** _[verified]_
  - `([CourierAt("a", 2, false)], 5)` == false — inferred: `[CourierAt("a", 2, false)]: List<Courier>`
- **a courier on the radius is inside** _[verified]_
  - `([CourierAt("a", 5, true)], 5)` == true — inferred: `[CourierAt("a", 5, true)]: List<Courier>`
- **a free courier, one outside** _[verified]_
  - `([CourierAt("a", 2, true), CourierAt("b", 8, true)], 5)` == false — inferred: `[CourierAt("a", 2, true), CourierAt("b", 8, true)]: List<Courier>`

### `pure MostlyFree(couriers: List<Courier>): Boolean`

Whether more than half the fleet is free.

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 1 variants · 1 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **two of three free** _[verified]_
  - `[CourierAt("a", 1, true), CourierAt("b", 2, true), CourierAt("c", 3, false)]` == true — inferred: `[CourierAt("a", 1, true), CourierAt("b", 2, true), CourierAt("c", 3, false)]: List<Courier>`
- **exactly half is not more than half** _[verified]_
  - `[CourierAt("a", 1, true), CourierAt("b", 2, false)]` == false — inferred: `[CourierAt("a", 1, true), CourierAt("b", 2, false)]: List<Courier>`

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

### `private pure CourierAt(id: String, distanceKm: Integer, free: Boolean): Courier`

A courier at a distance from the pickup, free or busy.

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** no variants

## Module evidence

**Evidence:** 6 outcomes · 6 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 10

**Mutation:** 8 variants · 8 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

## Trust

**Totals:** 6 outcomes · 6 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 10; mutation: 8 variants · 8 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

No trust entries.

