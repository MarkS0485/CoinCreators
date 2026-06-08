using CoinCreatorsWebsite.Models;

namespace CoinCreatorsWebsite.Services;

/// <summary>Result of a charge attempt by an <see cref="IPaymentProvider"/>.</summary>
public record PaymentResult(bool Success, decimal Amount, string Provider, string Status);

/// <summary>
/// Payment seam. The confirm flow always calls this, so wiring a real provider
/// (Stripe, etc.) later is a single DI swap plus filling in <see cref="PaymentRecord"/>.
/// </summary>
public interface IPaymentProvider
{
    Task<PaymentResult> ChargeAsync(CoinRequest request, CancellationToken ct = default);
}
