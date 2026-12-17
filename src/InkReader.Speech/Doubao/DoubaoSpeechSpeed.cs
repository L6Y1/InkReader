namespace InkReader.Speech.Doubao;

/// <summary>
/// 界面语速刻度（−10～10）到豆包 3.0 <c>voice_settings.speed</c>（0.5～2.0，默认 1.0）的映射。
/// 采用对称倍率：<c>2^(刻度 / 10)</c>，四舍五入到两位小数。
/// </summary>
public static class DoubaoSpeechSpeed
{
    public const int MinPercent = -10;
    public const int MaxPercent = 10;

    public static double Map(int speedPercent)
    {
        int clamped = Math.Clamp(speedPercent, MinPercent, MaxPercent);
        double speed = Math.Pow(2, clamped / 10.0);
        return Math.Round(speed, 2, MidpointRounding.AwayFromZero);
    }
}
