using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

namespace Planetime.Server.Liveries;

/// <summary>A drawing of one airframe. <c>Id</c> is its registration in lower case, which is also its address at the source.</summary>
public sealed record Livery(string Id, string? Name, bool Special, string ImageUrl, int Width, int Height, string SourceUrl);

/// <summary>Reads the page that everylivery.com has for each aircraft. There is no API, so this knows as little about the page as it can.</summary>
public static partial class EveryLivery
{
    public const string Credit = "everylivery.com";

    /// <summary>The drawing on a page. Null when there is none, and when the page isn't what it used to be.</summary>
    /// <param name="html">The page.</param>
    /// <param name="registration">Whose page it should be.</param>
    /// <param name="page">Its address.</param>
    /// <param name="understood">False when the page doesn't look like one of theirs any more.</param>
    public static Livery? Read(string html, string registration, Uri page, out bool understood)
    {
        understood = false;
        if (Article().Match(html) is not { Success: true } article) return null;
        var text = article.Groups["body"].Value;
        if (Heading().Match(text) is not { Success: true } heading || Plain(heading.Groups["text"].Value) != registration) return null;
        // Not drawn yet: a gray outline of the type.
        if (article.Groups["class"].Value.Split(' ').Contains("absent"))
        {
            understood = true;
            return null;
        }
        if (Painted().Match(text) is not { Success: true } painted || Drawing().Match(text) is not { Success: true } drawing) return null;
        // In bold they say that this isn't what it looks like now.
        if (painted.Groups["text"].Value.Contains("<strong", StringComparison.OrdinalIgnoreCase))
        {
            understood = true;
            return null;
        }

        if (Number(drawing.Value, "width") is not { } width || Number(drawing.Value, "height") is not { } height || Attribute(drawing.Value, "src") is not { } source) return null;
        // The large one is up to 6,000 wide. They have one for phones, which is plenty here.
        if (Small().Match(text) is { Success: true } small && int.Parse(small.Groups["width"].Value, CultureInfo.InvariantCulture) is > 0 and var narrow && narrow < width)
        {
            (source, width, height) = (small.Groups["url"].Value, narrow, (int)Math.Round((double)height * narrow / width));
        }
        // Only ever from the same place as the page.
        if (!Uri.TryCreate(page, WebUtility.HtmlDecode(source), out var image) || image.Scheme != page.Scheme || image.Authority != page.Authority || !image.AbsolutePath.StartsWith("/img/", StringComparison.Ordinal)) return null;

        understood = true;
        var (name, special) = Name(Plain(painted.Groups["text"].Value));
        return new Livery(registration.ToLowerInvariant(), name, special, image.AbsoluteUri, width, height, page.AbsoluteUri);
    }

    /// <summary>
    /// "Team USA livery." is Team USA. "Current livery." is what the airline paints on all of them, and has no name. What may
    /// follow is worth telling, but doesn't make it a special one: "Current livery, 2021 World Champions emblem."
    /// </summary>
    internal static (string? Name, bool Special) Name(string text)
    {
        text = text.TrimEnd('.', ' ');
        if (Usual().Match(text) is { Success: true } usual)
        {
            var more = WithoutLivery(usual.Groups["more"].Value);
            if (usual.Groups["which"].Value.Equals("Previous", StringComparison.OrdinalIgnoreCase)) return (more == "" ? "Previous livery" : $"Previous livery, {more}", false);
            return (more == "" ? null : char.ToUpperInvariant(more[0]) + more[1..], false);
        }
        var name = WithoutLivery(text);
        return name == "" ? (null, false) : (name, true);
    }

    private static string WithoutLivery(string text) => text.EndsWith(" livery", StringComparison.OrdinalIgnoreCase) ? text[..^" livery".Length].TrimEnd() : text.Trim();

    private static string Plain(string html) => Spaces().Replace(WebUtility.HtmlDecode(Tags().Replace(html, "")), " ").Trim();

    private static string? Attribute(string tag, string name) => Regex.Match(tag, $"\\s{name}=\"(?<value>[^\"]+)\"") is { Success: true } match ? match.Groups["value"].Value : null;

    private static int? Number(string tag, string name) => int.TryParse(Attribute(tag, name), NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number is > 0 and < 20_000 ? number : null;

    [GeneratedRegex("<article\\s[^>]*class=\"(?<class>[^\"]*\\bfiche\\b[^\"]*)\"[^>]*>(?<body>.*?)</article>", RegexOptions.Singleline)]
    private static partial Regex Article();

    [GeneratedRegex("<h1[^>]*>(?<text>.*?)</h1>", RegexOptions.Singleline)]
    private static partial Regex Heading();

    /// <summary>The line below the airline and the type.</summary>
    [GeneratedRegex("<br\\s*/?>\\s*<span[^>]*>(?<text>.*?)</span>", RegexOptions.Singleline)]
    private static partial Regex Painted();

    [GeneratedRegex("<img\\s[^>]*class=\"grand\"[^>]*>", RegexOptions.Singleline)]
    private static partial Regex Drawing();

    [GeneratedRegex("<source\\s[^>]*srcset=\"(?<url>[^\"\\s,]+-(?<width>[0-9]{3,4})\\.webp[^\"\\s,]*)\"", RegexOptions.Singleline)]
    private static partial Regex Small();

    [GeneratedRegex("^(?<which>Current|Previous)( livery)?(, (?<more>.+))?$", RegexOptions.IgnoreCase)]
    private static partial Regex Usual();

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex Tags();

    [GeneratedRegex("\\s+")]
    private static partial Regex Spaces();
}
