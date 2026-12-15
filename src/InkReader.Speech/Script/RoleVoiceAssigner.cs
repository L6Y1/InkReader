namespace InkReader.Speech;

/// <summary>
/// 给没有显式指定音色的角色挑音色：先按性别，再按年龄，同性别内尽量不重复。
///
/// 挑选分两步，顺序不能反：
/// 1. 圈范围：只看同性别、年龄感说得过去的音色（与角色年龄相差不超过一档）。男角色配男声、
///    女角色配女声，童声留给儿童、宽厚音留给老年；只有这个范围里一个音色都没有时才放宽。
///    有档位概念的平台（规范 v2.6 §3.11）再叠一层：**只在本档位里挑，绝不跨档**，
///    免得「为了省钱」挑到贵档，或者反过来；本档没有该性别的音色时落到本档默认男 / 女声。
/// 2. 在范围里排序：还没人用的优先，其次年龄最接近，再次设置里的默认音色，
///    最后目录顺序（保证同样输入永远得到同样结果）。
///    范围里的音色都被占了才允许复用，宁可两个同龄角色同音，也不把童声配给老者。
///
/// 旁白音色默认不分配给角色（旁白一开口就该和角色不同），只有同性别音色全被占完时才让步。
/// 本书映射里已有的角色（用户改过的、上一章分配过的、手动跨档选过的）一律不动。
/// </summary>
public static class RoleVoiceAssigner
{
    /// <summary>
    /// 返回「角色名 → 音色 Id」的完整映射：显式映射原样保留，其余角色补上分配结果。
    /// 性别未知的角色不分配，交给调用方落到旁白音色上。
    /// <paramref name="tierId"/> 是自动分配所用的档位（当前设置里的音色档位）；
    /// 为空或目录没有档位概念时在全部音色里挑。
    /// </summary>
    public static Dictionary<string, string> Assign(
        IReadOnlyList<SpeechRole> roles,
        VoiceCatalog catalog,
        IReadOnlyDictionary<string, string>? explicitVoices = null,
        string? tierId = null)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var usage = new Dictionary<string, int>(StringComparer.Ordinal);
        VoiceTierInfo? tier = catalog.HasTiers ? catalog.FindTier(catalog.ResolveTierId(tierId)) : null;

        // 显式映射（用户选过、之前自动分配过的）优先，并先计入占用；跨档的显式映射原样保留
        if (explicitVoices is not null)
        {
            foreach (var (speaker, voiceId) in explicitVoices)
            {
                string name = SpeechScriptBuilder.Normalize(speaker);
                if (name.Length == 0) continue;
                if (catalog.Find(voiceId) is not { } voice) continue;
                map[name] = voice.Id;
                usage[voice.Id] = usage.GetValueOrDefault(voice.Id) + 1;
            }
        }

        foreach (var role in roles)
        {
            string name = SpeechScriptBuilder.Normalize(role.Name);
            if (name.Length == 0 || name == SpeechScript.NarratorSpeaker) continue;
            if (map.ContainsKey(name)) continue;
            if (Pick(role, catalog, usage, tier) is not { } voiceId) continue;
            map[name] = voiceId;
            usage[voiceId] = usage.GetValueOrDefault(voiceId) + 1;
        }

        return map;
    }

    /// <summary>年龄相差一档以内算「同一段位」的音色：青年角色也可以用少年音或中年音。</summary>
    private const int AgeBand = 1;

    private static string? Pick(SpeechRole role, VoiceCatalog catalog, Dictionary<string, int> usage, VoiceTierInfo? tier)
    {
        if (role.Gender == RoleGender.Unknown) return null;

        VoiceGender gender = role.Gender == RoleGender.Male ? VoiceGender.Male : VoiceGender.Female;
        var scoped = catalog.Voices
            .Select((voice, index) => (voice, index))
            .Where(x => tier is null || string.Equals(x.voice.TierId, tier.Id, StringComparison.Ordinal))
            .ToArray();
        if (scoped.Length == 0) return null;

        var byGender = scoped.Where(x => x.voice.Gender == gender).ToArray();
        if (byGender.Length == 0)
        {
            // 有档位时绝不跨档，也不硬塞异性的声音：落到本档的默认男 / 女声
            if (tier is not null)
            {
                string preset = catalog.DefaultFor(gender, tier.Id);
                return scoped.Any(x => x.voice.Id == preset) ? preset : null;
            }
            // 没有档位概念的平台：退一步不限性别，至少别把人晾着
            byGender = scoped;
        }

        // 旁白音色先排除，只有实在没有别的可用时才允许角色和旁白同音
        string narratorId = tier?.NarratorVoiceId ?? catalog.NarratorVoiceId;
        var withoutNarrator = byGender.Where(x => x.voice.Id != narratorId).ToArray();
        if (withoutNarrator.Length > 0) byGender = withoutNarrator;

        int rank = AgeGroups.Rank(role.Age);
        var scored = byGender
            .Select(x => (x.voice, x.index, distance: Math.Abs(AgeGroups.Rank(x.voice.Age) - rank)))
            .ToArray();
        var band = scored.Where(x => x.distance <= AgeBand).ToArray();
        var pool = band.Length > 0 ? band : scored;   // 同性别里没有相邻档位的音色，只好放宽
        string preferred = catalog.DefaultFor(gender, tier?.Id);   // 当前档位的默认男声 / 女声

        return pool
            .OrderBy(x => usage.GetValueOrDefault(x.voice.Id))   // 先挑没人用的
            .ThenBy(x => x.distance)                            // 再挑年龄最接近的
            .ThenByDescending(x => x.voice.Id == preferred)     // 同类角色里的第一个用默认音色
            .ThenBy(x => x.index)
            .Select(x => x.voice.Id)
            .FirstOrDefault();
    }
}
