namespace ConsoleApp;

public static class PasswordFileReader
{
    // Reads lazily and stops after maxCount usable lines, so huge wordlists are never fully loaded
    public static IReadOnlyList<string> Read(string path, int maxCount)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCount);
        
        return File.ReadLines(path)
            .Where(line => !string.IsNullOrWhiteSpace(line))
            .Take(maxCount)
            .ToList();
    }
}