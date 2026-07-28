# Module: Trulic.Verification.SmtEncodingPolicy

## Rationale

> The #268 proof-encoding contract: which SMT sort family each Trulic
> type name is discharged under. Integer widths share the unbounded Int
> sort; Decimal and Money encode as Real (Money's currency tag rides on
> the Trulic type system, so the day-one encoder reasons about the
> amount only); everything else — strings, shapes, traits, lists — is a
> per-name uninterpreted sort. Alongside it, the #367 equality contract:
> which declared equality (§3.7.5) the encoder expands at an `==` site,
> so an entity compares by its identity projection and a position the
> encoder cannot express refuses instead of discharging.
> The encoder calls the functions generated from this module; widening
> the mapping (datatype encodings for unions, sequence theory for
> lists) means changing this file.

## Unions

### `SmtSort`

The sort families the day-one encoder discharges under.

- **`IntSort`**
- **`RealSort`**
- **`BoolSort`**
- **`Uninterpreted`**

### `TypeDeclKind`

What the visible declarations say about a type name at an equality site.

- **`Undeclared`** — No visible shape or entity declares the name.
- **`ShapeType`**
- **`EntityType`**
- **`Ambiguous`** — Two visible declarations claim the name with differing structure, so the name cannot pin one declared equality.

### `EqualityEncoding`

How the encoder compares two values of a Trulic type (§3.7.5).

- **`ByValue`** — The SMT sort element is the value, so Z3 `=` is exact.
- **`ByFields`** — Expand to the conjunction of every declared field's equality.
- **`ByIdentity`** — Expand to the conjunction of the declared identity fields' equality.
- **`Inexpressible`** — The encoder cannot express this position: refuse the obligation.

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

### `pure EqualityEncodingFor(typeName: String, declared: TypeDeclKind): EqualityEncoding`

Declared equality for a type name at an SMT equality site. A shape
compares field-wise, an entity by its identity projection, and a name no
visible declaration pins refuses.

**Verified behaviors:**

- **Declared equality by declaration kind** _[verified]_
  - `("Order", TypeDeclKind.ShapeType)` == EqualityEncoding.ByFields
  - `("Customer", TypeDeclKind.EntityType)` == EqualityEncoding.ByIdentity
  - `("Order", TypeDeclKind.Ambiguous)` == EqualityEncoding.Inexpressible
  - `("String", TypeDeclKind.Undeclared)` == EqualityEncoding.ByValue
  - `("List", TypeDeclKind.Undeclared)` == EqualityEncoding.Inexpressible

### `pure UndeclaredEquality(typeName: String): EqualityEncoding`

Equality for a name no visible shape or entity declares: the built-in
opaque scalars carry their value in the sort element, everything else
falls to its sort family.

**Verified behaviors:**

- **Opaque scalars compare by value** _[verified]_
  - `"String"` == EqualityEncoding.ByValue
  - `"Uuid"` == EqualityEncoding.ByValue
  - `"Date"` == EqualityEncoding.ByValue
  - `"Time"` == EqualityEncoding.ByValue
  - `"DateTime"` == EqualityEncoding.ByValue
  - `"Duration"` == EqualityEncoding.ByValue
  - `"Byte"` == EqualityEncoding.ByValue
  - `"Bytes"` == EqualityEncoding.ByValue
  - `"Sku"` == EqualityEncoding.ByValue
  - `"Email"` == EqualityEncoding.ByValue
  - `"Quantity"` == EqualityEncoding.ByValue
  - `"Weight"` == EqualityEncoding.ByValue
  - `"Length"` == EqualityEncoding.ByValue
  - `"Volume"` == EqualityEncoding.ByValue
- **Numeric and boolean names reach a primitive sort** _[verified]_
  - `"Integer"` == EqualityEncoding.ByValue
  - `"Decimal"` == EqualityEncoding.ByValue
  - `"Boolean"` == EqualityEncoding.ByValue
  - `"Money"` == EqualityEncoding.ByValue
- **Containers, envelopes, unions and type parameters refuse** _[verified]_
  - `"List"` == EqualityEncoding.Inexpressible
  - `"Map"` == EqualityEncoding.Inexpressible
  - `"Option"` == EqualityEncoding.Inexpressible
  - `"Result"` == EqualityEncoding.Inexpressible
  - `"OrderStatus"` == EqualityEncoding.Inexpressible
  - `"T"` == EqualityEncoding.Inexpressible

### `pure PrimitiveEquality(sort: SmtSort): EqualityEncoding`

A name that reaches a primitive sort carries its value in that sort, so
`=` is exact. A name left on the uninterpreted family is a container,
envelope, union, trait, or type parameter whose declared equality the
encoder has no fields to expand.

**Verified behaviors:**

- **Primitive sorts compare by value** _[verified]_
  - `SmtSort.IntSort` == EqualityEncoding.ByValue
  - `SmtSort.RealSort` == EqualityEncoding.ByValue
  - `SmtSort.BoolSort` == EqualityEncoding.ByValue
  - `SmtSort.Uninterpreted` == EqualityEncoding.Inexpressible

