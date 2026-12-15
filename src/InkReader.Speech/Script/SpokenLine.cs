namespace InkReader.Speech;

/// <summary>
/// 一条待合成的朗读单位：一句原文 + 已解析好的音色 + 所属对白段的情感（旁白为未标注）。
/// </summary>
public sealed record SpokenLine(
    int Index,
    string Speaker,
    string VoiceId,
    string Text,
    int ChapterOffset,
    SpeechEmotion Emotion = SpeechEmotion.Unspecified,
    int EmotionIntensity = Emotions.DefaultIntensity)
{
    /// <summary>这段文字在章节中的结束位置；<see cref="ChapterOffset"/> 未知时为 -1。</summary>
    public int EndOffset => ChapterOffset < 0 ? -1 : ChapterOffset + Text.Length;
}

/// <summary>角色列表里的一项（朗读页签与设置里的默认音色都用它）。</summary>
public sealed record RoleVoice(string Speaker, RoleGender Gender, string VoiceId)
{
    public bool IsNarrator => Speaker == SpeechScript.NarratorSpeaker;
}
