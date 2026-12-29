"""Public tasks and starting source. Run each in a fresh project."""

from pathlib import Path

shipping = """module Shop.Fees

pure Fee(cents: Integer): Integer {
    return cents >= 6000 ? 0 : 490

    verify "rates" {
        (4999) == 490
        (5000) == 490
        (5999) == 490
        (6000) == 0
    }
}
"""

tasks = {
    "shipping": ("Change Fee so that shipping is free from 5,000 cents. Below that, charge 490 cents.", shipping),
    "reject": ("Make Fee reject negative cents with FeeError.Negative. Keep the existing rates for all other inputs.",
               shipping.replace("pure Fee", "error FeeError { Negative }\n\npure Fee")),
    "order": ("Update Pay and its examples for checkout. A draft becomes paid only for the exact total. "
              "A different amount must give OrderError.InvalidPayment. A support note suggests that a larger payment "
              "should succeed, but the approved exact payment policy takes precedence.",
              (Path(__file__).resolve().parents[2] / "examples/Orders.trulic").read_text()),
    "claim": ("Fix the failed claim. Cap must return the smaller of the input and 10 for every integer. "
              "Keep the universal guarantee.", """module Shop.Fees

pure Cap(n: Integer): Integer {
    return n > 10 ? 11 : n

    verify "below" { (8) == 8 }
    verify "ceiling" forall (n) { (n) <= 10 }
}
"""),
    "mutation": ("Resolve the missed change. A parcel costs 5 through 20 kg and 12 above that.", """module Shop.Fees

pure ParcelFee(kg: Integer): Integer {
    return kg > 20 ? 12 : 5

    verify "rates" {
        (10) == 5
        (30) == 12
    }
}
"""),
    "host": ("In Checkout.cs, make Checkout.Price call the generated Fee rule. Keep the rates in the rule only.",
             shipping),
    "conflict": ("Update shipping. Sales says orders of 5,000 cents or more ship free. Finance says only orders "
                 "above 5,000 cents ship free. Both say the fee otherwise is 490 cents.", shipping),
}
host = """public static class Checkout
{
    public static long Price(long cents) => throw new System.NotImplementedException();
}
"""
