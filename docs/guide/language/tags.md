# Tags: how do I keep a rule out of generated documentation?

A shop can share the name and purpose of its review rule without publishing
its threshold. Put a tag with `redacts` on the function. This example uses a
fictional threshold that is safe to publish.

```trulic emit
module Shop.Review

tag Restricted redacts

/// Decides whether a payment needs manual review.
@Restricted
pure NeedsReview(amount: Integer): Boolean {
    return amount > 5000

    verify "boundary" {
        (5000) == false
        (5001) == true
    }
}
```

Run `trulic compile --docs-source embedded`. Open the generated Markdown for
`Shop.Review`. The function still has a public description. The guide hides
its implementation even when you request source.

## Choose what to protect

Put `@Restricted` on a parameter to hide its value. Put it on the function
to hide the rule. A tag with only `propagates` can track sensitive data
while the documentation still shows the values.

Trulic supplies no default tags. Declare or import each tag, including
`PII` and `Secret`, or the compiler reports `TRULIC2047`. When you upgrade,
add `redacts` to each tag that must hide values. A plain `tag Secret`
leaves the rule visible. Declare `tag Secret redacts` to protect a rule with `@Secret`.

A business decision can use the same `@Restricted` tag.
See `trulic guide decisions`.

Review public comments and examples before you share the output.
A comment can disclose the threshold even if the formula is hidden.

The source file itself still contains the rule. Limit access to the repository
and to any copy of the source.

To check where a sensitive value goes, see `trulic guide governance`.
It shows what happens when a rule copies a private name to a public badge.
