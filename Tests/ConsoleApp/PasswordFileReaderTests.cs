using ConsoleApp;

namespace Tests.ConsoleApp;

public sealed class PasswordFileReaderTests
{
    [Fact]
    public void Read_SkipsBlankAndWhitespaceOnlyLines()
    {
        var path = WriteTempFile("one\n\n     \ntwo\n\t\nthree\n");
        try
        {
            var result = PasswordFileReader.Read(path, maxCount: 10);
            Assert.Equal(["one", "two", "three"], result);
        }
        finally
        {
            File.Delete(path);
        }
    }
    
    [Fact]
    public void Read_StopsAtMaxCount()
    {
        var path = WriteTempFile("a\nb\nc\nd\n");
        try
        {
            var result = PasswordFileReader.Read(path, maxCount: 2);
            Assert.Equal(["a", "b"], result);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Read_DoesNotCountBlankLinesTowardsMaxCount()
    {
        var path = WriteTempFile("\n\na\n\nb\nc\n");
        try
        {
            var result = PasswordFileReader.Read(path, maxCount: 2);
            Assert.Equal(["a", "b"], result);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Read_PreservesSpacesInsidePasswords()
    {
        var path = WriteTempFile(" pass word \n");
        try
        {
            var result = PasswordFileReader.Read(path, maxCount: 10);
            Assert.Equal([" pass word "], result);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Read_EmptyFile_ReturnsEmptyList()
    {
        var path = WriteTempFile("");
        try
        {
            Assert.Empty(PasswordFileReader.Read(path, maxCount: 10));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Read_MissingFile_ThrowsFileNotFound()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.txt");
        Assert.Throws<FileNotFoundException>(() => PasswordFileReader.Read(path, maxCount: 10));
    }

    [Fact]
    public void Read_NonPositiveMaxCount_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PasswordFileReader.Read("any.txt", maxCount: 0));
    }

    private static string WriteTempFile(string content)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.txt");
        File.WriteAllText(path, content);
        return path;
    }
}