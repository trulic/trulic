// ==========================================================================
// PaymentMethod.g.cs
// ==========================================================================
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Runtime;

namespace Snapshot.Unions;

/// <remarks>
/// <para><strong>Variants:</strong></para>
/// <list type="bullet">
///   <item><description><c>Cash</c></description></item>
///   <item><description><c>Card(Last4: string)</c></description></item>
///   <item><description><c>BankTransfer(Iban: string, Reference: string)</c></description></item>
/// </list>
/// </remarks>
public abstract record PaymentMethod
{
    private PaymentMethod() { }

    public sealed record Cash_() : PaymentMethod;
    public sealed record Card_(string Last4) : PaymentMethod;
    public sealed record BankTransfer_(string Iban, string Reference) : PaymentMethod;

    public static readonly PaymentMethod Cash = new Cash_();
    public static PaymentMethod Card(string last4) => new Card_(last4);
    public static PaymentMethod BankTransfer(string iban, string reference) => new BankTransfer_(iban, reference);
}
