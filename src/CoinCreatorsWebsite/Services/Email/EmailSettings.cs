namespace CoinCreatorsWebsite.Services.Email;

// Bind to "Email" section in appsettings.json (and override via user-secrets / env vars).
// For ProtonMail SMTP submission (paid feature, no Bridge):
//   Host        = smtp.protonmail.ch
//   Port        = 587 (StartTls) or 465 (SslOnConnect)
//   Username    = your full email address
//   Password    = an SMTP token (NOT your login password) generated in Proton settings
//   FromAddress = the email address authorised on the SMTP token
//
// Copied from TSGBWebsite's proven MailKit sender and renamespaced for CoinCreators.
// NOTE: unlike TSGBWebsite we deliberately do NOT commit the SMTP token — the committed
// appsettings carry an empty Password + LogOnly:true; the real token lives only in the
// gitignored appsettings.Production.json / user-secrets / env.
public class EmailSettings
{
    public const string SectionName = "Email";

    public string Host { get; set; } = "smtp.protonmail.ch";
    public int Port { get; set; } = 587;

    public string FromAddress { get; set; } = "";
    public string FromName    { get; set; } = "CoinGen";

    public string Username { get; set; } = "";
    public string Password { get; set; } = "";

    // 587 -> StartTls. 465 -> SslOnConnect.
    public bool UseStartTls { get; set; } = true;

    // When true, log instead of actually sending (useful for local dev with no Proton token).
    public bool LogOnly { get; set; } = false;
}
