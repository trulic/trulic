# Module: Examples.CourierDispatch

[Source file](../../examples/CourierDispatch.trulic)

_Project: `examples`_

## Rationale

> Dispatch rules for a courier fleet. A job goes to the nearest free courier
> within the zone's radius, and of two equally near, to the one listed first.
> A queued job goes to the first free courier in queue order, however far. A
> zone is staffed when some courier is free and every courier is inside its
> radius, and a fleet is mostly free when more than half of it is free. A van
> is loaded from the parcel list in order, and a parcel that does not fit in
> the room left stays behind.

## Scenarios

- a free courier outside the radius does not qualify · `Nearest` · verified
- a busy courier does not qualify, however near · `Nearest` · verified
- the nearer of two that qualify · `Nearest` · verified
- a tie goes to the courier listed first · `Nearest` · verified
- a courier on the radius qualifies · `Nearest` · verified
- a busy courier ahead in the queue is passed over · `FirstInQueue` · verified
- queue order wins over distance · `FirstInQueue` · verified
- nobody free · `FirstInQueue` · verified
- nearest first · `ByDistance` · verified
- capacity and weights cannot be negative · `RoomLeftKg` · verified
- every parcel fits · `RoomLeftKg` · verified
- a parcel too heavy for the room left stays behind · `RoomLeftKg` · verified
- a parcel that fills the room exactly fits · `RoomLeftKg` · verified
- no parcels leave the van empty · `RoomLeftKg` · verified
- a free courier, everyone inside · `Staffed` · verified
- everyone inside, nobody free · `Staffed` · verified
- a courier on the radius is inside · `Staffed` · verified
- a free courier, one outside · `Staffed` · verified
- two of three free · `MostlyFree` · verified
- exactly half is not more than half · `MostlyFree` · verified

**Evidence in this build** · source `c4d4bd6c87c9`

