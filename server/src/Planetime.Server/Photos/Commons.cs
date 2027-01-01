using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Planetime.Server.Photos;

/// <summary>A photo this server has chosen for a registration. <c>Id</c> is its page on Wikimedia Commons.</summary>
public sealed record Photo(long Id, string FileUrl, int Width, int Height, string? Author, string License, string? LicenseUrl, string SourceUrl);

/// <summary>Commons could not be asked just now, which is not the same as having no photo.</summary>
public sealed class CommonsUnavailableException(string reason) : Exception(reason);

/// <summary>Finds freely licensed photos of one airframe on Wikimedia Commons.</summary>
public sealed partial class Commons(PhotosOptions options, IHttpClientFactory clients)
{
    public const string ClientName = "commons";
    private const string Wanted = "&prop=imageinfo&iiprop=url%7Cextmetadata%7Csize%7Cmime&iiurlwidth=1280&iiextmetadatafilter=Artist%7CLicense%7CLicenseShortName%7CLicenseUrl%7CImageDescription";

    public async Task<Photo?> FindAsync(string registration, CancellationToken cancel)
    {
        try
        {
            var found = await AskAsync($"&generator=search&gsrsearch=%22{Uri.EscapeDataString(registration)}%22&gsrnamespace=6&gsrlimit=30", cancel);
            return Choose(found, registration, mustMention: true);
        }
        catch (CommonsUnavailableException)
        {
            // Search is the first thing Commons turns off under load. Many airframes have a category of their own, which still works.
            var found = await AskAsync($"&generator=categorymembers&gcmtitle=Category:{Uri.EscapeDataString(registration)}%20(aircraft)&gcmtype=file&gcmlimit=30", cancel);
            return Choose(found, registration, mustMention: false) ?? throw new CommonsUnavailableException("Search is busy and there is no category.");
        }
    }

    private async Task<IReadOnlyList<Page>> AskAsync(string generator, CancellationToken cancel)
    {
        try
        {
            using var response = await clients.CreateClient(ClientName).GetAsync($"{options.ApiUrl}?action=query&format=json&formatversion=2{generator}{Wanted}", cancel);
            if (!response.IsSuccessStatusCode) throw new CommonsUnavailableException($"Commons answered {(int)response.StatusCode}.");
            var answer = await response.Content.ReadFromJsonAsync<Answer>(cancel);
            if (answer?.Error is { } error) throw new CommonsUnavailableException($"Commons refused: {error.Code}.");
            return answer?.Query?.Pages ?? [];
        }
        catch (Exception error) when (error is HttpRequestException or JsonException || (error is TaskCanceledException && !cancel.IsCancellationRequested))
        {
            throw new CommonsUnavailableException($"Commons could not be read: {error.GetType().Name}.");
        }
    }

    /// <summary>The best picture of the whole aircraft: a landscape JPEG, free to show, that says it is this airframe.</summary>
    internal static Photo? Choose(IEnumerable<Page> pages, string registration, bool mustMention)
    {
        var mention = new Regex($"(?<![A-Z0-9-]){Regex.Escape(registration)}(?![A-Z0-9])", RegexOptions.IgnoreCase);
        return pages
            .Where(page => page.ImageInfo is [{ Mime: "image/jpeg", ThumbUrl: not null, DescriptionUrl: not null, Width: >= 640 }, ..])
            .Select(page => (page, image: page.ImageInfo![0]))
            .Select(pair => (pair.page, pair.image, inTitle: mention.IsMatch(pair.page.Title), described: Plain(pair.image.Metadata?.ImageDescription?.Text) ?? ""))
            .Where(c => !mustMention || c.inTitle || mention.IsMatch(c.described))
            .Where(c => Shape(c.image) is >= 1.15 and <= 2.6 && IsFree(c.image.Metadata) && !NotTheAircraft().IsMatch(c.page.Title))
            .OrderByDescending(c => (c.inTitle ? 2 : 0) + (Shape(c.image) is >= 1.3 and <= 1.9 ? 2 : 0) + (c.image.Width >= 1280 ? 1 : 0))
            .ThenByDescending(c => c.page.PageId)
            .Select(c => new Photo(
                c.page.PageId, c.image.ThumbUrl!, c.image.ThumbWidth ?? c.image.Width, c.image.ThumbHeight ?? c.image.Height,
                Plain(c.image.Metadata?.Artist?.Text), Plain(c.image.Metadata?.LicenseShortName?.Text) ?? "Free license", Link(c.image.Metadata?.LicenseUrl?.Text), c.image.DescriptionUrl!))
            .FirstOrDefault();
    }

