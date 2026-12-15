using CommunityToolkit.Mvvm.ComponentModel;
using InkReader.Speech;

namespace InkReader.App.ViewModels.Speech;

/// <summary>
/// 朗读面板的一条角色记录（界面展示用）：旁白、本章出场的角色，以及本章未出场的固定角色。
/// 由 ReaderViewModel 在章节准备完成后构造，SpeechPanelViewModel 只负责分组与展示。
/// </summary>
public sealed record SpeechRoleEntry(string Speaker, RoleGender Gender, string VoiceId, bool IsFixed, bool IsPresent);

/// <summary>
/// 朗读页签里的一个角色行。当前朗读的角色同时用竖条、底色与文字色标识（不只靠颜色）。
/// </summary>
public partial class RoleVoiceVm : ObservableObject
{
    public required string Speaker { get; init; }

    public required RoleGender Gender { get; init; }

    public required bool IsNarrator { get; init; }

    /// <summary>本章是否出场；未出场的固定角色只展示、不参与朗读。</summary>
    public required bool IsPresent { get; init; }

    /// <summary>圆形头像里的字：取角色名第一个字。</summary>
    public string Initial => Speaker.Length == 0 ? "？" : Speaker[..1];

    /// <summary>固定角色独有的「本章未出场」状态：头像淡、名字用次要文字色。</summary>
    public bool IsMissing => IsFixed && !IsPresent;

    /// <summary>旁白没有图钉按钮。</summary>
    public bool HasPin => !IsNarrator;

    public string PinTooltip => IsFixed ? "删除固定角色" : "设为固定角色";

    [ObservableProperty]
    private bool _isFixed;

    [ObservableProperty]
    private string _voiceId = string.Empty;

    [ObservableProperty]
    private string _voiceName = string.Empty;

    /// <summary>副行文字：角色为「音色名[ · 档位短名] · 女声/男声」，旁白只有音色名。</summary>
    [ObservableProperty]
    private string _subtitle = string.Empty;

    [ObservableProperty]
    private bool _isCurrent;

    /// <summary>当前朗读角色右侧的状态文字：正在读 / 已暂停。</summary>
    [ObservableProperty]
    private string _stateLabel = "正在读";

    partial void OnIsFixedChanged(bool value)
    {
        OnPropertyChanged(nameof(IsMissing));
        OnPropertyChanged(nameof(PinTooltip));
    }
}