- **Build:** passed
- **Examples:** 24 passed ([Nearest](Examples.CourierDispatch.md#/declarations/function/4e656172657374) 5, [FirstInQueue](Examples.CourierDispatch.md#/declarations/function/4669727374496e5175657565) 3, [ByDistance](Examples.CourierDispatch.md#/declarations/function/427944697374616e6365) 1, [RoomLeftKg](Examples.CourierDispatch.md#/declarations/function/526f6f6d4c6566744b67) 9, [Staffed](Examples.CourierDispatch.md#/declarations/function/53746166666564) 4, [MostlyFree](Examples.CourierDispatch.md#/declarations/function/4d6f73746c7946726565) 2)
- **Claims about all inputs:** none
- **Outcomes:** 10 of 10 with passing evidence (10 by examples: [Nearest](Examples.CourierDispatch.md#/declarations/function/4e656172657374) 2, [FirstInQueue](Examples.CourierDispatch.md#/declarations/function/4669727374496e5175657565) 2, [RoomLeftKg](Examples.CourierDispatch.md#/declarations/function/526f6f6d4c6566744b67) 6)
- **Would we notice a change?** [16 changes](Examples.CourierDispatch.md#/evidence) · 16 detected
- **Assumptions and limits:** none listed in the trust report

## Functions

<a id="/declarations/function/4e656172657374"></a>

### `pure Nearest`(couriers: List\<[Courier](Examples.CourierDispatch.md#/declarations/shape/436f7572696572)\>, radiusKm: `Integer`): [Dispatch](Examples.CourierDispatch.md#/declarations/union/4469737061746368)

The nearest free courier within the radius; of two equally near, the one
listed first. Nobody qualifying leaves the job unassigned.

**Calculations**

- `candidates` = `couriers.filter(c => c.Free && c.DistanceKm <= radiusKm)`

**Rule:** cases of `candidates.min(c => c.DistanceKm)`

| case | result | shown by |
|---|---|---|
| `Some(c)` | `Dispatch.Assigned(c.Id)` | ["a busy courier does not qualify, however near", row 1](Examples.CourierDispatch.md#/functions/Nearest/verify/2/row/1), ["a courier on the radius qualifies", row 1](Examples.CourierDispatch.md#/functions/Nearest/verify/5/row/1), ["a tie goes to the courier listed first", row 1](Examples.CourierDispatch.md#/functions/Nearest/verify/4/row/1), ["the nearer of two that qualify", row 1](Examples.CourierDispatch.md#/functions/Nearest/verify/3/row/1) |
| `None` | `Dispatch.Unassigned` | ["a free courier outside the radius does not qualify", row 1](Examples.CourierDispatch.md#/functions/Nearest/verify/1/row/1) |

**Verified behaviors:**

- **a free courier outside the radius does not qualify** _[verified]_ — listed examples checked
  - <a id="/functions/Nearest/verify/1/row/1"></a>`([CourierAt("far", 9, true)], 5)` == Dispatch.Unassigned — inferred: `[CourierAt("far", 9, true)]: List<Courier>` _[verified]_ — returned a value
- **a busy courier does not qualify, however near** _[verified]_ — listed examples checked
  - <a id="/functions/Nearest/verify/2/row/1"></a>`([CourierAt("busy", 1, false), CourierAt("free", 2, true)], 5)` == Dispatch.Assigned("free") — inferred: `[CourierAt("busy", 1, false), CourierAt("free", 2, true)]: List<Courier>` _[verified]_ — returned a value
- **the nearer of two that qualify** _[verified]_ — listed examples checked
  - <a id="/functions/Nearest/verify/3/row/1"></a>`([CourierAt("b", 4, true), CourierAt("a", 1, true)], 5)` == Dispatch.Assigned("a") — inferred: `[CourierAt("b", 4, true), CourierAt("a", 1, true)]: List<Courier>` _[verified]_ — returned a value
- **a tie goes to the courier listed first** _[verified]_ — listed examples checked
  - <a id="/functions/Nearest/verify/4/row/1"></a>`([CourierAt("a", 3, true), CourierAt("b", 3, true)], 5)` == Dispatch.Assigned("a") — inferred: `[CourierAt("a", 3, true), CourierAt("b", 3, true)]: List<Courier>` _[verified]_ — returned a value
- **a courier on the radius qualifies** _[verified]_ — listed examples checked
  - <a id="/functions/Nearest/verify/5/row/1"></a>`([CourierAt("edge", 5, true)], 5)` == Dispatch.Assigned("edge") — inferred: `[CourierAt("edge", 5, true)]: List<Courier>` _[verified]_ — returned a value

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 2 changes · 2 caught by examples

- `&& -> ||` (occurrence 1) caught by `Examples.CourierDispatch.Nearest` ["a busy courier does not qualify, however near", row 1](Examples.CourierDispatch.md#/functions/Nearest/verify/2/row/1), `Examples.CourierDispatch.Nearest` ["a free courier outside the radius does not qualify", row 1](Examples.CourierDispatch.md#/functions/Nearest/verify/1/row/1)
- `<= -> <` (occurrence 1) caught by `Examples.CourierDispatch.Nearest` ["a courier on the radius qualifies", row 1](Examples.CourierDispatch.md#/functions/Nearest/verify/5/row/1)

<a id="/declarations/function/4669727374496e5175657565"></a>

### `pure FirstInQueue`(queue: List\<[Courier](Examples.CourierDispatch.md#/declarations/shape/436f7572696572)\>): [Dispatch](Examples.CourierDispatch.md#/declarations/union/4469737061746368)

A queued job goes to the first free courier in queue order, however far.

**Rule:** cases of `queue.filter(c => c.Free).FirstOrNone`

| case | result | shown by |
|---|---|---|
| `Some(c)` | `Dispatch.Assigned(c.Id)` | ["a busy courier ahead in the queue is passed over", row 1](Examples.CourierDispatch.md#/functions/FirstInQueue/verify/1/row/1), ["queue order wins over distance", row 1](Examples.CourierDispatch.md#/functions/FirstInQueue/verify/2/row/1) |
| `None` | `Dispatch.Unassigned` | ["nobody free", row 1](Examples.CourierDispatch.md#/functions/FirstInQueue/verify/3/row/1) |

**Verified behaviors:**

- **a busy courier ahead in the queue is passed over** _[verified]_ — listed examples checked
  - <a id="/functions/FirstInQueue/verify/1/row/1"></a>`[CourierAt("busy", 1, false), CourierAt("free", 9, true)]` == Dispatch.Assigned("free") — inferred: `[CourierAt("busy", 1, false), CourierAt("free", 9, true)]: List<Courier>` _[verified]_ — returned a value
- **queue order wins over distance** _[verified]_ — listed examples checked
  - <a id="/functions/FirstInQueue/verify/2/row/1"></a>`[CourierAt("far", 9, true), CourierAt("near", 2, true)]` == Dispatch.Assigned("far") — inferred: `[CourierAt("far", 9, true), CourierAt("near", 2, true)]: List<Courier>` _[verified]_ — returned a value
- **nobody free** _[verified]_ — listed examples checked
  - <a id="/functions/FirstInQueue/verify/3/row/1"></a>`[CourierAt("busy", 1, false)]` == Dispatch.Unassigned — inferred: `[CourierAt("busy", 1, false)]: List<Courier>` _[verified]_ — returned a value

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 1 change · 1 caught by examples

- `queue.filter(c => c.Free).FirstOrNone -> queue.filter(c => c.Free).LastOrNone` (occurrence 1) caught by `Examples.CourierDispatch.FirstInQueue` ["queue order wins over distance", row 1](Examples.CourierDispatch.md#/functions/FirstInQueue/verify/2/row/1)

<a id="/declarations/function/427944697374616e6365"></a>

### `pure ByDistance`(couriers: List\<[Courier](Examples.CourierDispatch.md#/declarations/shape/436f7572696572)\>): `List<String>`

The ids of the couriers, nearest first, for the dispatcher's screen.

**Rule:** `couriers.sort(c => c.DistanceKm).map(c => c.Id)`

**Verified behaviors:**

- **nearest first** _[verified]_ — listed examples checked
  - `[CourierAt("b", 7, true), CourierAt("a", 2, false)]` == ["a", "b"] — inferred: `[CourierAt("b", 7, true), CourierAt("a", 2, false)]: List<Courier>` _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** No changes tested

<a id="/declarations/function/526f6f6d4c6566744b67"></a>

### `pure RoomLeftKg`(capacityKg: `Integer`, parcelsKg: `List<Integer>`): `Integer`

The room left in a van after loading the parcels in list order. A parcel
that does not fit in the room left stays behind, and loading goes on with
the next.

**Rejects:** [LoadError](Examples.CourierDispatch.md#/declarations/error/4c6f61644572726f72)

**Preconditions:**

- `capacityKg >= 0` rejects `LoadError.NegativeCapacity`
- `parcelsKg.all(kg => kg >= 0)` rejects `LoadError.NegativeWeight`

**Rule:** `parcelsKg.fold(capacityKg, (room, kg) => kg <= room ? room - kg : room)`

**Verified behaviors:**

- **capacity and weights cannot be negative** _[verified]_ — listed examples checked
  - <a id="/functions/RoomLeftKg/verify/1/row/1"></a>`(-1, [])` rejects LoadError.NegativeCapacity — inferred: `[]: List<Integer>` _[verified]_ — rejected
  - <a id="/functions/RoomLeftKg/verify/1/row/2"></a>`(0, [0])` == 0 _[verified]_ — returned a value
  - <a id="/functions/RoomLeftKg/verify/1/row/3"></a>`(10, [2, -1])` rejects LoadError.NegativeWeight _[verified]_ — rejected
  - <a id="/functions/RoomLeftKg/verify/1/row/4"></a>`(-1, [-1])` rejects LoadError.NegativeCapacity _[verified]_ — rejected
  - <a id="/functions/RoomLeftKg/verify/1/row/5"></a>`(0, [-9223372036854775808])` rejects LoadError.NegativeWeight _[verified]_ — rejected
- **every parcel fits** _[verified]_ — listed examples checked
  - <a id="/functions/RoomLeftKg/verify/2/row/1"></a>`(10, [3, 4])` == 3 _[verified]_ — returned a value
- **a parcel too heavy for the room left stays behind** _[verified]_ — listed examples checked
  - <a id="/functions/RoomLeftKg/verify/3/row/1"></a>`(10, [6, 5, 4])` == 0 _[verified]_ — returned a value
- **a parcel that fills the room exactly fits** _[verified]_ — listed examples checked
  - <a id="/functions/RoomLeftKg/verify/4/row/1"></a>`(5, [5])` == 0 _[verified]_ — returned a value
- **no parcels leave the van empty** _[verified]_ — listed examples checked
  - `(10, [])` == 10 — inferred: `[]: List<Integer>` _[verified]_ — returned a value

**Generated questions**

Ask the policy owner for the expected result. Each replay shows what the current rule does.

- <a id="/declarations/function/526f6f6d4c6566744b67/questions/CD0988430675152FFEF5F66C85866F72560D15F017663B7785CC9020F278E549"></a>**What should RoomLeftKg do when capacityKg is 0?**
  `RoomLeftKg(0, [3, 4])` returned `0`. Based on ["every parcel fits", row 1](Examples.CourierDispatch.md#/functions/RoomLeftKg/verify/2/row/1).
- <a id="/declarations/function/526f6f6d4c6566744b67/questions/8B3DB05BC73FBF2EE90BDE89D916144D10CB0C84F8B4C5C468D251AB93F72033"></a>**Should RoomLeftKg return a value when capacityKg is -1?**
  `RoomLeftKg(-1, [3, 4])` rejected with `LoadError.NegativeCapacity`. Based on ["every parcel fits", row 1](Examples.CourierDispatch.md#/functions/RoomLeftKg/verify/2/row/1).
- <a id="/declarations/function/526f6f6d4c6566744b67/questions/EEC81070D178B1D70BEB713C179844E31E7F5983EBA66D70B98C5C91F7F475E5"></a>**What should RoomLeftKg do when capacityKg is 1?**
  `RoomLeftKg(1, [3, 4])` returned `1`. Based on ["every parcel fits", row 1](Examples.CourierDispatch.md#/functions/RoomLeftKg/verify/2/row/1).
- <a id="/declarations/function/526f6f6d4c6566744b67/questions/CA9FAEE771DC705162DEBD8A81B1D9CDE0AC82EC82CCC7272747A79527C9072D"></a>**Should RoomLeftKg return a value when capacityKg is -1?**
  `RoomLeftKg(-1, [0])` rejected with `LoadError.NegativeCapacity`. Based on ["capacity and weights cannot be negative", row 2](Examples.CourierDispatch.md#/functions/RoomLeftKg/verify/1/row/2).
- <a id="/declarations/function/526f6f6d4c6566744b67/questions/952DA9984C34931C788FF861AA52E363FD9CADE25F85FF1E662B96AE051C97B9"></a>**What should RoomLeftKg do when capacityKg is 1?**
  `RoomLeftKg(1, [0])` returned `1`. Based on ["capacity and weights cannot be negative", row 2](Examples.CourierDispatch.md#/functions/RoomLeftKg/verify/1/row/2).

**Evidence:** 6 outcomes · 6 by rows · CC 4

**Mutation:** 9 changes · 7 caught by examples · 2 rejected by the compiler

- `check capacityKg >= 0; check parcelsKg.all(kg => kg >= 0) -> check parcelsKg.all(kg => kg >= 0); check capacityKg >= 0` (occurrence 1) caught by `Examples.CourierDispatch.RoomLeftKg` ["capacity and weights cannot be negative", row 4](Examples.CourierDispatch.md#/functions/RoomLeftKg/verify/1/row/4)
- `capacityKg >= 0 -> true` (occurrence 1) caught by `Examples.CourierDispatch.RoomLeftKg` ["capacity and weights cannot be negative", row 1](Examples.CourierDispatch.md#/functions/RoomLeftKg/verify/1/row/1), `Examples.CourierDispatch.RoomLeftKg` ["capacity and weights cannot be negative", row 4](Examples.CourierDispatch.md#/functions/RoomLeftKg/verify/1/row/4)
- `>= -> >` (occurrence 1) caught by `Examples.CourierDispatch.RoomLeftKg` ["capacity and weights cannot be negative", row 2](Examples.CourierDispatch.md#/functions/RoomLeftKg/verify/1/row/2), `Examples.CourierDispatch.RoomLeftKg` ["capacity and weights cannot be negative", row 5](Examples.CourierDispatch.md#/functions/RoomLeftKg/verify/1/row/5)
- `parcelsKg.all(kg => kg >= 0) -> true` (occurrence 1) caught by `Examples.CourierDispatch.RoomLeftKg` ["capacity and weights cannot be negative", row 3](Examples.CourierDispatch.md#/functions/RoomLeftKg/verify/1/row/3)
- `>= -> >` (occurrence 2) caught by `Examples.CourierDispatch.RoomLeftKg` ["capacity and weights cannot be negative", row 2](Examples.CourierDispatch.md#/functions/RoomLeftKg/verify/1/row/2)
- `<= -> <` (occurrence 1) caught by `Examples.CourierDispatch.RoomLeftKg` ["a parcel that fills the room exactly fits", row 1](Examples.CourierDispatch.md#/functions/RoomLeftKg/verify/4/row/1), `Examples.CourierDispatch.RoomLeftKg` ["a parcel too heavy for the room left stays behind", row 1](Examples.CourierDispatch.md#/functions/RoomLeftKg/verify/3/row/1)
- `- -> +` (occurrence 1) caught by `Examples.CourierDispatch.RoomLeftKg` ["a parcel that fills the room exactly fits", row 1](Examples.CourierDispatch.md#/functions/RoomLeftKg/verify/4/row/1), `Examples.CourierDispatch.RoomLeftKg` ["a parcel too heavy for the room left stays behind", row 1](Examples.CourierDispatch.md#/functions/RoomLeftKg/verify/3/row/1), `Examples.CourierDispatch.RoomLeftKg` ["every parcel fits", row 1](Examples.CourierDispatch.md#/functions/RoomLeftKg/verify/2/row/1)

<a id="/declarations/function/53746166666564"></a>

### `pure Staffed`(couriers: List\<[Courier](Examples.CourierDispatch.md#/declarations/shape/436f7572696572)\>, radiusKm: `Integer`): `Boolean`

Whether the zone is staffed: some courier is free, and every courier is
within the zone's radius.

**Rule:** `couriers.any(c => c.Free) && couriers.all(c => c.DistanceKm <= radiusKm)`

**Verified behaviors:**

- **a free courier, everyone inside** _[verified]_ — listed examples checked
  - `([CourierAt("a", 2, true), CourierAt("b", 4, false)], 5)` == true — inferred: `[CourierAt("a", 2, true), CourierAt("b", 4, false)]: List<Courier>` _[verified]_ — returned a value
- **everyone inside, nobody free** _[verified]_ — listed examples checked
  - <a id="/functions/Staffed/verify/2/row/1"></a>`([CourierAt("a", 2, false)], 5)` == false — inferred: `[CourierAt("a", 2, false)]: List<Courier>` _[verified]_ — returned a value
- **a courier on the radius is inside** _[verified]_ — listed examples checked
  - <a id="/functions/Staffed/verify/3/row/1"></a>`([CourierAt("a", 5, true)], 5)` == true — inferred: `[CourierAt("a", 5, true)]: List<Courier>` _[verified]_ — returned a value
- **a free courier, one outside** _[verified]_ — listed examples checked
  - <a id="/functions/Staffed/verify/4/row/1"></a>`([CourierAt("a", 2, true), CourierAt("b", 8, true)], 5)` == false — inferred: `[CourierAt("a", 2, true), CourierAt("b", 8, true)]: List<Courier>` _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 2 changes · 2 caught by examples

- `&& -> ||` (occurrence 1) caught by `Examples.CourierDispatch.Staffed` ["a free courier, one outside", row 1](Examples.CourierDispatch.md#/functions/Staffed/verify/4/row/1), `Examples.CourierDispatch.Staffed` ["everyone inside, nobody free", row 1](Examples.CourierDispatch.md#/functions/Staffed/verify/2/row/1)
- `<= -> <` (occurrence 1) caught by `Examples.CourierDispatch.Staffed` ["a courier on the radius is inside", row 1](Examples.CourierDispatch.md#/functions/Staffed/verify/3/row/1)

<a id="/declarations/function/4d6f73746c7946726565"></a>

### `pure MostlyFree`(couriers: List\<[Courier](Examples.CourierDispatch.md#/declarations/shape/436f7572696572)\>): `Boolean`

Whether more than half the fleet is free.

**Rule:** `couriers.count(c => c.Free) * 2 > couriers.Length`

**Verified behaviors:**

- **two of three free** _[verified]_ — listed examples checked
  - `[CourierAt("a", 1, true), CourierAt("b", 2, true), CourierAt("c", 3, false)]` == true — inferred: `[CourierAt("a", 1, true), CourierAt("b", 2, true), CourierAt("c", 3, false)]: List<Courier>` _[verified]_ — returned a value
- **exactly half is not more than half** _[verified]_ — listed examples checked
  - <a id="/functions/MostlyFree/verify/2/row/1"></a>`[CourierAt("a", 1, true), CourierAt("b", 2, false)]` == false — inferred: `[CourierAt("a", 1, true), CourierAt("b", 2, false)]: List<Courier>` _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 2 changes · 2 caught by examples

- `> -> >=` (occurrence 1) caught by `Examples.CourierDispatch.MostlyFree` ["exactly half is not more than half", row 1](Examples.CourierDispatch.md#/functions/MostlyFree/verify/2/row/1)
- `* -> +` (occurrence 1) caught by `Examples.CourierDispatch.MostlyFree` ["exactly half is not more than half", row 1](Examples.CourierDispatch.md#/functions/MostlyFree/verify/2/row/1)

## Unions

<a id="/declarations/union/4469737061746368"></a>

### `Dispatch`

The outcome of a dispatch: the courier who gets the job, or none.

- **`Assigned`(CourierId: `String`)**
- **`Unassigned`**

## Errors

<a id="/declarations/error/4c6f61644572726f72"></a>

### `LoadError`

- **`NegativeCapacity`**
- **`NegativeWeight`**

## Shapes

<a id="/declarations/shape/436f7572696572"></a>

### `Courier`

A courier as the dispatch rules see one.

| Field | Type |
|-------|------|
| `Id` | `String` |
| `DistanceKm` | `Integer` |
| `Free` | `Boolean` |

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/function/436f75726965724174"></a>

### `private pure CourierAt`(id: `String`, distanceKm: `Integer`, free: `Boolean`): [Courier](Examples.CourierDispatch.md#/declarations/shape/436f7572696572)

A courier at a distance from the pickup, free or busy.

**Rule:** `Courier { Id: id, DistanceKm: distanceKm, Free: free }`

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** No changes tested

## Verification work

- `Examples.CourierDispatch.CourierAt` arguments · routine check · reached the input budget. Distinct inputs 17 of 17, checked 17, excluded 0, lost 0. Evaluator calls 17. Evaluator only. Sources Boundary 9, Draw 8. Independent draws 1. Generator 5, seed withheld.
- `Examples.CourierDispatch.Nearest` arguments · routine check · reached the input budget. Distinct inputs 17 of 17, checked 17, excluded 0, lost 0. Evaluator calls 17. Evaluator only. Sources Example 5, Boundary 11, Draw 1. Independent draws 1. Generator 5, seed withheld.
- `Examples.CourierDispatch.FirstInQueue` arguments · routine check · reached the input budget. Distinct inputs 17 of 17, checked 17, excluded 0, lost 0. Evaluator calls 17. Evaluator only. Sources Example 3, Boundary 13, Draw 1. Independent draws 1. Generator 5, seed withheld.
- `Examples.CourierDispatch.ByDistance` arguments · routine check · reached the input budget. Distinct inputs 17 of 17, checked 17, excluded 0, lost 0. Evaluator calls 17. Evaluator only. Sources Example 1, Boundary 15, Draw 1. Independent draws 1. Generator 5, seed withheld.
- `Examples.CourierDispatch.RoomLeftKg` arguments · routine check · reached the input budget. Distinct inputs 17 of 17, checked 17, excluded 0, lost 0. Evaluator calls 17. Evaluator only. Sources Example 9, Boundary 9, Draw 1. Independent draws 1. Generator 5, seed withheld.
- `Examples.CourierDispatch.Staffed` arguments · routine check · reached the input budget. Distinct inputs 17 of 17, checked 17, excluded 0, lost 0. Evaluator calls 17. Evaluator only. Sources Example 4, Boundary 12, Draw 1. Independent draws 1. Generator 5, seed withheld.
- `Examples.CourierDispatch.MostlyFree` arguments · routine check · reached the input budget. Distinct inputs 17 of 17, checked 17, excluded 0, lost 0. Evaluator calls 17. Evaluator only. Sources Example 2, Boundary 14, Draw 1. Independent draws 1. Generator 5, seed withheld.
- Exploration · questions 7, failures 0, unresolved 7.
- Inputs from the budget 119. Evaluator calls 119, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 10 outcomes · 10 by rows · CC 12

**Mutation:** 16 changes · 14 caught by examples · 2 rejected by the compiler

## Trust

No trust entries.

