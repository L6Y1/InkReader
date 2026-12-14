namespace InkReader.Speech;

/// <summary>
/// 把「章节脚本」变成「每句一条、音色已定」的播放队列。
///
/// 音色解析顺序：本书角色映射 → 角色性别默认 → 旁白默认。
/// 目录里不存在的音色 Id（换过平台或旧配置）自动落回默认值，不会让播放卡住。
/// </summary>
public sealed class SpeechScriptBuilder(VoiceCatalog catalog, int maxTextLength = SentenceSplitter.DefaultMaxLength)
{
    public VoiceCatalog Catalog => catalog;

    /// <summary>角色表，旁白永远排第一项，方便界面直接展示。</summary>
    public IReadOnlyList<RoleVoice> BuildRoster(
        SpeechScript script,
        IReadOnlyDictionary<string, string>? roleVoices = null)
    {
        var roster = new List<RoleVoice>
        {
            new(SpeechScript.NarratorSpeaker, RoleGender.Unknown, catalog.Coerce(
                Lookup(roleVoices, SpeechScript.NarratorSpeaker), VoiceGender.Unspecified)),
        };

        var genders = script.Roles
            .GroupBy(r => Normalize(r.Name), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        foreach (var segment in script.Segments)
        {
            string speaker = Normalize(segment.Speaker);
            if (speaker.Length == 0 || speaker == SpeechScript.NarratorSpeaker) continue;
            if (roster.Any(r => r.Speaker == speaker)) continue;

            RoleGender gender = genders.TryGetValue(speaker, out var role) ? role.Gender : RoleGender.Unknown;
            roster.Add(new RoleVoice(speaker, gender, ResolveVoice(speaker, gender, roleVoices)));
        }
        return roster;
    }

    /// <summary>把脚本切成播放队列。空文本或空脚本返回空列表。</summary>
    public IReadOnlyList<SpokenLine> Build(
        SpeechScript script,
        IReadOnlyDictionary<string, string>? roleVoices = null)
    {
        var genders = script.Roles
            .GroupBy(r => Normalize(r.Name), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        var lines = new List<SpokenLine>();
        foreach (var segment in script.Segments)
        {
            string speaker = Normalize(segment.Speaker);
            bool narrator = speaker.Length == 0 || speaker == SpeechScript.NarratorSpeaker;
            RoleGender gender = !narrator && genders.TryGetValue(speaker, out var role) ? role.Gender : RoleGender.Unknown;
            string voiceId = narrator
                ? catalog.Coerce(Lookup(roleVoices, SpeechScript.NarratorSpeaker), VoiceGender.Unspecified)
                : ResolveVoice(speaker, gender, roleVoices);

            foreach (var chunk in SentenceSplitter.Split(segment.Text, maxTextLength))
            {
                int offset = segment.ChapterOffset < 0 ? -1 : segment.ChapterOffset + chunk.Start;
                lines.Add(new SpokenLine(
                    lines.Count,
                    narrator ? SpeechScript.NarratorSpeaker : speaker,
                    voiceId,
                    chunk.Text,
                    offset));
            }
        }
        return lines;
    }

    private string ResolveVoice(string speaker, RoleGender gender, IReadOnlyDictionary<string, string>? roleVoices)
    {
        if (catalog.Find(Lookup(roleVoices, speaker)) is { } mapped) return mapped.Id;
        return catalog.DefaultFor(ToVoiceGender(gender));
    }

    private static VoiceGender ToVoiceGender(RoleGender gender) => gender switch
    {
        RoleGender.Male => VoiceGender.Male,
        RoleGender.Female => VoiceGender.Female,
        _ => VoiceGender.Unspecified,
    };

    private static string? Lookup(IReadOnlyDictionary<string, string>? map, string speaker)
        => map is not null && map.TryGetValue(speaker, out var voiceId) && voiceId.Length > 0 ? voiceId : null;

    /// <summary>角色名归一化：去掉空白与全角空格，其余原样保留。</summary>
    public static string Normalize(string? name)
        => (name ?? string.Empty).Replace(" ", string.Empty).Replace("\u3000", string.Empty).Trim();
}
