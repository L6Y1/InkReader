using System.Text;
using InkReader.Core.EncodingDetection;
using Xunit;

namespace InkReader.Core.Tests;

public class EncodingDetectorTests
{
    [Fact]
    public void Utf8WithBom_Detected()
    {
        using var tf = new TempFile();
        tf.WriteAllText("第一章 测试\n正文内容", Encoding.UTF8);
        var r = EncodingDetector.Detect(tf.Path);
        Assert.Equal("UTF-8", r.Name);
        Assert.True(r.HasBom);
        Assert.Equal(3, r.BomLength);
    }

    [Fact]
    public void Utf8NoBom_Detected()
    {
        using var tf = new TempFile();
        tf.WriteAllText("第一章 测试\n正文内容\n", new UTF8Encoding(false));
        var r = EncodingDetector.Detect(tf.Path);
        Assert.Equal("UTF-8", r.Name);
        Assert.False(r.HasBom);
        Assert.Equal(0, r.BomLength);
    }

    [Fact]
    public void Utf16LeWithBom_Detected()
    {
        using var tf = new TempFile();
        tf.WriteAllText("第一章 测试\n正文内容", Encoding.Unicode);
        var r = EncodingDetector.Detect(tf.Path);
        Assert.Equal("UTF-16LE", r.Name);
        Assert.True(r.HasBom);
        Assert.Equal(2, r.BomLength);
    }

    [Fact]
    public void Gb18030_Fallback_Detected()
    {
        using var tf = new TempFile();
        var gb = Encoding.GetEncoding("GB18030");
        tf.WriteAllText("第一章 测试\n正文内容\n", gb);
        var r = EncodingDetector.Detect(tf.Path);
        Assert.Equal("GB18030", r.Name);
        Assert.Equal(gb, r.Encoding);
    }
}
