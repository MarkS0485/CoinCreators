namespace CoinCreatorsWebsite.Services.Email;

/// <summary>
/// Application-facing email API. Implementation also bridges to ASP.NET Identity's
/// IEmailSender so confirmation / reset / 2FA emails route through the same SMTP.
/// </summary>
public interface IEmailService
{
    Task SendAsync(string to, string subject, string htmlBody, string? plainText = null, CancellationToken ct = default);
    Task SendAsync(IEnumerable<string> to, string subject, string htmlBody, string? plainText = null, CancellationToken ct = default);

    /// <summary>
    /// Full-fat send for callers that need attachments or custom headers
    /// (e.g. newsletter campaigns wanting List-Unsubscribe / List-Unsubscribe-Post).
    /// </summary>
    Task SendAsync(EmailMessage message, CancellationToken ct = default);
}

/// <summary>
/// Carrier object for richer sends. Most callers should use the simple
/// <see cref="IEmailService.SendAsync(string,string,string,string?,CancellationToken)"/>
/// overload; this exists for campaigns and any future code that
/// needs attachments or RFC headers.
/// </summary>
public sealed class EmailMessage
{
    public required IEnumerable<string> To { get; init; }
    public required string Subject { get; init; }
    public required string HtmlBody { get; init; }
    public string? PlainText { get; init; }

    /// <summary>Optional in-memory attachments. Leave null/empty for no attachments.</summary>
    public IReadOnlyList<EmailAttachment>? Attachments { get; init; }

    /// <summary>Optional extra RFC 5322 headers (e.g. List-Unsubscribe).</summary>
    public IReadOnlyDictionary<string, string>? Headers { get; init; }
}

public sealed record EmailAttachment(string FileName, string ContentType, byte[] Data);
