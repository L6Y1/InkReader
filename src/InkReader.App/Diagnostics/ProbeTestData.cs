#if DEBUG
using System.IO;
using System.Text;
using InkReader.Data.Services;

namespace InkReader.App.Diagnostics;

/// <summary>
/// 走查探针使用的测试书。内容由固定的句库循环拼接而成，每次运行完全相同，
/// 因此书架、目录、搜索结果和书签截图可以逐次对比。
/// </summary>
internal static class ProbeTestData
{
    /// <summary>主测试书名（不含扩展名）。探针打开的是这一本。</summary>
    public const string MainBookTitle = "灯下漫记";

    /// <summary>主测试书的章数。探针会跳到第 4 章检查正文排版，并按百分比定位到后面的章。</summary>
    public const int MainBookChapters = 40;

    // ---- 正文净化测试书（CHG-20261221-04）：每章结构一致，便于核对统计与候选 ----------

    /// <summary>净化测试书名。每章都带水印行、导航行、行内域名、翻页残句、重复段、作者话与标题后缀。</summary>
    public const string CleanupBookTitle = "雾港手记";

    public const int CleanupBookChapters = 8;

    public const string CleanupWatermarkLine = "天才一秒记住本站地址：www.biquge.cc";
    public const string CleanupNavLine = "上一章 返回目录 下一章";
    public const string CleanupNotePs = "PS：今天两更，求月票！";
    public const string CleanupNoteAuthor = "作者有话说：明天有事请假一天，后天恢复更新。";
    public const string CleanupDuplicatePara = "灯下读信，字迹被烛光晃得忽明忽暗，他把信纸折好收进怀里，起身去关窗。";
    public const string CleanupPageBreakParagraph = "远处钟声响起，夜色渐深，他吹熄了灯。（本章未完，点击下一页继续阅读）";
    public const string CleanupPageBreakClean = "远处钟声响起，夜色渐深，他吹熄了灯。";
    public const string CleanupInlineParagraph = "少年缓步而行，晨雾未散，石板路上泛着薄薄的光，他数着窗外的灯，一盏一盏，数到第七盏的时候睡着了（www.biquge.cc），才听见远处传来钟声。";
    public const string CleanupInlineClean = "少年缓步而行，晨雾未散，石板路上泛着薄薄的光，他数着窗外的灯，一盏一盏，数到第七盏的时候睡着了，才听见远处传来钟声。";
    public const string CleanupCandidateStart = "落霞书阁 全本免费阅读";
    public const string CleanupCandidateEnd = "书友群 627183 欢迎加入";
    public const string CleanupBookKeyword = "少年缓步而行";

    // ---- 目录规则测试书（CHG-20261223-01）：标题为【N】标题格式，默认内置规则识别不到，
    // 需由自建目录规则（全局 / 本书）识别，便于核对规则保存后的重建与作用范围 ----

    public const string TocRuleBookTitle = "格式试验";

    public const int TocRuleBookChapters = 3;

    /// <summary>测试书里的三行章节标题（原样）：自建规则 `^【(?<num>\d+)】(?<title>.+)$` + 模板 `第${num}章 ${title}` 应识别为第1章 起风 等。</summary>
    public static readonly string[] TocRuleChapterLines = ["【1】起风", "【2】落雨", "【3】归人"];

    /// <summary>作者话两段合并为一处后的非空白字数（折叠条「N 字」口径）。</summary>
    public static readonly int CleanupNoteChars = NonWhitespaceCount(CleanupNotePs + CleanupNoteAuthor);

    private static readonly string[] CleanupChapterTitles =
        ["雾港", "灯影", "旧信", "雨夜", "渡口", "山行", "归途", "尾声"];

    private static int NonWhitespaceCount(string text)
    {
        int n = 0;
        foreach (char c in text)
            if (!char.IsWhiteSpace(c)) n++;
        return n;
    }

    private const int MainBookCharsPerChapter = 2600;

