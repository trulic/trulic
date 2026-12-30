# Explain what Trulic checked

Lead with the case a reviewer needs to decide. Keep the technical term in the details so an author can find the [definition](../../CONTEXT.md).

| Reader question | Suggested label | Meaning and technical term |
|---|---|---|
| Did the listed cases pass? | Examples | A verified example gave the expected result for those inputs. |
| Did both routes run? | Branch coverage | A branch can run even if its example fails. |
| Which outcomes have support? | Outcomes | Outcome coverage distinguishes a passed check from a failed check or an outcome no check reached. |
| Does this hold for all eligible inputs? | Claims about all inputs | A proof covers the stated scope and assumptions of a `forall` claim. |
| Would we notice a change? | Missed change | Mutation analysis tries a small edit on a copy of the rule. The checks can miss the edit even when no difference in behaviour is known. |
| What other cases did Trulic try? | Exploration | Exploration tries extra inputs or histories. A search can end before it finds a difference. |
| What does the result depend on? | Assumptions and limits | The trust report lists dependencies and limits that can remain after a successful build. |

Use the [verification results](../guide/language/verification.md) with their scope. A sample covers the inputs checked for a claim. A failed claim has a counterexample. A refused check gives no verdict. An unverified claim lacks the required verification and fails the build by default. Neither label tells you that the rule rejected a payment.

When Trulic confirms a difference, name the input if disclosure permits. Ask the policy owner for the expected result. Label the current result as an observation. Keep a draft blank even when the current rule gives a definite answer.
