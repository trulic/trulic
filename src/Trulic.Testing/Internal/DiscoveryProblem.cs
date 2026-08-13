namespace Trulic.Testing.Internal;

/// <summary>
/// Something discovery could not read. <paramref name="Subject"/> names the
/// assembly file or the manifest type; <paramref name="Message"/> says why.
/// Every problem becomes an error node, so a row that went missing is visible
/// rather than absent (ADR-0025).
/// </summary>
internal sealed record DiscoveryProblem(string Subject, string Message);
