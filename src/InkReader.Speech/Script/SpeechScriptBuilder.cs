namespace InkReader.Speech;

/// <summary>
/// 把「章节脚本」变成「每句一条、音色已定」的播放队列。
///
/// 音色解析顺序：本书角色映射 → 按性别与年龄自动分配 → 旁白默认。
/// 自动分配由 <see cref="RoleVoiceAssigner"/> 统一给出，男角色配男声、女角色配女声，
/// 同性别内按年龄挑、尽量不重复；目录里不存在的音色 Id（换过平台或旧配置）自动落回默认值。
/// </summary>
public sealed class SpeechScriptBuilder(VoiceCatalog catalog, int maxTextLength = SentenceSplitter.DefaultMaxLength)
{
    public VoiceCatalog Catalog => catalog;

    /// <summary>
    /// 角色表，旁白永远排第一项，方便界面直接展示。
    /// <paramref name="tierId"/> 是自动分配所用的音色档位（只在本档内挑，显式映射不受限）。
    /// </summary>
    public IReadOnlyList<RoleVoice> BuildRoster(
        SpeechScript script,
        IReadOnlyDictionary<string, string>? roleVoices = null,
        string? tierId = null)
    {
        var assigned = RoleVoiceAssigner.Assign(script.Roles, catalog, roleVoices, tierId);
        string? explicitNarrator = Lookup(roleVoices, SpeechScript.NarratorSpeaker);
        string narratorVoice = explicitNarrator is not null && catalog.Find(explicitNarrator) is { } voiced
            ? voiced.Id
            : catalog.DefaultFor(VoiceGender.Unspecified, tierId);

        var roster = new List<RoleVoice>
        {
            new(SpeechScript.NarratorSpeaker, RoleGender.Unknown, narratorVoice),
        };

        var roles = script.Roles
            .GroupBy(r => Normalize(r.Name), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        foreach (var segment in script.Segments)
        {
            string speaker = Normalize(segment.Speaker);
            if (speaker.Length == 0 || speaker == SpeechScript.NarratorSpeaker) continue;
            if (roster.Any(r => r.Speaker == speaker)) continue;

            RoleGender gender = roles.TryGetValue(speaker, out var role) ? role.Gender : RoleGender.Unknown;
            // 没分到音色（性别未知、又没显式映射）的角色用旁白音色，和以前的行为一致
            string voiceId = Lookup(assigned, speaker) is { } id && catalog.Find(id) is { } voice
                ? voice.Id
                : narratorVoice;
            roster.Add(new RoleVoice(speaker, gender, voiceId));
        }
        return roster;
    }

    /// <summary>把脚本切成播放队列。空文本或空脚本返回空列表。</summary>
    public IReadOnlyList<SpokenLine> Build(
        SpeechScript script,
        IReadOnlyDictionary<string, string>? roleVoices = null)
        => Build(script, BuildRoster(script, roleVoices));

    /// <summary>
    /// 用已经算好的角色表切队列：音色与 <see cref="BuildRoster"/> 展示的完全一致，
    /// 界面上看到哪个角色用什么音色，播出来就是那个音色。
    /// </summary>
    public IReadOnlyList<SpokenLine> Build(SpeechScript script, IReadOnlyList<RoleVoice> roster)
    {
        var bySpeaker = new Dictionary<string, RoleVoice>(StringComparer.Ordinal);
        foreach (var role in roster) bySpeaker[role.Speaker] = role;
        string narratorVoice = bySpeaker.TryGetValue(SpeechScript.NarratorSpeaker, out var narrator)
            ? narrator.VoiceId
            : catalog.NarratorVoiceId;

        var lines = new List<SpokenLine>();
        foreach (var segment in script.Segments)
        {
            string speaker = Normalize(segment.Speaker);
            bool isNarrator = speaker.Length == 0 || speaker == SpeechScript.NarratorSpeaker;
            string voiceId = isNarrator
                ? narratorVoice
                : bySpeaker.TryGetValue(speaker, out var role) ? role.VoiceId : narratorVoice;

            // 对白各句继承所属段的情感；旁白不带情感
            SpeechEmotion emotion = isNarrator ? SpeechEmotion.Unspecified : segment.Emotion;
            int intensity = isNarrator
                ? Emotions.DefaultIntensity
                : Emotions.ClampIntensity(segment.EmotionIntensity);

            foreach (var chunk in SentenceSplitter.Split(segment.Text, maxTextLength))
            {
                int offset = segment.ChapterOffset < 0 ? -1 : segment.ChapterOffset + chunk.Start;
                lines.Add(new SpokenLine(
                    lines.Count,
                    isNarrator ? SpeechScript.NarratorSpeaker : speaker,
                    voiceId,
                    chunk.Text,
                    offset,
                    emotion,
                    intensity));
            }
        }
        return lines;
    }

    private static string? Lookup(IReadOnlyDictionary<string, string>? map, string speaker)
        => map is not null && map.TryGetValue(speaker, out var voiceId) && voiceId.Length > 0 ? voiceId : null;

    /// <summary>角色名归一化：去掉空白与全角空格，其余原样保留。</summary>
    public static string Normalize(string? name)
        => (name ?? string.Empty).Replace(" ", string.Empty).Replace("\u3000", string.Empty).Trim();
}
