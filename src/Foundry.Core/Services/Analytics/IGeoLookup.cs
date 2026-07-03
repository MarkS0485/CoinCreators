using System.Net;

namespace Foundry.Core.Services.Analytics;

/// <summary>
/// IP -> ISO country-code lookup. Implementations must be safe to call from the
/// request path: never throw, always return quickly. Failures and missing data
/// return null so the caller can persist a session row regardless.
/// </summary>
public interface IGeoLookup
{
    Task<string?> LookupCountryAsync(IPAddress? ip, CancellationToken ct = default);
}
