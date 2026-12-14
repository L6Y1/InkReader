namespace InkReader.Speech.Tests;

public class FileSpeechCacheTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "inkreader-speech-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task 写入后能读出且跨实例可见()
    {
        var cache = new FileSpeechCache(_root);
        await cache.PutAudioAsync("audio|p|v|0|你好", [1, 2, 3]);
        await cache.PutAnalysisAsync("analysis|p|你好", """{"a":1}""");

        var reopened = new FileSpeechCache(_root);
        Assert.Equal([1, 2, 3], await reopened.GetAudioAsync("audio|p|v|0|你好"));
        Assert.Equal("""{"a":1}""", await reopened.GetAnalysisAsync("analysis|p|你好"));
    }

    [Fact]
    public async Task 不同键互不影响()
    {
        var cache = new FileSpeechCache(_root);
        await cache.PutAudioAsync("audio|p|v|0|甲", [1]);
        await cache.PutAudioAsync("audio|p|v|1|甲", [2]);

        Assert.Equal([1], await cache.GetAudioAsync("audio|p|v|0|甲"));
        Assert.Equal([2], await cache.GetAudioAsync("audio|p|v|1|甲"));
        Assert.Null(await cache.GetAudioAsync("audio|p|v|0|乙"));
    }

    [Fact]
    public async Task 清除之后全部未命中且大小为0()
    {
        var cache = new FileSpeechCache(_root);
        await cache.PutAudioAsync("音频", new byte[1024]);
        await cache.PutAnalysisAsync("分析", new string('x', 2048));
        Assert.True(cache.GetSizeBytes() >= 3072);

        await cache.ClearAsync();

        Assert.Null(await cache.GetAudioAsync("音频"));
        Assert.Null(await cache.GetAnalysisAsync("分析"));
        Assert.Equal(0, cache.GetSizeBytes());
    }

    [Fact]
    public async Task 覆盖写不留下临时文件()
    {
        var cache = new FileSpeechCache(_root);
        await cache.PutAudioAsync("同一个键", [1]);
        await cache.PutAudioAsync("同一个键", [2, 3]);

        Assert.Equal([2, 3], await cache.GetAudioAsync("同一个键"));
        Assert.Empty(Directory.EnumerateFiles(_root, "*.tmp", SearchOption.AllDirectories));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }
}
