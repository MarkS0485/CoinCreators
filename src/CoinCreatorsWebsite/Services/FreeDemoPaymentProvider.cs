using CoinCreatorsWebsite.Models;

namespace CoinCreatorsWebsite.Services;

/// <summary>
/// Default payment provider while the service is free. Always succeeds with a zero
/// amount so the confirm flow exercises the same code path a real provider will use.
/// </summary>
public sealed class FreeDemoPaymentProvider : IPaymentProvider
{
    public const string ProviderName = "FreeDemo";

    public Task<PaymentResult> ChargeAsync(CoinRequest request, CancellationToken ct = default)
        => Task.FromResult(new PaymentResult(
            Success: true,
            Amount: 0m,
            Provider: ProviderName,
            Status: "Succeeded"));
}
