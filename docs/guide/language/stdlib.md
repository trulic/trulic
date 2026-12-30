# Standard library: how do I read a binary label?

A printer puts the two bytes for HI at the start of each label. A short
label or a different prefix fails the check. The rest of the label can vary.

```trulic emit
module Shop.Labels

pure HasHeader(label: Bytes): Boolean {
    return label.take(2) == Bytes.FromHex("4849")

    verify "the first two bytes spell HI" {
        (Bytes.Empty) == false
        ([0x48]) == false
        (Bytes.FromString("HI")) == true
        ([0x48, 0x49, 0x01]) == true
        ([0x49, 0x48]) == false
    }
}
```

## Use the built-in byte value

`Bytes` needs no import. It holds an immutable value. Equality compares
the contents. `take(2)` gives the available bytes even if there are fewer
than two. To inspect one position, use `label.get(0)`. It gives `None` for
an empty label and `Some(72)` for a label that starts with H.

Use `Bytes.FromHex("4849")` for a literal or `Bytes.FromString("HI")` for
the UTF-8 bytes of a literal. For text that arrives at run time, use a
decoder that can report bad input.

## Import a library operation

The standard library consists of ordinary modules. A project must have
the module available before an `import` can select its functions.

| Module | What it supplies |
|---|---|
| `Standard.Encoding` | Conversions between bytes and hex, Base64 or UTF-8 text |
| `Standard.Digests` | Types that check the length of a digest or tag |
| `Standard.Security` | Operations that compute or check a digest or tag |

To try the encoding module in a starter project, copy `Encoding.trulic`
and `Encoding.impl.cs` together from the Trulic source tree's `stdlib`
folder into `domain/`. Run `trulic compile fix` to format your copies.

Add `import Standard.Encoding { ToHex }` after `module Shop.Labels` in the label file.
Append this function to the label module.

```trulic ignore
pure PrintLabel(data: Bytes): String
    rejects ExternFault
{
    return ToHex(data)

    verify "lowercase hex" { ([0x0a, 0xff]) == "0aff" }
}
```

Run `trulic compile`. The new row checks the leading zero and lowercase
letters. Exploration skips the host call, so keep concrete examples. `ToHex` has an external implementation. Its wrapper can report
`ExternFault.Unexpected`. The caller passes that refusal on. Remove
`rejects ExternFault` to see `TRULIC2027`, then restore it.

For the other direction, `FromHex` can report an odd length or an invalid
character through `EncodingError`. Import the function and the error type
when the rule needs to decode a customer's text.

## Start from a domain pattern

The Trulic source tree also includes `patterns/money.trulic`. Copy it
into your domain, rename `Patterns.Money` to your module name and keep
the verification blocks. Run `trulic compile fix` and `trulic compile`.

- `Add` and `LessThan` require matching currencies. A comparison of USD
  with EUR rejects with `MoneyError.CurrencyMismatch`.
- `Allocate` splits a total by weight. It rounds shares down to cents and
  gives leftover cents to the largest remainders. An earlier share wins a tie.
- `AllocateEvenly` gives each part the same weight. It accepts 1 to 100 parts.

Review the choices marked `DECISION` before adoption. The template permits
negative amounts and requires totals in whole cents for allocation. If
you change the minor unit, update the scale, the increment and the checks
together. Test a tie and a refund as well as the sum of the parts.
