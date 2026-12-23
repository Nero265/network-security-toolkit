namespace Tests.ConsoleApp;

internal sealed class TempFile : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"{Guid.NewGuid()}.txt");

    public static TempFile With(string content)
    {
        var file = new TempFile();
        File.WriteAllText(file.Path, content);
        return file;
    }

    public void Dispose() => File.Delete(Path);
}