namespace TransactionIntegration.Infrastructure;

/// <summary>Technical helper: resolves a configured path against the current directory and requires the file to exist.</summary>
public static class FilePaths
{
    public static string RequireExisting(string path)
    {
        var fullPath = Path.GetFullPath(path);
        return File.Exists(fullPath)
            ? fullPath
            : throw new FileNotFoundException($"File not found: {fullPath}. Run the commands from the repository root.");
    }
}