    /// <summary>
    /// 主测试书按 18 / 6 / 16 章分成三卷，用于目录卷分组、吸顶与折叠检查：
    /// 第一卷足够长，可验证连续收起第二、三卷时由第一卷章节填满页面；
    /// 第三卷够长，保证无补白时仍能把第二卷中段、第三卷卷头滚到视口顶部。
    /// </summary>
    public static readonly (int Start, string Title)[] Volumes =
    [
        (0, "第一卷 雾起寒江"),
        (18, "第二卷 山雨欲来"),
        (24, "第三卷 长夜将晓"),
    ];

    private static readonly string[] ChapterTitles =
    [
        "灯下漫记", "夜航", "旧巷", "雨声", "山行", "渡口", "书页之间", "炉边",
        "远客", "春水", "蝉鸣", "落叶", "炉火", "初雪", "年关", "灯会",
        "归途", "海雾", "灯塔", "星子", "晨光", "茶凉", "纸鸢", "石桥",
        "晚钟", "麦浪", "虫声", "竹影", "月色", "尾声",
        "旧信", "灯影", "晨雾", "归人", "长夜", "初晴", "河岸", "梨雪", "清风", "远山",
    ];

    private static readonly string[] Sentences =
    [
        "雨停之后，巷口的石板路泛着一层薄薄的光。",
        "他把灯芯挑亮了一些，屋里的影子便都往后退了半步。",
        "船到江心，风忽然大了，渡工把橹压得很低。",
        "旧书页上留着前人的批注，墨色已经淡成了褐色。",
        "她数着窗外的灯，一盏一盏，数到第七盏的时候睡着了。",
        "山那边的云压得很低，像是要把整座镇子盖住。",
        "茶凉了可以再续，话说尽了却不容易再开头。",
        "集市散得很早，只剩几个卖菜的老人守着空担子。",
        "那年的雪来得晚，落下来的时候谁也没有防备。",
        "灯下读信，字迹被烛光晃得忽明忽暗。",
        "桥下的水声整夜不停，听久了倒像是很安静。",
        "他把伞递过去，自己站在屋檐下等雨小一些。",
        "远处的钟声敲了三下，镇上的狗跟着叫了一阵。",
        "纸鸢挂在树上，孩子们围着看了半天，谁也够不着。",
        "月光照在河面上，碎成一片一片的银。",
        "老屋的门轴响了一声，像是谁在应答。",
        "风从海上来，带着咸味，也带着一些听不清的话。",
        "信写到一半，墨用完了，他便就着灯光歇了一会儿。",
        "稻子黄的时候，田埂上全是走来走去的人。",
        "灯灭之后，黑暗反而显得不那么黑了。",
        "竹林的影子落在纸上，风一吹，字也像是在动。",
        "她把那盏旧灯笼擦干净，挂在门前的钩子上。",
        "路很长，走的人不多，路边却有开不完的花。",
        "天快亮的时候，河水是灰白色的，像未干的墨。",
    ];

    /// <summary>
    /// 生成测试书并登记到书架。登记顺序决定书架排序：主测试书最后登记，排在最前面。
    /// </summary>
    public static async Task SeedAsync(LibraryService library, string probeDir)
    {
        string dir = Path.Combine(probeDir, "testdata");
        Directory.CreateDirectory(dir);

        await RegisterAsync(library, WriteBook(dir, "纸上随笔", 5, 900));
        await RegisterAsync(library, WriteBook(dir, "山河旧事", 8, 1200));
        await RegisterAsync(library, WriteCleanupBook(dir));
        await RegisterAsync(library, WriteTocRuleBook(dir));
        await RegisterAsync(library, WriteBook(dir, MainBookTitle, MainBookChapters, MainBookCharsPerChapter,
            Volumes));
    }

