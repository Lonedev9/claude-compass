namespace PantryGo.Web.Infrastructure;

/// <summary>Folders under the data directory. Staging and restore folders hold short-lived files only.</summary>
public sealed class AppPaths(string dataDirectory)
{
    public string DataDirectory { get; } = dataDirectory;
    public string Backups => Ensure(Path.Combine(DataDirectory, "backups"));
    public string Staging => Ensure(Path.Combine(DataDirectory, "staging"));

    private static string Ensure(string dir) { Directory.CreateDirectory(dir); return dir; }

    /// <summary>Deletes staged files older than <paramref name="maxAge"/>. Best effort.</summary>
    public void CleanStaging(TimeSpan maxAge)
    {
        foreach (var f in Directory.EnumerateFiles(Staging))
        {
            try { if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow - maxAge) File.Delete(f); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>A random token safe to use as a file name; validates tokens coming back from forms.</summary>
    public static string NewToken() => Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
    public static bool IsToken(string? t) => t is { Length: 32 } && t.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
}
