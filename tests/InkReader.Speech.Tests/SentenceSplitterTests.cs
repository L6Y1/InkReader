namespace InkReader.Speech.Tests;

public class SentenceSplitterTests
{
    [Fact]
    public void 空文本返回空列表()
    {
        Assert.Empty(SentenceSplitter.Split(string.Empty));
        Assert.Empty(SentenceSplitter.Split("   \r\n  "));
    }

    [Fact]
    public void 按句号断句且不超过上限()
    {
        string text = "第一句话。第二句话！第三句话？第四句话；第五句话。";
        var chunks = SentenceSplitter.Split(text, 8);

        Assert.All(chunks, c => Assert.True(c.Length <= 8, $"{c.Text} 超长"));
        Assert.Equal(
            ["第一句话。", "第二句话！", "第三句话？", "第四句话；", "第五句话。"],
            chunks.Select(c => c.Text));
    }

    [Fact]
    public void 引号内的句号不结束句子()
    {
        string text = "他说：「走吧。」然后转身。";
        var chunks = SentenceSplitter.Split(text, 146);

        var single = Assert.Single(chunks);
        Assert.Equal(text, single.Text);
    }

    [Fact]
    public void 短句不跨段合并()
    {
        string text = "甲。乙。丙。";
        var chunks = SentenceSplitter.Split(text, 146);

        Assert.Equal(3, chunks.Count);
        Assert.Equal(["甲。", "乙。", "丙。"], chunks.Select(c => c.Text));
    }

    [Fact]
    public void 超长句从次级标点处切开()
    {
        string sentence = string.Concat(Enumerable.Repeat("这是一段用来测试的长句子，", 15)) + "结束。";
        var chunks = SentenceSplitter.Split(sentence, 50);

        Assert.True(chunks.Count > 1);
        Assert.All(chunks, c => Assert.True(c.Length <= 50, $"{c.Length} 字超过 50"));
        // 除最后一片外，每一片都在次级标点处收尾
        Assert.All(chunks.Take(chunks.Count - 1), c => Assert.EndsWith("，", c.Text));
    }

    [Fact]
    public void 没有标点的超长句硬切且不切开代理对()
    {
        string text = string.Concat(Enumerable.Repeat("字", 60)) + "𠀀𠀀" + string.Concat(Enumerable.Repeat("字", 20));
        var chunks = SentenceSplitter.Split(text, 16);

        Assert.All(chunks, c => Assert.InRange(c.Length, 1, 16));
        // 拼回去必须与原文一致：任何一片都不能把代理对拆开
        Assert.Equal(text, string.Concat(chunks.Select(c => c.Text))[..text.Length]);
        Assert.DoesNotContain(chunks, c => char.IsHighSurrogate(c.Text[^1]));
    }

    [Fact]
    public void 偏移量指向原文的连续区间()
    {
        string text = "  第一段。\r\n\r\n「对话。」他说。  \"第三段\"  ";
        var chunks = SentenceSplitter.Split(text, 146);

        Assert.NotEmpty(chunks);
        foreach (var chunk in chunks)
            Assert.Equal(chunk.Text, text.Substring(chunk.Start, chunk.Length));

        for (int i = 1; i < chunks.Count; i++)
            Assert.True(chunks[i].Start >= chunks[i - 1].End, "切片区间重叠");
    }

    [Fact]
    public void 上限过小时直接报错而不是切断()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => SentenceSplitter.Split("文本。", 4));
    }
}
