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

A tag on a parameter protects that value. A tag on the function protects the
rule. Review public comments and other examples before you share the output.
A comment can disclose the threshold even if the formula is hidden.

The source file itself still contains the rule. Limit access to the repository
and to any copy of the source.
