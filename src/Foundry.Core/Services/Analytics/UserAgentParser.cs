using System.Text.RegularExpressions;

namespace Foundry.Core.Services.Analytics;

/// <summary>
/// Tiny dependency-free User-Agent parser. Just enough to bucket sessions
/// by browser / OS / device class for the admin dashboards  -  not a substitute
/// for a real library, but avoids pulling in UAParser/UAParser.Core just for
/// the analytics page.
/// </summary>
public static class UserAgentParser
{
    public record Parsed(string Browser, string BrowserVersion, string Os, string OsVersion, string Device, bool IsBot);

    private static readonly Regex BotRx = new(@"(bot|crawl|spider|slurp|bingpreview|facebookexternalhit|headlesschrome|phantomjs|wget|curl|httpclient|axios|python-requests|java/|libwww)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static Parsed Parse(string? ua)
    {
        if (string.IsNullOrWhiteSpace(ua))
            return new Parsed("Unknown", "", "Unknown", "", "Unknown", false);

        var isBot = BotRx.IsMatch(ua);

        // Browser  -  order matters: Edge before Chrome, OPR before Chrome.
        var (browser, browserVer) = First(ua,
            ("Edg",     @"Edg/([\d.]+)"),
            ("OPR",     @"OPR/([\d.]+)"),
            ("Opera",   @"Opera/([\d.]+)"),
            ("Firefox", @"Firefox/([\d.]+)"),
            ("Chrome",  @"Chrome/([\d.]+)"),
            ("Safari",  @"Version/([\d.]+).*Safari"),
            ("IE",      @"MSIE ([\d.]+)"),
            ("IE",      @"Trident/.*rv:([\d.]+)")
        );

        // OS
        var (os, osVer) = First(ua,
            ("Windows", @"Windows NT ([\d.]+)"),
            ("macOS",   @"Mac OS X ([\d_\.]+)"),
            ("iOS",     @"iPhone OS ([\d_\.]+)"),
            ("iPadOS",  @"iPad.*OS ([\d_\.]+)"),
            ("Android", @"Android ([\d.]+)"),
            ("Linux",   @"(Linux)")
        );

        // Device class
        string device = isBot ? "Bot"
            : Regex.IsMatch(ua, @"iPad|Tablet", RegexOptions.IgnoreCase) ? "Tablet"
            : Regex.IsMatch(ua, @"Mobile|Android|iPhone", RegexOptions.IgnoreCase) ? "Mobile"
            : "Desktop";

        return new Parsed(
            Browser: browser ?? "Unknown",
            BrowserVersion: (browserVer ?? "").Replace('_', '.'),
            Os: os ?? "Unknown",
            OsVersion: (osVer ?? "").Replace('_', '.'),
            Device: device,
            IsBot: isBot);
    }

    private static (string? name, string? version) First(string ua, params (string Name, string Pattern)[] entries)
    {
        foreach (var (name, pattern) in entries)
        {
            var m = Regex.Match(ua, pattern);
            if (m.Success)
                return (name, m.Groups.Count > 1 ? m.Groups[1].Value : "");
        }
        return (null, null);
    }
}
