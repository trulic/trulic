# Module: SmtEncodingPolicy

_Emit namespace: `Trulic.Verification.SmtEncodingPolicy`_

## Rationale

> The #268 proof-encoding contract: which SMT sort family each Trulic
> type name is discharged under. Integer widths share the unbounded Int
> sort; Decimal and Money encode as Real (Money's currency tag rides on
> the Trulic type system, so the day-one encoder reasons about the
> amount only); everything else — strings, shapes, traits, lists — is a
> per-name uninterpreted sort reasoned about by structural equality.
> The encoder calls the function generated from this module; widening
> the mapping (datatype encodings for unions, sequence theory for
> lists) means changing this file.

## Unions

### `SmtSort`

The sort families the day-one encoder discharges under.

- **`IntSort`**
- **`RealSort`**
- **`BoolSort`**
- **`Uninterpreted`**

## Functions

### `pure SortFamily(typeName: String): SmtSort`

Sort family for a Trulic type name.

**Verified behaviors:**

- **Sort classification** _[verified]_
  - `"Integer"` == SmtSort.IntSort
  - `"Int32"` == SmtSort.IntSort
  - `"Int64"` == SmtSort.IntSort
  - `"Boolean"` == SmtSort.BoolSort
  - `"Decimal"` == SmtSort.RealSort
  - `"Money"` == SmtSort.RealSort
  - `"String"` == SmtSort.Uninterpreted
  - `"Invoice"` == SmtSort.Uninterpreted

