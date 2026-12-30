using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace InkReader.Speech.Analysis;

/// <summary>
/// OpenAI 兼容的文本分析实现：一次请求拿到「角色表 + 按说话人分好的原文段」。
///
/// 模型只被要求做切分和标注，正文必须逐字取自原文；解析时按文本在原文中的位置回填偏移，
/// 因此即使模型把段落顺序写乱，也能靠顺序查找兜底。解析失败交给上层降级为整段旁白。
/// </summary>
public sealed class OpenAiCompatibleAnalysisProvider : ITextAnalysisProvider
{
    private const string SystemPrompt = """
        你是小说有声书的分角色编辑。把用户给出的章节正文整理成朗读脚本，只输出一个 JSON 对象，不要解释。
        JSON 结构：{"roles":[{"name":"林晚","gender":"女","age":"青年"}],"segments":[{"speaker":"旁白","text":"原文片段"},{"speaker":"林晚","text":"对白片段","emotion":"生气","intensity":"强"}]}
        规则：
        1. segments 必须按原文顺序覆盖全文；text 必须从原文逐字截取，不改写、不翻译、不增删标点。
        2. 旁白用 speaker "旁白"；对白用原文里出现过的说话人姓名，不要编造姓名，也不要用「他」「那人」。
        3. 同一角色始终使用同一个姓名；判断不出说话人时归到 "旁白"。
        4. 连续旁白可以合并成一条；对白必须单独成条，不要把两个人的对白放进同一条。
        5. roles 只列本章开口说话的角色，不要列旁白；name 与 segments 里的 speaker 完全一致。
        6. gender 只能是 "男" / "女" / "未知"，必须逐个角色判断：按称呼（姑娘、丫头、婆姨是女；小子、公子、老丈、师父是男）、
           代词（她 / 他）、亲属关系（母亲、女儿、兄长）、身份与描写推断；只有正文完全没有任何线索时才写 "未知"。
        7. age 只能是 "儿童" / "少年" / "青年" / "中年" / "老年" / "未知"，同样必须逐个判断：娃娃、小童、小师妹偏 "儿童"；
           少年、少女、学徒偏 "少年"；公子、姑娘、年轻夫妻偏 "青年"；中年夫妇、掌门、妇人偏 "中年"；
           老丈、老者、婆婆、祖父、白发、颤巍巍偏 "老年"。不要一律写 "未知"。
        8. 不要为了朗读去改写正文，也不要给角色编造性格与外貌。
        9. 只给角色对白（speaker 不是 "旁白"）的 segment 标注 emotion 与 intensity；旁白不标注，或不写这两个字段。
           emotion 只能是 "中性" / "高兴" / "悲伤" / "生气" / "恐惧" / "厌恶" / "惊讶" / "平静" / "兴奋" / "撒娇" / "傲娇" 之一；
           intensity 只能是 "轻" / "中" / "强" 之一，表示这段对白情绪的强烈程度。
        10. 情感按这一段对白的说话语气与上下文情境判断；同一段对白内情绪有明显转折时，可拆成多条连续的 dialogue segment
            分别标注（text 仍逐字取自原文、按顺序覆盖，不重复不遗漏），其余情况不要无故把一句对白拆碎。
        """;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(120) };

    private readonly OpenAiCompatibleOptions _options;
    private readonly HttpClient _http;

    public OpenAiCompatibleAnalysisProvider(OpenAiCompatibleOptions options, HttpClient? http = null)
    {
        _options = options;
        _http = http ?? SharedHttp;
    }

    internal HttpClient HttpClient => _http;

    /// <summary>
    /// 含模型名与提示词版本，任一变化缓存自然失效。
    /// v2 起要求逐个角色判断性别与年龄（v1 的分析结果大量是「未知」），旧缓存不能再拿来用。
    /// v3 起分段定位忽略空白差异：v2 缓存里的位置大量是 -1，选中的位置根本对不上句子。
    /// v4 起校验分析结果是否真的区分了角色：模型把对白全标成旁白时重试一次，仍不行按分析失败降级；
    /// 12-15 验收（第 898 章）里旧缓存留着「角色表非空但整章只有一条旁白」的坏结果，换版本键重新分析。
    /// v5 起对白段带情感（类别 + 强度），旧分析结果没有情感字段，换版本键重新分析一次。
    /// v6 起识别「单条旁白吞掉整章」的塌缩结果、解析失败也重试、已知角色只传本章正文里出现过的名字；
    /// v5 缓存里可能存着按旧校验当成功写进去的塌缩坏结果（12-17 BUG-15，第 899 章），换版本键重新分析一次。
    /// </summary>
    public string Id => $"openai-compatible:v6:{_options.Model}";

    public string DisplayName => "AI 分角色分析";

    /// <summary>分析失败（含结果没区分角色或塌缩、JSON 无法解析）时的最多尝试次数。</summary>
    private const int MaxAttempts = 3;

    /// <summary>
    /// 重试时追加在正文后的纠错说明：针对「模型把对白全并进一条旁白 / 输出不完整不合法的 JSON」的结果。
    /// 重试请求同时不再带「已知角色」（见 <see cref="BuildUserContent(AnalysisRequest, bool)"/>）。
    /// </summary>
    private const string RetryHint =
        "\n\n注意：上一次输出把所有对白都标成了旁白（或者 JSON 不完整、无法解析），这是错误的。请重新输出完整、合法的 JSON 对象：\n" +
        "1. 只要有引号包住的人物对白，就必须单独成条，speaker 写说话角色的姓名，不能写「旁白」；\n" +
        "2. 每个 segment 都必须完整闭合、输出以 } 结束，整章必须拆成多条，不能只有一条旁白；\n" +
        "3. roles 里列出的每个角色都必须至少在一条 segment 的 speaker 中出现；\n" +
        "4. 拿不准说话人时才归到「旁白」，但不要把整段对白并入旁白。";

    public async Task<SpeechScript> AnalyzeAsync(AnalysisRequest request, CancellationToken ct = default)
    {
        if (!_options.IsConfigured)
            throw new SpeechException(SpeechErrorKind.NotConfigured,
                "还没有填写 AI 服务的地址、密钥或模型名，请到「设置 · 朗读」里填写。", "missing-ai-config");

        string baseContent = BuildUserContent(request, includeKnown: true);
        // 重试不再带已知角色：实测把上一章的角色名写进提示词，会让模型在部分章节上把整章并成一条旁白
        // 甚至输出不合法的 JSON（12-17 第 898 章必现）；去掉之后同一章正常分角色。
        string retryBase = BuildUserContent(request, includeKnown: false);
        SpeechException? lastFailure = null;
        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            string userContent = attempt == 1 ? baseContent : retryBase + RetryHint;
            try
            {
                string body = await SendAsync(userContent, ct).ConfigureAwait(false);
                string content = ReadContent(body);
                var wire = ParseWire(content);
                var script = ToScript(wire, request.Text);
                if (!LooksUnsegmented(script, request.Text) && !LooksCollapsed(script, request.Text))
                    return script;
            }
            catch (SpeechException ex) when (ex.Kind == SpeechErrorKind.Analysis)
            {
                // 模型偶尔返回不完整 / 无法解析的 JSON：与退化结果一样重试，不直接降级
                lastFailure = ex;
            }
        }

        // 多次尝试都不合格：按分析失败交给上层降级为旁白，且不写入缓存（下次还会重新分析）
        throw new SpeechException(SpeechErrorKind.Analysis,
            "AI 没有给出可用的分角色结果，已按旁白朗读。", lastFailure?.Detail ?? "no-roles");
    }

    /// <summary>
    /// 用户消息：已知角色 + 章节正文。
    /// 「已知角色」只保留在正文里真的出现过的名字——原文里没有的名字不可能当说话人，
    /// 而把上一章那些本章没出场的角色名（尤其是「女子」「清秀青年」这类泛称）交给模型，
    /// 会让它把整章对白并进旁白、甚至输出缺括号的坏 JSON（12-17 BUG-15）。
    /// </summary>
    private static string BuildUserContent(AnalysisRequest request, bool includeKnown)
    {
        string known = "（暂无）";
        if (includeKnown && request.KnownRoles.Count > 0)
        {
            string[] present = request.KnownRoles
                .Where(name => !string.IsNullOrWhiteSpace(name)
                               && request.Text.Contains(name, StringComparison.Ordinal))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            if (present.Length > 0) known = string.Join("、", present);
        }
        return $"已知角色：{known}\n\n章节正文：\n{request.Text}";
    }

    /// <summary>发一次 chat/completions 请求，返回响应体。</summary>
    private async Task<string> SendAsync(string userContent, CancellationToken ct)
    {
        string payload = JsonSerializer.Serialize(new
        {
            model = _options.Model,
            temperature = 0,
            max_tokens = _options.MaxTokens,
            messages = new object[]
            {
                new { role = "system", content = SystemPrompt },
                new { role = "user", content = userContent },
            },
        }, JsonOptions);

        using var message = new HttpRequestMessage(HttpMethod.Post, Endpoint());
        message.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _options.ApiKey);
        message.Content = new StringContent(payload, Encoding.UTF8, "application/json");

        try
        {
            using var response = await _http.SendAsync(message, ct).ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw MapStatus(response.StatusCode, body);
            return body;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new SpeechException(SpeechErrorKind.Network, "AI 分析请求超时，请检查网络后重试。", "timeout");
        }
        catch (HttpRequestException ex)
        {
            throw new SpeechException(SpeechErrorKind.Network, "网络连接失败，请检查网络后重试。", ex.Message, ex);
        }
    }

    /// <summary>
    /// 结果是否退化成了「整章只有旁白」：
    /// 角色表非空却一句对白都没分出来，或者正文里明明有成对的引号对白却一条角色段都没有。
    /// 第 898 章（12-15 验收）里模型列了 8 个角色，segments 却是整章一条旁白，这种结果不能当成功缓存。
    /// </summary>
    internal static bool LooksUnsegmented(SpeechScript script, string chapterText)
    {
        if (script.Segments.Any(s => s.Speaker != SpeechScript.NarratorSpeaker)) return false;
        if (script.Roles.Count > 0) return true;
        return HasQuotedDialogue(chapterText);
    }

    /// <summary>
    /// 结果是否「塌缩」成一条吞掉整章的旁白：正文明明有成对引号对白，却有一条旁白段覆盖了
    /// 半章以上的正文。模型偶尔输出 roles 正常、segments 只有一条超长旁白加零星几句对白的结果：
    /// JSON 合法、也不是「全是旁白」，旧校验会把它当成功写进缓存（12-17 BUG-15 里第 899 章的
    /// 分析缓存就是这样：旁白 2 条，最长一条 3062 字 / 全章 3176 字，朗读时整章台词被旁白念一遍）。
    /// 纯旁白章节（正文没有引号对白）不判塌缩。
    /// </summary>
    internal static bool LooksCollapsed(SpeechScript script, string chapterText)
    {
        if (!HasQuotedDialogue(chapterText)) return false;
        int total = CountNonWhitespace(chapterText);
        if (total == 0) return false;
        return script.Segments.Any(s =>
            s.Speaker == SpeechScript.NarratorSpeaker && CountNonWhitespace(s.Text) * 2 >= total);
    }

    /// <summary>正文是否含成对的中文引号对白（“…” 或 「…」）。</summary>
    private static bool HasQuotedDialogue(string text)
        => (text.Contains('“') && text.Contains('”'))
           || (text.Contains('「') && text.Contains('」'));

    private static int CountNonWhitespace(string text)
    {
        int count = 0;
        foreach (char c in text)
            if (!char.IsWhiteSpace(c)) count++;
        return count;
    }

    private string Endpoint()
    {
        string baseUrl = _options.BaseUrl.TrimEnd('/');
        // 允许直接填到 /chat/completions
        return baseUrl.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)
            ? baseUrl
            : baseUrl + "/chat/completions";
    }

    /// <summary>取 choices[0].message.content。</summary>
    private static string ReadContent(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.TryGetProperty("choices", out var choices)
                && choices.ValueKind == JsonValueKind.Array
                && choices.GetArrayLength() > 0
                && choices[0].TryGetProperty("message", out var message)
                && message.TryGetProperty("content", out var content)
                && content.GetString() is { Length: > 0 } text)
                return text;
        }
        catch (JsonException)
        {
            // 落到下面的统一异常
        }
        throw new SpeechException(SpeechErrorKind.Analysis, "AI 没有返回可用的分析结果。", Truncate(body));
    }

    /// <summary>去掉 ```json 围栏，截取第一个 { 到最后一个 }。</summary>
    internal static string ExtractJson(string content)
    {
        int start = content.IndexOf('{');
        int end = content.LastIndexOf('}');
        return start >= 0 && end > start ? content[start..(end + 1)] : content;
    }

    private static WireScript ParseWire(string content)
    {
        string json = ExtractJson(content);
        try
        {
            return JsonSerializer.Deserialize<WireScript>(json, JsonOptions)
                   ?? throw new SpeechException(SpeechErrorKind.Analysis, "AI 返回的分析结果为空。", Truncate(json));
        }
        catch (JsonException ex)
        {
            // 结构对不上（模型自由发挥）：整章降级为旁白，不打断朗读
            throw new SpeechException(SpeechErrorKind.Analysis, "AI 返回的分析结果无法解析，已按旁白朗读。",
                Truncate(json), ex);
        }
    }

    private static SpeechScript ToScript(WireScript wire, string chapterText)
    {
        var roles = (wire.Roles ?? [])
            .Where(r => !string.IsNullOrWhiteSpace(r.Name))
            .Select(r => new SpeechRole(r.Name!.Trim(), ParseGender(r.Gender), AgeGroups.Parse(r.Age)))
            .GroupBy(r => r.Name, StringComparer.Ordinal)
            .Select(g => g.First())
            .ToArray();

        var rawSegments = (wire.Segments ?? [])
            .Select(s => (Speaker: NormalizeSpeaker(s.Speaker), Text: s.Text?.Trim() ?? string.Empty,
                Emotion: s.Emotion, Intensity: s.Intensity))
            .Where(s => s.Text.Length > 0)
            .ToArray();
        if (rawSegments.Length == 0) return SpeechScript.NarrateOnly(chapterText);

        return new SpeechScript(roles, Locate(chapterText, rawSegments));
    }

    /// <summary>
    /// 按顺序回填每段在原文中的起始位置。
    /// 模型返回的正文经常和原文差在空白上（段首缩进被吃掉、段间少一个换行、行尾多一个空格），
    /// 逐字比较一失败整段就成了「位置未知」，起读点与翻页跟随随之失效（12-14「从这里开始听」从章首读的根因）。
    /// 所以比较时两边都去掉空白，再把命中位置映射回原文字符下标。
    /// 仍然找不到（模型改了字）才置 -1：不跟随翻页，但照样朗读。
    /// </summary>
    private static SpeechSegment[] Locate(
        string chapterText,
        (string Speaker, string Text, string? Emotion, string? Intensity)[] segments)
    {
        (string Text, int[] Raw) normalized = NormalizeForMatch(chapterText);
        var result = new List<SpeechSegment>(segments.Length);
        int cursor = 0;

        foreach (var (speaker, text, rawEmotion, rawIntensity) in segments)
        {
            string key = StripWhitespace(text);
            int hit = -1;
            int matched = 0;

            if (key.Length > 0)
            {
                // 先按顺序往后找（FindForward 内部落空会回退到从头找一次）
                hit = FindForward(normalized.Text, key, cursor);
                matched = key.Length;

                // 模型改动了段中或段尾的字：用最长的「段首片段」定位，起点仍然对得上
                if (hit < 0 && key.Length > MinimumAnchor)
                {
                    for (int len = Math.Min(key.Length - 1, MaximumAnchor); len >= MinimumAnchor; len--)
                    {
                        int probe = FindForward(normalized.Text, key[..len], cursor);
                        if (probe < 0) continue;
                        hit = probe;
                        matched = len;
                        break;
                    }
                }
            }

            // 归一化串上的命中位置 → 原文下标；起点取该段第一个非空白字符
            int offset = hit >= 0 ? normalized.Raw[hit] : -1;
            var (emotion, intensity) = NormalizeEmotion(speaker, rawEmotion, rawIntensity);
            result.Add(new SpeechSegment(speaker, text, offset, emotion, intensity));
            if (hit >= 0) cursor = Math.Min(hit + matched, normalized.Text.Length);
        }

        return result.ToArray();
    }

    /// <summary>
    /// 旁白强制不带情感（模型误标也丢掉）；对白解析情感与强度，中性 / 无法识别按未标注处理，强度夹到云端区间。
    /// </summary>
    internal static (SpeechEmotion Emotion, int Intensity) NormalizeEmotion(
        string speaker, string? rawEmotion, string? rawIntensity)
    {
        if (speaker == SpeechScript.NarratorSpeaker)
            return (SpeechEmotion.Unspecified, Emotions.DefaultIntensity);
        var emotion = Emotions.Parse(rawEmotion);
        if (!Emotions.IsExpressive(emotion))
            return (emotion == SpeechEmotion.Neutral ? SpeechEmotion.Neutral : SpeechEmotion.Unspecified,
                Emotions.DefaultIntensity);
        return (emotion, Emotions.ParseIntensity(rawIntensity));
    }

    /// <summary>模型改写后半段时，用段首这么多个字定位：短于这个长度容易在别处误命中。</summary>
    private const int MinimumAnchor = 6;

    /// <summary>段首定位最多取这么多个字，再长就只是在做一次全文比较。</summary>
    private const int MaximumAnchor = 24;

    /// <summary>从 <paramref name="from"/> 开始找；找不到再从 0 找一次。返回归一化串上的下标。</summary>
    private static int FindForward(string text, string key, int from)
    {
        if (key.Length == 0 || text.Length == 0) return -1;
        int start = Math.Clamp(from, 0, text.Length);
        int index = start < text.Length ? text.IndexOf(key, start, StringComparison.Ordinal) : -1;
        return index >= 0 || start == 0 ? index : text.IndexOf(key, StringComparison.Ordinal);
    }

    /// <summary>去掉所有空白字符，并记下每个保留字符在原文中的下标。</summary>
    private static (string Text, int[] Raw) NormalizeForMatch(string text)
    {
        var chars = new List<char>(text.Length);
        var map = new List<int>(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            if (char.IsWhiteSpace(text[i])) continue;
            chars.Add(text[i]);
            map.Add(i);
        }
        return (new string(chars.ToArray()), map.ToArray());
    }

    private static string StripWhitespace(string text)
    {
        var chars = new List<char>(text.Length);
        foreach (char c in text)
            if (!char.IsWhiteSpace(c)) chars.Add(c);
        return new string(chars.ToArray());
    }

    private static string NormalizeSpeaker(string? speaker)
    {
        string name = SpeechScriptBuilder.Normalize(speaker);
        return name.Length == 0 || name is "旁白" or "叙述" or "narrator" or "Narrator"
            ? SpeechScript.NarratorSpeaker
            : name;
    }

    private static RoleGender ParseGender(string? gender) => gender?.Trim() switch
    {
        "男" or "男性" or "male" or "Male" => RoleGender.Male,
        "女" or "女性" or "female" or "Female" => RoleGender.Female,
        _ => RoleGender.Unknown,
    };

    private static SpeechException MapStatus(HttpStatusCode status, string body)
    {
        string detail = $"http {(int)status} {Truncate(body)}";
        return status switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                => new SpeechException(SpeechErrorKind.Auth, "AI 服务密钥无效或已过期，请到设置里重新填写。", detail),
            HttpStatusCode.PaymentRequired
                => new SpeechException(SpeechErrorKind.Quota, "AI 服务余额不足，请充值后再试。", detail),
            HttpStatusCode.TooManyRequests
                => new SpeechException(SpeechErrorKind.RateLimited, "AI 服务请求太频繁，稍等几秒再试。", detail),
            HttpStatusCode.BadRequest
                => new SpeechException(SpeechErrorKind.BadRequest, "AI 服务拒绝了请求，请检查服务地址与模型名。", detail),
            _ => new SpeechException(SpeechErrorKind.Server, "AI 服务暂时不可用，请稍后重试。", detail),
        };
    }

    private static string Truncate(string text, int max = 200)
        => text.Length <= max ? text : text[..max] + "…";

    // ---- 线上格式 ----

    private sealed record WireScript(WireRole[]? Roles, WireSegment[]? Segments);

    private sealed record WireRole(string? Name, string? Gender, string? Age);

    private sealed record WireSegment(string? Speaker, string? Text, string? Emotion, string? Intensity);
}
