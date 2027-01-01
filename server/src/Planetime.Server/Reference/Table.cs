using System.IO.Compression;
using System.Reflection;
using System.Text;

namespace Planetime.Server.Reference;

/// <summary>Reads the tab-separated tables embedded in the assembly. tools/reference builds the large ones.</summary>
internal static class Table
{
    public static IEnumerable<string[]> Read(string name)
    {
        using var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"The embedded table {name} is missing.");
        using var stream = name.EndsWith(".gz", StringComparison.Ordinal) ? new GZipStream(resource, CompressionMode.Decompress) : resource;
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length > 0) yield return line.Split('\t');
        }
    }
}
