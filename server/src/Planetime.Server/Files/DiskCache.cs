namespace Planetime.Server.Files;

/// <summary>A directory of small files with a size limit: when it is full, what was used longest ago goes first.</summary>
public sealed class DiskCache(string directory, long maxBytes, TimeProvider clock)
{
    private readonly Lock _gate = new();
    private long? _size;

    /// <summary>The path of a file younger than <paramref name="maxAge"/>, or null.</summary>
    public string? Find(string name, TimeSpan maxAge)
    {
        var path = PathOf(name);
        var now = clock.GetUtcNow().UtcDateTime;
        try
        {
            if (!File.Exists(path) || now - File.GetLastWriteTimeUtc(path) > maxAge) return null;
            File.SetLastAccessTimeUtc(path, now);
            return path;
        }
        catch (IOException)
        {
            return null;
        }
    }

    public string Save(string name, ReadOnlySpan<byte> content)
    {
        var path = PathOf(name);
        lock (_gate)
        {
            Directory.CreateDirectory(directory);
            // Renamed into place, so nobody reads half a file.
            var fresh = $"{path}.{Guid.NewGuid():N}.new";
            File.WriteAllBytes(fresh, content);
            File.Move(fresh, path, overwrite: true);
            var now = clock.GetUtcNow().UtcDateTime;
            File.SetLastWriteTimeUtc(path, now);
            File.SetLastAccessTimeUtc(path, now);
            _size = (_size ?? Files().Sum(file => file.Length)) + content.Length;
            if (_size > maxBytes) Shrink(keep: path);
        }
        return path;
    }

    private void Shrink(string keep)
    {
        var files = Files().OrderBy(file => file.LastAccessTimeUtc).ToList();
        var size = files.Sum(file => file.Length);
        // Down to nine tenths, so that the next save does not have to do this again.
        foreach (var file in files.TakeWhile(_ => size > maxBytes * 0.9))
        {
            if (file.FullName == keep) continue;
            size -= file.Length;
            file.Delete();
        }
        _size = size;
    }

    private IEnumerable<FileInfo> Files() => Directory.Exists(directory) ? new DirectoryInfo(directory).EnumerateFiles() : [];

    /// <summary>Names come from validated codes and numbers; this is the last line of defence, not the first.</summary>
    private string PathOf(string name) => name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_') && !name.StartsWith('.')
        ? Path.Combine(Path.GetFullPath(directory), name)
        : throw new ArgumentException("Not a cache file name.", nameof(name));
}
