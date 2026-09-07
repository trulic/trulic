namespace Trulic.Verification;

/// <summary>
/// What a verification run says about itself when the run's shape, rather
/// than any single result, is the thing a consumer must read. One text per
/// note, so the console verdict and the exported artifact name the same fact
/// in the same words instead of each writing its own prose.
/// </summary>
public static class VerificationRunNotes
{
    /// <summary>
    /// A run that produced no result at all. The tree held modules — the
    /// zero-input gate already refuses one that does not — but no declaration
    /// in it carries a verification, so the suite passes over a run that
    /// measured nothing.
    /// </summary>
    public const string NoRowsEvaluated =
        "0 rows evaluated — no declaration in this tree carries a verification, "
        + "so a passing suite is not evidence";
}
