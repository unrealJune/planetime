using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Planetime.Server.Map;

/// <summary>The map's style, glyphs and sprites, from the files in Assets/map.</summary>
public sealed partial class MapAssets
{
    private readonly MapOptions _options;
    private readonly string _root;

    public MapAssets(MapOptions options, IHostEnvironment environment)
    {
        _options = options;
        // `dotnet run` has the assets in the project, where edits show at once; a published server has them beside it.
        var inProject = Path.Combine(environment.ContentRootPath, "Assets", "map");
        _root = Directory.Exists(inProject) ? inProject : Path.Combine(AppContext.BaseDirectory, "Assets", "map");
    }

    /// <summary>The style for a theme with the addresses filled in, or null for any other name.</summary>
    public async Task<string?> StyleAsync(string theme, string baseUrl, CancellationToken cancel)
    {
        if (theme is not ("dark" or "light")) return null;
        var style = await File.ReadAllTextAsync(Path.Combine(_root, $"style-{theme}.json"), cancel);
        return style
            .Replace("\"__TILES_MAXZOOM__\"", _options.MaxZoom.ToString(CultureInfo.InvariantCulture))
            .Replace("__TILES_URL__", InString(_options.TilesUrl))
            .Replace("__TILES_ATTRIBUTION__", InString(_options.Attribution))
            .Replace("__BASE__", InString(baseUrl));
    }

    /// <summary>
    /// The glyphs of one range of 256 characters. Ranges nobody drew come back empty: a 404 would make the map
    /// drop the whole label, not just the character. Null means there is no such font or range.
    /// </summary>
    public async Task<byte[]?> GlyphsAsync(string fontStack, string range, CancellationToken cancel)
    {
        if (RangeName().Match(range) is not { Success: true } match) return null;
        var first = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        if (first % 256 != 0 || first > 65280 || match.Groups[2].Value != (first + 255).ToString(CultureInfo.InvariantCulture)) return null;

        // Compared with the names that exist rather than put into a path.
        var fonts = Directory.Exists(Path.Combine(_root, "glyphs")) ? new DirectoryInfo(Path.Combine(_root, "glyphs")).GetDirectories() : [];
        var font = fontStack.Split(',').Select(name => fonts.FirstOrDefault(known => known.Name == name.Trim())).FirstOrDefault(known => known is not null);
        if (font is null) return null;

        var file = Path.Combine(font.FullName, $"{range}.pbf");
        return File.Exists(file) ? await File.ReadAllBytesAsync(file, cancel) : Empty(font.Name, range);
    }

    /// <summary>The path and type of a sprite file, or null.</summary>
    public (string Path, string ContentType)? Sprite(string file)
    {
        if (!SpriteName().IsMatch(file)) return null;
        var path = Path.Combine(_root, "sprites", file);
        return File.Exists(path) ? (path, file.EndsWith(".png", StringComparison.Ordinal) ? "image/png" : "application/json") : null;
    }

    private static string InString(string value) => JsonEncodedText.Encode(value, System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString();

    /// <summary>A glyphs message with one font stack that has a name and a range and no glyphs.</summary>
    private static byte[] Empty(string font, string range)
    {
        static byte[] Field(int number, byte[] value) => [(byte)((number << 3) | 2), (byte)value.Length, .. value];
        return Field(1, [.. Field(1, Encoding.UTF8.GetBytes(font)), .. Field(2, Encoding.UTF8.GetBytes(range))]);
    }

    [GeneratedRegex("^([0-9]{1,5})-([0-9]{1,5})$")]
    private static partial Regex RangeName();

    [GeneratedRegex("^[a-z0-9-]{1,40}(@[23]x)?\\.(json|png)$")]
    private static partial Regex SpriteName();
}
