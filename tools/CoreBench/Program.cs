using System.Diagnostics;
using System.Text;
using InkReader.Core.Chaptering;
using InkReader.Core.EncodingDetection;
using InkReader.Core.IO;
using InkReader.Core.Paging;
using InkReader.Core.Search;

Console.OutputEncoding = System.Text.Encoding.UTF8;

// ---- 参数解析 ----
string? file = null;
string encArg = "utf8";
long targetChars = 10_000_000;
string keyword = "基准关键词";
for (int i = 0; i < args.Length - 1; i++)
{
    switch (args[i])
    {
        case "--file": file = args[i + 1]; break;
        case "--enc": encArg = args[i + 1].ToLowerInvariant(); break;
        case "--chars": targetChars = long.Parse(args[i + 1]); break;
        case "--search": keyword = args[i + 1]; break;
    }
}

EncodingSetup.EnsureRegistered();

if (file is null)
{
    file = Path.Combine(Path.GetTempPath(), "inkreader-bench", "sample.txt");
    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
    Console.WriteLine($"未指定 --file，生成样张: {targetChars:N0} 字符 ({encArg})");
    GenSample(file, targetChars, encArg, keyword);
}

Console.WriteLine("=== InkReader.Core M1 基准报告 ===\n");

// ---- [1] 编码检测 ----
var sw = Stopwatch.StartNew();
var det = EncodingDetector.Detect(file);
sw.Stop();
Console.WriteLine($"[1] 编码检测        {sw.Elapsed.TotalMilliseconds,10:0.0} ms   → {det.Name}（{det.Method}）");

// ---- [2] 章节索引（含进度显示） ----
var progress = new InlineProgress();
sw.Restart();
var ctx = BookLoader.Open(file, detection: det, progress: progress);
sw.Stop();
progress.Done();

double sizeMb = new FileInfo(file).Length / 1024.0 / 1024.0;
Console.WriteLine($"[2] 章节索引        {sw.Elapsed.TotalMilliseconds,10:0.0} ms   → {ctx.Index.Chapters.Count:N0} 章 / {ctx.Index.TotalChars:N0} 字符 / {sizeMb:0.0} MB{(ctx.Index.IsVirtual ? "（虚拟分章）" : "")}");
Console.WriteLine($"    目标 ≤ 5000 ms：{(sw.Elapsed.TotalMilliseconds <= 5000 ? "达标" : "超出")}");

// ---- [3] 随机跳章加载 ----
var rand = new Random(42);
int loads = Math.Min(100, ctx.Index.Chapters.Count);
sw.Restart();
long verifyChars = 0;
for (int i = 0; i < loads; i++)
{
    int ci = rand.Next(ctx.Index.Chapters.Count);
    verifyChars += ctx.LoadChapterTextAsync(ci).GetAwaiter().GetResult().Length;
}
sw.Stop();
double jumpAvg = sw.Elapsed.TotalMilliseconds / loads;
Console.WriteLine($"[3] 随机跳章 ×{loads,-4} {jumpAvg,10:0.00} ms/次（累计校验 {verifyChars:N0} 字符）");
Console.WriteLine($"    目标 ≤ 100 ms/次：{(jumpAvg <= 100 ? "达标" : "超出")}");

// ---- [4] 分页 ----
var pager = new CharsPerPagePager(900);
int pageChapters = Math.Min(50, ctx.Index.Chapters.Count);
int totalPages = 0;
sw.Restart();
for (int i = 0; i < pageChapters; i++)
{
    int ci = (int)((long)ctx.Index.Chapters.Count * i / pageChapters);
    string text = ctx.LoadChapterTextAsync(ci).GetAwaiter().GetResult();
    totalPages += pager.Paginate(text, ci).Count;
}
sw.Stop();
Console.WriteLine($"[4] 分页 ×{pageChapters} 章    {sw.Elapsed.TotalMilliseconds,10:0.0} ms   → 共 {totalPages:N0} 页（平均 {totalPages / (double)pageChapters:0.0} 页/章）");

// ---- [5] 全文搜索 ----
var searcher = new StreamSearcher();
int hits = 0;
sw.Restart();
await foreach (var _ in searcher.SearchAsync(ctx, keyword))
    hits++;
sw.Stop();
Console.WriteLine($"[5] 全文搜索\"{keyword}\" {sw.Elapsed.TotalMilliseconds,9:0.0} ms   → {hits:N0} 命中");

// ---- 内存 ----
long workingSet = Environment.WorkingSet;
long gcHeap = GC.GetTotalMemory(false);
Console.WriteLine($"\n工作集内存: {workingSet / 1024.0 / 1024.0:0.0} MB（目标 ≤ 150 MB：{(workingSet <= 150L * 1024 * 1024 ? "达标" : "超出")}）");
Console.WriteLine($"GC 托管堆:  {gcHeap / 1024.0 / 1024.0:0.0} MB");
Console.WriteLine("\n样张文件: " + file);

static void GenSample(string path, long targetChars, string encArg, string keyword)
{
    var enc = encArg is "gbk" or "gb18030" or "gb"
        ? System.Text.Encoding.GetEncoding("GB18030")
        : new UTF8Encoding(false);
    const int chapterChars = 10_000;
    int chapterCount = (int)Math.Max(1, targetChars / chapterChars);
    var sentences = new string[]
    {
        "少年在山道上缓步而行，晨雾尚未散去，远处的村落升起袅袅炊烟。",
        "他抬起头，看见天边的云层正缓缓聚拢，一场大雨似乎即将到来。",
        "老者坐在门槛上抽着旱烟，浑浊的眼睛里藏着看透世事的平静。",
        "剑光一闪，落叶纷飞，那一招的轨迹快得几乎无法用肉眼捕捉。",
        "酒馆里人声鼎沸，江湖客们高谈阔论，说着的都是些陈年旧事。",
        "夜色深沉，更夫的梆子声在长街上回荡，敲碎了黎明前最后的寂静。",
        "她转过头来，眸中似有千言万语，最终只化作一声轻轻的叹息。",
        "书页翻动，烛火摇曳，那些被遗忘的名字在字里行间重新苏醒。",
    };
    var rand = new Random(42);
    using var sw = new StreamWriter(path, append: false, enc);
    for (int c = 1; c <= chapterCount; c++)
    {
        sw.WriteLine(); // 章节标题前空行（满足「空行 + 行首」双重约束）
        sw.WriteLine($"第{c}章 风云变幻");
        int written = 8;
        while (written < chapterChars)
        {
            string s = sentences[rand.Next(sentences.Length)];
            sw.WriteLine(s);
            written += s.Length + 1;
        }
        if (c % 50 == 0)
            sw.WriteLine($"……这里出现了{keyword}，用于全文搜索基准验证……");
    }
}

sealed class InlineProgress : IProgress<float>
{
    private int _lastBucket = -1;
    public void Report(float value)
    {
        int percent = (int)Math.Clamp(value * 100, 0, 100);
        int bucket = percent / 5;
        if (bucket != _lastBucket)
        {
            _lastBucket = bucket;
            Console.Write($"\r    索引进度 {percent,3}%");
        }
    }
    public void Done() => Console.Write("\r" + new string(' ', 24) + "\r");
}