    /// <summary>生成正文净化测试书：登记在主测试书之前，主测试书仍然排在书架第一位。</summary>
    private static string WriteCleanupBook(string dir)
    {
        string path = Path.Combine(dir, CleanupBookTitle + ".txt");
        var sb = new StringBuilder();
        for (int c = 0; c < CleanupBookChapters; c++)
        {
            string num = ChineseNumber(c + 1);
            if (c > 0) sb.Append('\n');
            sb.Append("第").Append(num).Append("章 ").Append(CleanupChapterTitles[c]).Append("（求月票）\n");
            sb.Append(CleanupCandidateStart).Append('\n');
            sb.Append(CleanupWatermarkLine).Append('\n');
            sb.Append(CleanupNavLine).Append('\n');
            sb.Append(CleanupInlineParagraph).Append('\n');
            sb.Append(CleanupDuplicatePara).Append('\n');
            sb.Append(CleanupDuplicatePara).Append('\n');
            // 中段补足正文：让作者话落到后续页，探针可验证展开 / 收起后的位置锚定；
            // 句子按章轮换，避免相邻段重复或触发候选学习。
            for (int i = 0; i < 7; i++)
            {
                int idx = (c * 5 + i * 3) % Sentences.Length;
                sb.Append(Sentences[idx])
                    .Append(Sentences[(idx + 1) % Sentences.Length])
                    .Append(Sentences[(idx + 2) % Sentences.Length]).Append('\n');
            }
            // 末段：翻页残句、每章各异的收尾句、章末候选水印行，最后是作者话。
            // 作者话一旦开头直到章末都属于它，因此放在最后两段（其后的段落不会单独显示）。
            sb.Append(CleanupPageBreakParagraph).Append('\n');
            sb.Append("这一章的收尾句各不相同，").Append(num).Append("章独有。\n");
            sb.Append(CleanupCandidateEnd).Append('\n');
            sb.Append(CleanupNotePs).Append('\n');
            sb.Append(CleanupNoteAuthor).Append('\n');
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        return path;
    }

    /// <summary>生成目录规则测试书：三章都以【N】标题开头，默认内置规则识别不到；每章正文独立，避免重复段落。</summary>
    private static string WriteTocRuleBook(string dir)
    {
        string path = Path.Combine(dir, TocRuleBookTitle + ".txt");
        var sb = new StringBuilder();
        for (int c = 0; c < TocRuleBookChapters; c++)
        {
            if (c > 0) sb.Append('\n');
            sb.Append(TocRuleChapterLines[c]).Append('\n');
            for (int i = 0; i < 5; i++)
            {
                int idx = (c * 7 + i * 3) % Sentences.Length;
                sb.Append(Sentences[idx]).Append(Sentences[(idx + 1) % Sentences.Length]).Append('\n');
            }
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        return path;
    }

    private static async Task RegisterAsync(LibraryService library, string path)
        => await library.OpenBookAsync(path);

    private static string WriteBook(string dir, string title, int chapters, int charsPerChapter,
        IReadOnlyList<(int Start, string Title)>? volumes = null)
    {
        string path = Path.Combine(dir, title + ".txt");
        var sb = new StringBuilder();
        sb.Append(title).Append("\n\n");
        int sentence = 0;
        for (int c = 0; c < chapters; c++)
        {
            if (volumes is not null)
                foreach (var (start, volumeTitle) in volumes)
                    if (start == c) sb.Append(volumeTitle).Append("\n\n");
            sb.Append("第").Append(ChineseNumber(c + 1)).Append("章 ").Append(ChapterTitles[c]).Append('\n');
            int written = 0;
            while (written < charsPerChapter)
            {
                var paragraph = new StringBuilder();
                do
                {
                    paragraph.Append(Sentences[sentence % Sentences.Length]);
                    sentence++;
                } while (paragraph.Length < 120);
                written += paragraph.Length + 1;
                sb.Append(paragraph).Append('\n');
            }
            sb.Append('\n');
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        return path;
    }

    /// <summary>1 到 99 的中文数字，用于生成章节标题。</summary>
    private static string ChineseNumber(int n)
    {
        string[] digits = ["零", "一", "二", "三", "四", "五", "六", "七", "八", "九"];
        if (n < 10) return digits[n];
        int tens = n / 10, ones = n % 10;
        return (tens == 1 ? "十" : digits[tens] + "十") + (ones == 0 ? string.Empty : digits[ones]);
    }
}
#endif