    private static double Shape(Image image) => (double)image.Width / Math.Max(1, image.Height);

    private static bool IsFree(Metadata? metadata) =>
        metadata?.License?.Text is { } code ? FreeLicense().IsMatch(code) : metadata?.LicenseShortName?.Text is { } name && FreeLicense().IsMatch(name.Replace(' ', '-'));

    private static string? Link(string? url) => url is null ? null : Uri.TryCreate(url.StartsWith("//", StringComparison.Ordinal) ? "https:" + url : url, UriKind.Absolute, out var link) && link.Scheme is "https" or "http" ? link!.AbsoluteUri : null;

    /// <summary>Commons writes authors and descriptions in HTML; the app shows text.</summary>
    internal static string? Plain(string? html)
    {
        if (html is null) return null;
        var text = WebUtility.HtmlDecode(Tags().Replace(Hidden().Replace(html, " "), " "));
        text = Spaces().Replace(text, " ").Trim();
        return text == "" ? null : text.Length <= 300 ? text : text[..299] + "…";
    }

    [GeneratedRegex("cockpit|cabin|interior|seat|lavatory|galley|wreck|crash|accident|engine|logo|diagram|boarding pass", RegexOptions.IgnoreCase)]
    private static partial Regex NotTheAircraft();

    /// <summary>Never NC or ND: this may be shown anywhere.</summary>
    [GeneratedRegex("^(?!.*-n[cd])(cc0|cc-zero|cc-by(-sa)?-[0-9]|pd|public-domain|attribution|gfdl|fal|ogl)", RegexOptions.IgnoreCase)]
    private static partial Regex FreeLicense();

    [GeneratedRegex("<(style|script)[^>]*>.*?</\\1>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Hidden();

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex Tags();

    [GeneratedRegex("\\s+")]
    private static partial Regex Spaces();

    private sealed record Answer(Query? Query, Error? Error);
    private sealed record Query(List<Page>? Pages);
    private sealed record Error(string? Code);

    internal sealed record Page(long PageId, string Title, List<Image>? ImageInfo);

    internal sealed record Image(
        string? Mime, int Width, int Height, string? ThumbUrl, int? ThumbWidth, int? ThumbHeight, string? DescriptionUrl,
        [property: JsonPropertyName("extmetadata")] Metadata? Metadata);

    internal sealed record Metadata(
        [property: JsonPropertyName("Artist")] Value? Artist,
        [property: JsonPropertyName("License")] Value? License,
        [property: JsonPropertyName("LicenseShortName")] Value? LicenseShortName,
        [property: JsonPropertyName("LicenseUrl")] Value? LicenseUrl,
        [property: JsonPropertyName("ImageDescription")] Value? ImageDescription);

    internal sealed record Value([property: JsonPropertyName("value"), JsonConverter(typeof(TextConverter))] string? Text);

    /// <summary>Most values are text, but Commons sends a bare number when one looks like it.</summary>
    private sealed class TextConverter : JsonConverter<string?>
    {
        public override string? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String) return reader.GetString();
            using var other = JsonDocument.ParseValue(ref reader);
            return other.RootElement.ValueKind is JsonValueKind.Number ? other.RootElement.ToString() : null;
        }

        public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options) => throw new NotSupportedException();
    }
}
