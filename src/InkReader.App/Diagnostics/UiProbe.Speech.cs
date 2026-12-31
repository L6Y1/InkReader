#if DEBUG
using System.Globalization;
using System.IO;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using InkReader.App.Views;
using InkReader.App.Views.Settings;
using InkReader.App.Services;
using InkReader.App.Services.Speech;
using InkReader.App.Text;
using InkReader.App.ViewModels;
using InkReader.App.ViewModels.Settings;
using InkReader.App.ViewModels.Speech;
using InkReader.Core.Replacement;
using InkReader.Core.Rules;
using InkReader.Core.Toc;
using InkReader.Core.Settings;
using InkReader.Speech;
using InkReader.Speech.Doubao;
using InkReader.Speech.Tencent;
using InkReader.Data.Services;
using PathShape = System.Windows.Shapes.Path;
using Typo = InkReader.Core.Settings.Typography;
using Controls = InkReader.App.Controls;

namespace InkReader.App.Diagnostics;

internal sealed partial class UiProbe
{
    /// <summary>
    /// 朗读页签（规范 v2.7 §3.12）：5 个页签单行不截断、三张角色面板与固定高 176 / 组内搜索 /
    /// 固定与删除 / 音色选择子页（与设置共用的选择器固定高 240）/ 未配置密钥时可去设置。
    /// 播放态用视图模型属性模拟，不联网、不出声；固定表的改动用临时库，结束后恢复。
    /// </summary>
    private async Task DumpTtsPanelAsync(List<string> lines, string dir)
    {
        _shell.OpenDrawer(DrawerTab.Tts);
        await Task.Delay(450);
        var panel = Drawer.PanelTts;

        // ① 5 个页签在抽屉宽度内单行放下
        var seg = Drawer.SegBar;
        double maxRight = 0;
        foreach (var child in seg.Children.OfType<FrameworkElement>())
        {
            var pt = child.TranslatePoint(new Point(child.ActualWidth, 0), seg);
            maxRight = Math.Max(maxRight, pt.X);
        }
        bool fit = seg.Children.Count == 5 && maxRight <= seg.ActualWidth + 0.5;
        lines.Add($"① 页签: 段数={seg.Children.Count} 最右={maxRight:0} 可用={seg.ActualWidth:0} {(fit ? "OK" : "FAIL")}");

        // ② 未开始（系统朗读）：四态里的「系统朗读未开始」——显示「开始朗读」与切换 AI 卡，还没有角色；
        //    平台角标不显示（系统音色与云平台无关，BUG-18）；状态徽标「未开始」
        await Settings.SpeechSettings!.SetModeAsync(TtsReadMode.System);
        await Task.Delay(200);
        bool idle = panel.SpeechStartButton.Visibility == Visibility.Visible
                    && Reader.SpeechPhase == SpeechHomePhase.System
                    && panel.SpeechSystemPane.Visibility == Visibility.Visible
                    && panel.SpeechSwitchAiButton.Visibility == Visibility.Visible
                    && panel.SpeechPillLabel.Text == "未开始"
                    && panel.SpeechStageLabel.Text == "使用系统自带语音，无需配置"
                    && !Reader.Speech.HasRoles
                    && Reader.Speech.FixedGroup.Total == 0
                    && Reader.Speech.TempGroup.Total == 0
                    && panel.SpeechProviderBadge.Visibility != Visibility.Visible;
        lines.Add($"② 未开始(系统朗读): 阶段={Reader.SpeechPhase} 开始按钮={panel.SpeechStartButton.Visibility} 切换AI卡={panel.SpeechSwitchAiButton.Visibility} "
                  + $"徽标=「{panel.SpeechPillLabel.Text}」 服务行=「{panel.SpeechStageLabel.Text}」 有角色={Reader.Speech.HasRoles} "
                  + $"平台角标={panel.SpeechProviderBadge.Visibility} {(idle ? "OK" : "FAIL")}");
        Snap(dir, "14-drawer-tts-idle.png");

        // ③ 播放态（模拟）：四态里的「播放中」——三张角色面板（旁白 / 固定角色 / 临时角色）+ 固定高 176 + 搜索 + 固定操作
        var catalog = Reader.Speech.Catalog;
        await Settings.SpeechSettings!.SetModeAsync(TtsReadMode.Cloud);
        Reader.Speech.LoadRoster(
        [
            new SpeechRoleEntry(SpeechScript.NarratorSpeaker, RoleGender.Unknown, catalog.NarratorVoiceId, IsFixed: false, IsPresent: true),
            new SpeechRoleEntry("林晚", RoleGender.Female, "403019", IsFixed: false, IsPresent: true),
            new SpeechRoleEntry("沈知白", RoleGender.Male, "402002", IsFixed: true, IsPresent: true),
            new SpeechRoleEntry("周伯", RoleGender.Unknown, catalog.NarratorVoiceId, IsFixed: true, IsPresent: false),
        ]);
        Reader.Speech.SetCurrentSpeaker("林晚");
        Reader.IsTtsActive = true;
        Reader.TtsSpeaker = "林晚";
        Reader.TtsVoiceName = catalog.NameOf("403019");
        Reader.TtsLinePreview = "你当真以为，那封信是我写的？那你把砚台底下压着的东西，当什么。";
        Reader.TtsLineIndex = 1;
        Reader.TtsLineCount = 4;
        await Task.Delay(250);

        var tempRole = Reader.Speech.TempGroup.Present[0];
        // 播放中副行：第 N 页 · 第 2 / 4 段 · 约剩 8 分钟（(4-1)×2.6≈7.8 向上取整）
        int remain = ReaderViewModel.EstimateRemainMinutes(4, 1);
        bool panelsOk = Reader.Speech.HasRoles
                        && Reader.SpeechPhase == SpeechHomePhase.Playing
                        && panel.SpeechPlayingPane.Visibility == Visibility.Visible
                        && panel.SpeechPillLabel.Text == "正在朗读"
                        && panel.SpeechStageLabel.Text == $"第 {Reader.CurrentPage?.PageIndex + 1 ?? 0} 页 · 第 2 / 4 段 · 约剩 {remain} 分钟"
                        && remain == 8
                        && panel.SpeechPlayNote.Visibility == Visibility.Visible
                        && panel.SpeechStopButton.Visibility == Visibility.Visible
                        && panel.SpeechPauseButton.Visibility == Visibility.Visible
                        && Reader.Speech.Narrator is not null
                        && Reader.Speech.FixedGroup.Present.Count == 1
                        && Reader.Speech.FixedGroup.Missing.Count == 1
                        && Reader.Speech.TempGroup.Present.Count == 1
                        && panel.SpeechFixedDivider.Visibility == Visibility.Visible
                        && panel.SpeechFixedCountLabel.Text == "2"
                        && panel.SpeechTempCountLabel.Text == "1"
                        && tempRole.IsCurrent
                        && panel.SpeechProviderBadge.Visibility == Visibility.Visible;
        bool heightsOk = Math.Abs(panel.SpeechFixedListScroller.ActualHeight - 176) < 1.5
                         && Math.Abs(panel.SpeechTempListScroller.ActualHeight - 176) < 1.5;
        lines.Add($"③ 角色面板: 阶段={Reader.SpeechPhase} 徽标=「{panel.SpeechPillLabel.Text}」 服务副行=「{panel.SpeechStageLabel.Text}」 "
                  + $"固定出场={Reader.Speech.FixedGroup.Present.Count} 未出场={Reader.Speech.FixedGroup.Missing.Count} "
                  + $"临时={Reader.Speech.TempGroup.Present.Count} 计数={panel.SpeechFixedCountLabel.Text}/{panel.SpeechTempCountLabel.Text} "
                  + $"当前角色={tempRole.IsCurrent} 角标={panel.SpeechProviderBadge.Visibility} "
                  + $"列表高={panel.SpeechFixedListScroller.ActualHeight:0}/{panel.SpeechTempListScroller.ActualHeight:0} "
                  + $"{(panelsOk && heightsOk ? "OK" : "FAIL")}");

        // 组内搜索：只筛本组、计数变「命中 / 总数」、无命中给文案且高度不变、清空恢复
        Reader.Speech.FixedGroup.Query = "沈";
        await Task.Delay(120);
        string searchCount = panel.SpeechFixedCountLabel.Text;
        bool searchOk = Reader.Speech.FixedGroup.Present.Count == 1
                        && Reader.Speech.FixedGroup.Missing.Count == 0
                        && searchCount == "1 / 2"
                        && panel.SpeechFixedDivider.Visibility != Visibility.Visible
                        && (panel.SpeechFixedPresentList.Tag as string) == "沈";
        Reader.Speech.FixedGroup.Query = "无此人";
        await Task.Delay(120);
        bool noMatchOk = Reader.Speech.FixedGroup.ShowEmpty
                         && panel.SpeechFixedEmpty.Visibility == Visibility.Visible
                         && panel.SpeechFixedEmpty.Text == "没有匹配的固定角色"
                         && Math.Abs(panel.SpeechFixedListScroller.ActualHeight - 176) < 1.5;
        Reader.Speech.FixedGroup.Query = string.Empty;
        await Task.Delay(120);
        lines.Add($"④ 组内搜索: 命中计数={searchCount} 无命中={panel.SpeechFixedEmpty.Text} "
                  + $"搜索联动={(searchOk && noMatchOk ? "OK" : "FAIL")}");

        // 固定 / 删除固定：临时角色移入固定组出场段，删除后落回临时组
        await Reader.Speech.ToggleFixedCommand.ExecuteAsync(tempRole);
        await Task.Delay(150);
        bool pinOk = tempRole.IsFixed
                     && Reader.Speech.FixedGroup.Present.Count == 2
                     && Reader.Speech.FixedGroup.Missing.Count == 1
                     && Reader.Speech.FixedGroup.CountText == "3"
                     && Reader.Speech.TempGroup.Total == 0
                     && Reader.Speech.TempGroup.EmptyText == "本章角色都已设为固定。"
                     && tempRole.PinTooltip == "删除固定角色";
        await Reader.Speech.ToggleFixedCommand.ExecuteAsync(tempRole);
        await Task.Delay(150);
        bool unpinOk = !tempRole.IsFixed
                       && Reader.Speech.FixedGroup.Total == 2
                       && Reader.Speech.TempGroup.Total == 1
                       && tempRole.PinTooltip == "设为固定角色";
        lines.Add($"⑤ 固定/删除: 设为固定={Reader.Speech.FixedGroup.Total} 删除后临时={Reader.Speech.TempGroup.Total} "
                  + $"{(pinOk && unpinOk ? "OK" : "FAIL")}");
        Snap(dir, "14b-drawer-tts-playing.png");

        SetThemeForProbe("夜间");
        await Task.Delay(350);
        Snap(dir, "14c-drawer-tts-night.png");
        SetThemeForProbe("纸白");
        await Task.Delay(250);

        // ⑥ 音色选择子页：与角色列表互斥、共用选择器固定高 228、选定自动返回并只改本章临时音色
        Reader.Speech.OpenRolePickerCommand.Execute(tempRole);
        await Task.Delay(350);
        int expectedOptions = catalog.VoicesIn(catalog.ResolveTierId(Settings.SpeechSettings!.TierId)).Count;
        var picker = panel.SpeechPickPicker;
        bool pickOpen = Reader.Speech.IsPickingVoice
                        && panel.SpeechHomeScroll.Visibility != Visibility.Visible
                        && panel.SpeechPickScroll.Visibility == Visibility.Visible
                        && panel.SpeechPickName.Text == "林晚"
                        && panel.SpeechPickSub.Text == $"临时角色 · 当前 {Reader.Speech.VoiceLabel(tempRole.VoiceId)}"
                        && panel.SpeechPickNote.Text.StartsWith("选定音色后自动返回角色列表")
                        && Reader.Speech.Picker.Options.Count == expectedOptions
                        && Reader.Speech.Picker.TierChips.Count == catalog.Tiers.Count + 1
                        && Reader.Speech.Picker.HasTierFilter
                        && Reader.Speech.Picker.ShowTierSummary
                        && picker.TierChipList.Visibility == Visibility.Visible
                        && Reader.Speech.Picker.Options.Count(o => o.IsCurrent) == 1
                        && Math.Abs(picker.VoiceListScroller.ActualHeight - 228) < 1.5;
        lines.Add($"⑥ 选择子页: 列表页可见={panel.SpeechHomeScroll.Visibility} 子页可见={panel.SpeechPickScroll.Visibility} "
                  + $"角色={panel.SpeechPickName.Text} 副行=\"{panel.SpeechPickSub.Text}\" 可选音色={Reader.Speech.Picker.Options.Count} "
                  + $"列表高={picker.VoiceListScroller.ActualHeight:0} {(pickOpen ? "OK" : "FAIL")}");
        Snap(dir, "14e-drawer-tts-pick.png");

        var picked = Reader.Speech.Picker.Options.First(o => !o.IsCurrent);
        Reader.Speech.Picker.SelectCommand.Execute(picked);
        await Task.Delay(300);
        bool pickSelectOk = !Reader.Speech.IsPickingVoice
                            && panel.SpeechHomeScroll.Visibility == Visibility.Visible
                            && panel.SpeechPickScroll.Visibility != Visibility.Visible
                            && tempRole.VoiceId == picked.Id
                            && Reader.Speech.TempGroup.Present.Count == 1;
        lines.Add($"⑦ 选定音色: 临时角色音色={tempRole.VoiceId} 期望={picked.Id} 返回列表={panel.SpeechHomeScroll.Visibility} "
                  + $"{(pickSelectOk ? "OK" : "FAIL")}");

        // ⑧ 未配置密钥：走一次真实的「开始朗读」，应出提示条与「打开设置」，不启动播放；
        //    四态应落在「未配置」（清单：SecretId / SecretKey 尚未填写；主按钮是去完成设置而非开始朗读）
        Reader.IsTtsActive = false;
        Reader.Speech.Clear();
        await Task.Delay(120);
        await Reader.ToggleTtsCommand.ExecuteAsync(null);
        await Task.Delay(350);
        bool nokeyChecklistOk = Reader.SpeechPhase == SpeechHomePhase.Unconfigured
                                && panel.SpeechUnconfiguredPane.Visibility == Visibility.Visible
                                && panel.SpeechGoSetupButton.IsVisible
                                && !panel.SpeechStartButton.IsVisible
                                && panel.SpeechPillLabel.Text == "待配置"
                                && Reader.SpeechChecklist.Count == 1
                                && Reader.SpeechChecklist[0].Title == "SecretId / SecretKey"
                                && !Reader.SpeechChecklist[0].IsOk
                                && Reader.SpeechChecklistLeft == 1
                                && panel.SpeechChecklistHead.Text == "开始前还差 1 项"
                                && panel.SpeechStageLabel.Text == "还需要 1 项配置才能开始";
        bool nokeyOk = Reader.HasSpeechError
                       && Reader.SpeechErrorCanOpenSettings
                       && panel.SpeechSettingsButton.IsVisible
                       && !Reader.IsTtsActive
                       && Reader.TtsLineCount == 4;
        lines.Add($"⑧ 未配置: 阶段={Reader.SpeechPhase} 清单={Reader.SpeechChecklist.Count} 行=「{panel.SpeechChecklistHead.Text}」 "
                  + $"主按钮=去设置:{panel.SpeechGoSetupButton.IsVisible} 徽标=「{panel.SpeechPillLabel.Text}」 服务副行=「{panel.SpeechStageLabel.Text}」 "
                  + $"HasError={Reader.HasSpeechError} 可去设置={Reader.SpeechErrorCanOpenSettings} "
                  + $"按钮={panel.SpeechSettingsButton.IsVisible} 播放中={Reader.IsTtsActive} 段数={Reader.TtsLineCount} "
                  + $"{(nokeyOk && nokeyChecklistOk ? "OK" : "FAIL")}");
        Snap(dir, "14d-drawer-tts-nokey.png");

        // ⑨ 豆包平台，未填密钥、目录为空：角标换豆包、常驻目录提示条出现，点「开始朗读」先报缺 API Key 不新增第二条
        await Settings.SpeechSettings!.SetProviderAsync(DoubaoVoiceCatalog.ProviderId);
        await Task.Delay(350);
        bool doubaoBadgeOk = Reader.Speech.ProviderBadge == "豆包 3.0 · 24k"
                             && Reader.Speech.ProviderName == DoubaoVoiceCatalog.DisplayName
                             && Reader.ShowCatalogMissing
                             && panel.SpeechCatalogMissingBanner.Visibility == Visibility.Visible
                             && panel.SpeechCatalogMissingLabel.Text == Reader.CatalogMissingText
                             && panel.SpeechCatalogSettingsButton.Visibility == Visibility.Visible
                             && Reader.SpeechPhase == SpeechHomePhase.Unconfigured
                             && Reader.SpeechChecklist.Count == 2
                             && Reader.SpeechChecklistLeft == 2
                             && panel.SpeechChecklistHead.Text == "开始前还差 2 项"
                             && panel.SpeechStageLabel.Text == "还需要 2 项配置才能开始";
        lines.Add($"⑨ 豆包目录未获取: 阶段={Reader.SpeechPhase} 清单={Reader.SpeechChecklist.Count} 行=「{panel.SpeechChecklistHead.Text}」 "
                  + $"角标=\"{Reader.Speech.ProviderBadge}\" 平台=\"{Reader.Speech.ProviderName}\" "
                  + $"常驻提示条={panel.SpeechCatalogMissingBanner.Visibility} 文案=「{panel.SpeechCatalogMissingLabel.Text}」 "
                  + $"打开设置按钮={panel.SpeechCatalogSettingsButton.Visibility} "
                  + $"{(doubaoBadgeOk ? "OK" : "FAIL")}");

        await Reader.ToggleTtsCommand.ExecuteAsync(null);
        await Task.Delay(350);
        const string missingApiKeyText = "AI 分角色朗读需要先填写火山引擎豆包 3.0 的 API Key，请到「设置 · 朗读」里填写。";
        bool doubaoNoKeyOk = Reader.HasSpeechError
                             && Reader.SpeechErrorText == missingApiKeyText
                             && Reader.SpeechErrorCanOpenSettings
                             && panel.SpeechErrorLabel.Visibility == Visibility.Visible
                             && panel.SpeechErrorLabel.Text == missingApiKeyText
                             && panel.SpeechSettingsButton.Visibility == Visibility.Visible
                             && !Reader.IsTtsActive
                             && Reader.ShowCatalogMissing
                             && panel.SpeechCatalogMissingBanner.Visibility == Visibility.Visible;
        lines.Add($"⑩ 豆包缺 API Key: HasError={Reader.HasSpeechError} 文案=「{Reader.SpeechErrorText}」 "
                  + $"错误条={panel.SpeechErrorLabel.Visibility} 去设置={panel.SpeechSettingsButton.Visibility} "
                  + $"提示条={panel.SpeechCatalogMissingBanner.Visibility} 播放中={Reader.IsTtsActive} "
                  + $"{(doubaoNoKeyOk ? "OK" : "FAIL")}");
        await WaitToastGoneAsync();
        Snap(dir, "14f-drawer-tts-doubao-missing.png");

        // ⑪ 目录为空时点角色行：不进子页，只 toast 提示去刷新音色列表
        Reader.Speech.LoadRoster(
        [
            new SpeechRoleEntry(SpeechScript.NarratorSpeaker, RoleGender.Unknown, string.Empty, IsFixed: false, IsPresent: true),
            new SpeechRoleEntry("林晚", RoleGender.Female, "multi_female_xiaohe_v3_uranus_bigtts", IsFixed: false, IsPresent: true),
        ]);
        await Task.Delay(150);
        var doubaoRole = Reader.Speech.TempGroup.Present[0];
        Reader.Speech.OpenRolePickerCommand.Execute(doubaoRole);
        await Task.Delay(200);
        const string missingCatalogToast = "音色列表未获取，请先到「设置 · 朗读」刷新音色列表";
        bool roleToastOk = !Reader.Speech.IsPickingVoice
                           && panel.SpeechHomeScroll.Visibility == Visibility.Visible
                           && _shell.ToastMessage == missingCatalogToast;
        lines.Add($"⑪ 角色行(目录空): 进子页={Reader.Speech.IsPickingVoice} 列表页={panel.SpeechHomeScroll.Visibility} "
                  + $"toast=「{_shell.ToastMessage}」 {(roleToastOk ? "OK" : "FAIL")}");

        // ⑫ 顶栏齿轮打开设置首页；朗读页签「打开设置」直达「设置 · 朗读」二级面板（携 settingsPage = voice）
        Reader.OpenSettingsCommand.Execute(null);
        await Task.Delay(400);
        bool gearHomeOk = _shell.IsSettingsTab && Settings.IsHomeOpen && !Settings.IsVoiceOpen;
        Reader.OpenVoiceSettingsCommand.Execute(null);
        await Task.Delay(500);
        var subVoice = Drawer.PanelSetHost.SubVoice;
        bool voiceDirectOk = _shell.IsSettingsTab && Settings.IsVoiceOpen
                             && Settings.VoicePanel is { IsDoubaoProvider: true }
                             && subVoice.DoubaoCredentials.Visibility == Visibility.Visible
                             && subVoice.DoubaoDirectoryCard.Visibility == Visibility.Visible;
        lines.Add($"⑫ 打开设置: 顶栏齿轮首页={gearHomeOk} 设置页签={_shell.IsSettingsTab} 朗读二级={Settings.IsVoiceOpen} "
                  + $"豆包平台={Settings.VoicePanel?.IsDoubaoProvider} 凭据区={subVoice.DoubaoCredentials.Visibility} "
                  + $"目录卡={subVoice.DoubaoDirectoryCard.Visibility} {(gearHomeOk && voiceDirectOk ? "OK" : "FAIL")}");

        Settings.BackToHomeCommand.Execute(null);
        _shell.CloseDrawer();
        await Task.Delay(200);

        // 还原：平台回到腾讯云、朗读方式回到系统朗读，面板回到空态，不影响后续截图
        await Settings.SpeechSettings!.SetProviderAsync(TencentVoiceCatalog.ProviderId);
        await Settings.SpeechSettings.SetModeAsync(TtsReadMode.System);
        Reader.IsTtsActive = false;
        Reader.Speech.Clear();
        _shell.CloseDrawer();
        await Task.Delay(300);
    }

    /// <summary>设置 · 朗读（规范 v2.4 §3.9）：两组模式、在线服务与密钥、默认音色、缓存。</summary>
    private async Task DumpVoiceSettingsAsync(string dir)
    {
        var lines = new List<string>();
        _shell.OpenDrawer(DrawerTab.Settings);
        await Task.Delay(300);
        Settings.OpenVoiceCommand.Execute(null);
        await Task.Delay(500);
        PanelSet.ScrollToTop();
        var voice = Drawer.PanelSetHost.SubVoice;
        Snap(dir, "15-settings-voice.png");

        var panel = Settings.VoicePanel!;
        // v2.9 二级页签：默认落在「语音服务」，朗读方式 / 在线服务 / 凭据 / 目录卡都在这一页
        bool tabsOk = Settings.IsVoiceServiceTab && !Settings.IsVoiceVoicesTab
                      && voice.VoiceTabService.IsChecked == true
                      && voice.VoiceServicePane.Visibility == Visibility.Visible
                      && voice.VoiceVoicesPane.Visibility == Visibility.Collapsed
                      && voice.ModeHintLabel.Text == "系统朗读离线可用、整页单一音色；AI 分角色需要联网与密钥。";
        bool mode = panel.IsSystemMode && !panel.IsCloudMode;
        bool voices = panel.DefaultSlots.Count == 3
                      && panel.DefaultSlots.All(s => s.VoiceName.Length > 0)
                      && panel.NarratorVoiceId is { Length: > 0 };
        bool presets = panel.Presets.Count == AiServicePresets.All.Count;
        bool cloudHidden = voice.CloudBlock.Visibility == Visibility.Collapsed;
        lines.Add($"① 面板: 系统方式={panel.IsSystemMode} 云端方式={panel.IsCloudMode} 页签=服务:{Settings.IsVoiceServiceTab}/音色:{Settings.IsVoiceVoicesTab} "
                  + $"服务页={voice.VoiceServicePane.Visibility} 音色页={voice.VoiceVoicesPane.Visibility} 说明=「{voice.ModeHintLabel.Text}」 "
                  + $"默认音色项={panel.DefaultSlots.Count} 预设项={panel.Presets.Count} "
                  + $"在线服务块={voice.CloudBlock.Visibility} "
                  + $"{(mode && voices && presets && cloudHidden && tabsOk ? "OK" : "FAIL")}");
        lines.Add($"② 密钥: 腾讯云={panel.TencentMaskText} AI={panel.AiKeyMaskText} "
                  + $"{(panel.TencentMaskText.Length > 0 && panel.AiKeyMaskText.Length > 0 ? "OK" : "FAIL")}");

        // 切到 AI 分角色：在线服务 / 默认音色 / 缓存这一块才出现
        panel.IsCloudMode = true;
        await Task.Delay(500);
        bool cloudShown = voice.CloudBlock.Visibility == Visibility.Visible;
        lines.Add($"③ AI 分角色: 在线服务块={voice.CloudBlock.Visibility} "
                  + $"{(cloudShown ? "OK" : "FAIL")}");

        voice.SaveServiceButton.BringIntoView();
        await Task.Delay(400);
        Snap(dir, "15b-settings-voice-service.png");

        // 切到「音色与缓存」页签：音色档位 / 播放语速 / 默认音色 / 缓存都在这一页
        Settings.SelectVoiceTab(SettingsViewModel.VoiceTab.Voices);
        await Task.Delay(350);
        bool voicesTabOk = Settings.IsVoiceVoicesTab && !Settings.IsVoiceServiceTab
                           && voice.VoiceTabVoices.IsChecked == true
                           && voice.VoiceVoicesPane.Visibility == Visibility.Visible
                           && voice.VoiceServicePane.Visibility == Visibility.Collapsed;
        lines.Add($"③b 页签切换: 音色与缓存={Settings.IsVoiceVoicesTab} 音色页={voice.VoiceVoicesPane.Visibility} "
                  + $"服务页={voice.VoiceServicePane.Visibility} {(voicesTabOk ? "OK" : "FAIL")}");

        // 默认音色：三行「旁白 / 男声 / 女声」，槽头 44 高显示当前音色；点行就地展开与朗读页签
        // 同一个音色选择器（搜索 + 固定高 228 的列表 + 试听，槽内不显示档位胶囊与说明行）。
        voice.DefaultVoiceList.BringIntoView();
        await Task.Delay(400);
        Snap(dir, "15d-settings-voice-voices.png");
        bool slotsOk = panel.DefaultSlots.Count == 3
                       && panel.DefaultSlots.All(s => s.VoiceName.Length > 0);
        // 槽头 44 高（标题 + 当前音色 + 展开箭头），与原型 v2.9 .slot 一致；容器还含 1px 边框与 8 间距
        var firstSlotRow = voice.DefaultVoiceList.ItemContainerGenerator.ContainerFromIndex(0) as FrameworkElement;
        double slotRowHeight = FindDescendantByName<FrameworkElement>(firstSlotRow, "SlotHead")?.ActualHeight ?? 0;
        bool slotStyleOk = Math.Abs(slotRowHeight - 44) < 1.5
                           && panel.DefaultSlots.All(s => s.Initial.Length == 1);
        lines.Add($"④ 默认音色行: {string.Join(" / ", panel.DefaultSlots.Select(s => $"{s.Label}={s.VoiceName}"))} "
                  + $"槽头高={slotRowHeight:0} 头像字={string.Join("", panel.DefaultSlots.Select(s => s.Initial))} "
                  + $"{(slotsOk && slotStyleOk ? "OK" : "FAIL")}");

        // 展开旁白行：选择器出现，列表高固定 228，无档位胶囊与说明行，当前音色只标一个；槽展开时缓存块收起
        var narrator = panel.DefaultSlots[0];
        panel.ToggleDefaultVoicePickerCommand.Execute(narrator);
        await Task.Delay(500);
        var slotRow = voice.DefaultVoiceList.ItemContainerGenerator.ContainerFromIndex(0);
        var slotPickerView = FindDescendant<VoicePickerView>(slotRow);
        double slotPickerHeight = slotPickerView?.VoiceListScroller.ActualHeight ?? 0;
        int slotOptions = narrator.Picker.Options.Count;
        var pickCatalog = Settings.SpeechSettings!.Catalog;
        int expectedInTier = pickCatalog.VoicesIn(pickCatalog.DefaultTierId).Count;
        bool chipsOk = narrator.Picker.TierChips.Count == pickCatalog.Tiers.Count + 1
                       && narrator.Picker.SelectedTierId == pickCatalog.DefaultTierId
                       && !narrator.Picker.HasTierFilter
                       && !narrator.Picker.ShowTierSummary
                       && slotPickerView?.TierChipList.Visibility == Visibility.Collapsed
                       && slotPickerView?.VoicePickerTierSummary.Visibility == Visibility.Collapsed;
        bool slotPickerOk = narrator.IsExpanded && narrator.Picker.IsOpen
                            && slotOptions == expectedInTier
                            && chipsOk
                            && narrator.FootText == $"已选 {narrator.VoiceName} · 点击任意一行即可切换"
                            && voice.FoldedNote.Visibility == Visibility.Visible
                            && narrator.Picker.Options.Count(o => o.IsCurrent) == 1
                            && Math.Abs(slotPickerHeight - 228) < 1.5;
        lines.Add($"⑤ 默认音色选择器: 展开={narrator.IsExpanded} 音色项={slotOptions} 期望={expectedInTier} "
                  + $"档位胶囊={narrator.Picker.TierChips.Count} 当前档={narrator.Picker.SelectedTierId} "
                  + $"胶囊行={slotPickerView?.TierChipList.Visibility} 说明行={slotPickerView?.VoicePickerTierSummary.Visibility} "
                  + $"槽脚=「{narrator.FootText}」 收起提示={voice.FoldedNote.Visibility} "
                  + $"当前标记={narrator.Picker.Options.Count(o => o.IsCurrent)} 列表高={slotPickerHeight:0} "
                  + $"{(slotPickerOk ? "OK" : "FAIL")}");
        voice.DefaultVoiceList.BringIntoView();
        await Task.Delay(400);
        Snap(dir, "15e-settings-voice-picker.png");

        // 点列表里另一个音色：写库、行上的名字随之变化、选择器收起
        string beforeVoice = Settings.SpeechSettings!.NarratorVoiceId;
        var other = narrator.Picker.Options.First(o => !o.IsCurrent);
        narrator.Picker.SelectCommand.Execute(other);
        await Task.Delay(500);
        bool appliedOk = narrator.VoiceId == other.Id
                         && narrator.VoiceName == other.Name
                         && panel.NarratorVoiceId == other.Id
                         && Settings.SpeechSettings!.NarratorVoiceId == other.Id
                         && !narrator.IsExpanded
                         && voice.FoldedNote.Visibility == Visibility.Collapsed;
        lines.Add($"⑥ 选中默认音色: 行=\"{narrator.Label}={narrator.VoiceName}\" VM={panel.NarratorVoiceId} "
                  + $"存储={Settings.SpeechSettings!.NarratorVoiceId} 收起={!narrator.IsExpanded} "
                  + $"{(appliedOk ? "OK" : "FAIL")}");

        // 还原旁白音色，后面的探针与再次运行都从默认值开始
        await Settings.SpeechSettings.SetDefaultVoiceAsync(VoiceGender.Unspecified, beforeVoice);
        panel.Reload();
        await Task.Delay(300);

        // ⑦ 音色档位（规范 v2.6 §3.11 A）：四档四选一、说明行、切档换默认音色并 toast；切回原档恢复
        voice.TierSegList.BringIntoView();
        // 上一步「选中默认音色」的 toast 会自动挂 2 秒多，等它淡出再截图，免得 toast 文字与已还原的默认行对不上
        for (int i = 0; i < 30 && _shell.IsToastVisible; i++) await Task.Delay(100);
        await Task.Delay(120);
        Snap(dir, "15f-settings-voice-tiers.png");
        bool tierInit = panel.TierOptions.Count == 4
                        && panel.TierOptions[0].IsSelected
                        && Settings.SpeechSettings.TierId == "super2"
                        && panel.TierSummary.StartsWith("23 个音色 · 约 2.5 元/万字", StringComparison.Ordinal);
        var largeOption = panel.TierOptions.First(t => t.Id == "large");
        await panel.SelectTierCommand.ExecuteAsync(largeOption);
        await Task.Delay(400);
        bool tierSwitched = Settings.SpeechSettings.TierId == "large"
                            && largeOption.IsSelected
                            && panel.TierSummary.StartsWith("8 个音色 · 约 1.2 元/万字起", StringComparison.Ordinal)
                            && panel.DefaultSlots.Select(s => s.VoiceName).SequenceEqual(["智斌", "智宇", "智菊"]);
        // 选择器在档位切换后默认停在当前档：展开旁白行看「大模型」筛选（8 项）
        panel.ToggleDefaultVoicePickerCommand.Execute(panel.DefaultSlots[0]);
        await Task.Delay(350);
        bool tierPicker = panel.DefaultSlots[0].Picker.SelectedTierId == "large"
                          && panel.DefaultSlots[0].Picker.Options.Count == 8
                          && panel.DefaultSlots[0].Picker.TierSummary == "大模型 · 8 个音色 · 约 1.2 元/万字起";
        panel.ToggleDefaultVoicePickerCommand.Execute(panel.DefaultSlots[0]);   // 收起
        await Task.Delay(200);
        Snap(dir, "15g-settings-voice-tier-large.png");
        lines.Add($"⑦ 音色档位: 四档={panel.TierOptions.Count} 初始={tierInit} 切到大模型={tierSwitched} "
                  + $"默认行={string.Join(" / ", panel.DefaultSlots.Select(s => s.VoiceName))} "
                  + $"选择器停新档={tierPicker} "
                  + $"{(tierInit && tierSwitched && tierPicker ? "OK" : "FAIL")}");
        // 切回默认档，后续探针与再次运行从默认开始
        await panel.SelectTierCommand.ExecuteAsync(panel.TierOptions.First(t => t.Id == "super2"));
        await Task.Delay(300);
        lines.Add($"⑧ 还原档位: {Settings.SpeechSettings.TierId} 默认行="
                  + $"{string.Join(" / ", panel.DefaultSlots.Select(s => s.VoiceName))} "
                  + $"{(Settings.SpeechSettings.TierId == "super2" && panel.DefaultSlots.Select(s => s.VoiceName).SequenceEqual(["云大渊", "云大围", "云小团"]) ? "OK" : "FAIL")}");

        SetThemeForProbe("夜间");
        await Task.Delay(300);
        Snap(dir, "15c-settings-voice-night.png");
        SetThemeForProbe("纸白");
        await Task.Delay(200);

        // ⑨ 豆包平台（规范 v2.8 §3.13）：切平台 → 凭据区互换、目录状态卡「未获取」、默认音色三行禁用、
        //    单档不显示档位分段只留说明行
        Settings.SelectVoiceTab(SettingsViewModel.VoiceTab.Service);
        await Task.Delay(350);
        PanelSet.ScrollToTop();
        await panel.SelectProviderCommand.ExecuteAsync(DoubaoVoiceCatalog.ProviderId);
        await Task.Delay(450);
        const string missingTierSummary =
            "未获取音色列表 · 约 1.47 元/万字符（30 万字的书约 88 元）· 按输入字符计费，汉字 1 字 = 2 计费字符";
        bool doubaoUnconfigured = panel.IsDoubaoProvider && !panel.IsTencentProvider
                                  && panel.ProviderName == DoubaoVoiceCatalog.DisplayName
                                  && panel.ProviderHint == "单档 3.0 音色，运行时从官方接口拉取音色目录；按输入字符计费。"
                                  && voice.TencentCredentials.Visibility == Visibility.Collapsed
                                  && voice.DoubaoCredentials.Visibility == Visibility.Visible
                                  && voice.DoubaoDirectoryCard.Visibility == Visibility.Visible
                                  && panel.DirectoryTitle == "音色列表未获取"
                                  && panel.DirectoryDetail == "填写 AccessKey 与 SecretKey 并保存后自动拉取"
                                  && !panel.ShowDirectoryAction
                                  && panel.DirectoryIsMuted && !panel.DirectoryIsError
                                  && panel.DefaultSlots.Count == 3
                                  && panel.DefaultSlots.All(s => !s.IsEnabled && s.VoiceName == "未选择")
                                  && panel.DefaultVoiceHint == "音色列表未获取：填写 AccessKey 与 SecretKey 并保存后会自动拉取。"
                                  && panel.TierSummary == missingTierSummary
                                  && !panel.ShowTierSelector
                                  && voice.TierSegHost.Visibility == Visibility.Collapsed
                                  && voice.TierSummaryLabel.Visibility == Visibility.Visible
                                  && _shell.ToastMessage == "语音平台：火山引擎 · 豆包 3.0";
        // 禁用行点了不展开
        panel.ToggleDefaultVoicePickerCommand.Execute(panel.DefaultSlots[0]);
        await Task.Delay(150);
        bool disabledRowOk = panel.DefaultSlots.All(s => !s.IsExpanded) && !panel.DefaultSlots[0].Picker.IsOpen;
        string dividerDetail = DividerGeometry(voice, out bool dividersOk);
        lines.Add($"⑨ 豆包未配置: 平台={panel.ProviderName} 凭据区={voice.TencentCredentials.Visibility}/{voice.DoubaoCredentials.Visibility} "
                  + $"目录卡={voice.DoubaoDirectoryCard.Visibility} 标题=「{panel.DirectoryTitle}」 次行=「{panel.DirectoryDetail}」 "
                  + $"操作={panel.ShowDirectoryAction} 默认行={string.Join(" / ", panel.DefaultSlots.Select(s => $"{s.VoiceName}:{s.IsEnabled}"))} "
                  + $"禁用行不展开={disabledRowOk} 分段={voice.TierSegHost.Visibility} 说明=「{panel.TierSummary}」 "
                  + $"toast=「{_shell.ToastMessage}」 {(doubaoUnconfigured && disabledRowOk ? "OK" : "FAIL")}");
        lines.Add($"⑩ 分组分隔线: {dividerDetail} {(dividersOk ? "OK" : "FAIL")}");

        await Task.Delay(150);
        voice.SaveServiceButton.BringIntoView();
        await Task.Delay(400);
        Snap(dir, "15h-settings-voice-doubao.png");

        // ⑪ 凭据成对校验：只填 AccessKey → toast 提醒、不清空输入、不写库；补全后保存 → 掩码回显、密码框清空、自动拉取目录
        const string apiKey = "doubao-probe-api-key-0001";
        const string accessKey = "AKLTprobe-access-key-0001";
        const string secretKey = "probe-secret-key-0002";
        voice.DoubaoApiKeyBox.Password = apiKey;
        voice.VolcAccessKeyBox.Password = accessKey;
        await Task.Delay(100);
        bool wiringOk = panel.DoubaoApiKeyInput == apiKey && panel.VolcAccessKeyInput == accessKey;
        await panel.SaveServiceCommand.ExecuteAsync(null);
        await Task.Delay(200);
        bool pairRejected = !panel.HasDoubaoApiKey && !panel.HasVolcKeys
                            && panel.DoubaoApiKeyMaskText == "未填写"
                            && panel.VolcAccessKeyMaskText == "未填写"
                            && voice.DoubaoApiKeyBox.Password == apiKey
                            && voice.VolcAccessKeyBox.Password == accessKey
                            && voice.VolcSecretKeyBox.Password.Length == 0
                            && _shell.ToastMessage == "火山引擎的 AccessKey 与 SecretKey 需要一起填写";
        lines.Add($"⑪ 成对校验: 输入联动={wiringOk} 拒绝保存={pairRejected} 保留输入={voice.DoubaoApiKeyBox.Password.Length > 0}/{voice.VolcAccessKeyBox.Password.Length > 0} "
                  + $"toast=「{_shell.ToastMessage}」 {(wiringOk && pairRejected ? "OK" : "FAIL")}");

        voice.VolcSecretKeyBox.Password = secretKey;
        await Task.Delay(80);
        await panel.SaveServiceCommand.ExecuteAsync(null);
        if (Settings.SpeechSettings!.PendingDoubaoRefresh is { } pendingFirst) await pendingFirst;
        await Task.Delay(300);
        const string expectedDetail = "12-16 23:05 更新 · 中文 · 有声阅读 / 通用场景 / 角色扮演";
        bool saveOk = panel.HasDoubaoApiKey && panel.HasVolcKeys
                      && panel.DoubaoApiKeyMaskText == "已保存 · ****0001"
                      && panel.VolcAccessKeyMaskText == "已保存 · ****0001"
                      && panel.VolcSecretKeyMaskText == "已保存 · ****0002"
                      && voice.DoubaoApiKeyBox.Password.Length == 0
                      && voice.VolcAccessKeyBox.Password.Length == 0
                      && voice.VolcSecretKeyBox.Password.Length == 0
                      && Settings.SpeechSettings.DoubaoDirectory.State == DoubaoDirectoryState.Ready
                      && panel.DirectoryTitle == "已获取 12 个音色"
                      && panel.DirectoryDetail == expectedDetail
                      && panel.HasDirectoryDetail
                      && panel.DirectoryActionText == "刷新"
                      && panel.DirectoryActionEnabled && panel.ShowDirectoryAction
                      && !panel.DirectoryIsError && !panel.DirectoryIsMuted
                      && Settings.SpeechSettings.Catalog.Voices.Count == 12
                      && panel.DefaultSlots.All(s => s.IsEnabled)
                      && panel.DefaultSlots.Select(s => s.VoiceName).SequenceEqual(["擎苍", "悬疑解说", "温柔淑女"])
                      && panel.DefaultVoiceHint == "当前平台的默认音色；没有单独指定音色的角色按性别与年龄套用。点一行展开，可搜索、试听。"
                      && panel.TierSummary.StartsWith("12 个音色 · 约 1.47 元/万字符（30 万字的书约 88 元）", StringComparison.Ordinal)
                      && panel.TierSummary.EndsWith("按输入字符计费，汉字 1 字 = 2 计费字符", StringComparison.Ordinal)
                      && panel.TierOptions.Count == 1
                      && voice.TierSegHost.Visibility == Visibility.Collapsed
                      && _shell.ToastMessage == "在线朗读设置已保存";
        lines.Add($"⑫ 保存并拉取: 掩码={panel.DoubaoApiKeyMaskText}/{panel.VolcAccessKeyMaskText}/{panel.VolcSecretKeyMaskText} "
                  + $"密码框已清空={voice.DoubaoApiKeyBox.Password.Length == 0 && voice.VolcAccessKeyBox.Password.Length == 0 && voice.VolcSecretKeyBox.Password.Length == 0} "
                  + $"状态={Settings.SpeechSettings.DoubaoDirectory.State} 标题=「{panel.DirectoryTitle}」 次行=「{panel.DirectoryDetail}」 "
                  + $"按钮=「{panel.DirectoryActionText}」:{panel.DirectoryActionEnabled} 默认行={string.Join(" / ", panel.DefaultSlots.Select(s => $"{s.VoiceName}:{s.IsEnabled}"))} "
                  + $"档位说明=「{panel.TierSummary}」 toast=「{_shell.ToastMessage}」 {(saveOk ? "OK" : "FAIL")}");

        voice.DoubaoDirectoryCard.BringIntoView();
        await Task.Delay(400);
        Snap(dir, "15i-settings-voice-doubao-ready.png");

        // ⑬ 手动刷新：拉取中保留旧缓存（标题「正在更新音色列表…」、次行「仍可用 …」、按钮禁用）→ 放行后成功 toast
        var gate = new TaskCompletionSource<IReadOnlyList<VoiceInfo>>();
        DoubaoFetch = _ => gate.Task;
        panel.RefreshDoubaoCommand.Execute(null);
        await Task.Delay(250);
        bool loadingOk = Settings.SpeechSettings.DoubaoDirectory.State == DoubaoDirectoryState.Loading
                         && panel.DirectoryTitle == "正在更新音色列表…"
                         && panel.DirectoryDetail == "仍可用 12-16 23:05 的 12 个音色"
                         && panel.DirectoryActionText == "刷新"
                         && !panel.DirectoryActionEnabled && panel.ShowDirectoryAction
                         && !panel.DirectoryIsError && !panel.DirectoryIsMuted
                         && Settings.SpeechSettings.Catalog.Voices.Count == 12
                         && panel.DefaultSlots.All(s => s.IsEnabled);
        lines.Add($"⑬ 拉取中(有缓存): 状态={Settings.SpeechSettings.DoubaoDirectory.State} 标题=「{panel.DirectoryTitle}」 "
                  + $"次行=「{panel.DirectoryDetail}」 按钮=「{panel.DirectoryActionText}」:{panel.DirectoryActionEnabled} "
                  + $"{(loadingOk ? "OK" : "FAIL")}");

        DoubaoFetch = _ => Task.FromResult(ProbeDoubaoVoices());
        gate.SetResult(ProbeDoubaoVoices());
        if (Settings.SpeechSettings.PendingDoubaoRefresh is { } pendingRefresh) await pendingRefresh;
        await Task.Delay(250);
        bool refreshedOk = Settings.SpeechSettings.DoubaoDirectory.State == DoubaoDirectoryState.Ready
                           && panel.DirectoryTitle == "已获取 12 个音色"
                           && panel.DirectoryActionEnabled
                           && _shell.ToastMessage == "音色列表已更新：12 个音色";
        lines.Add($"⑭ 手动刷新成功: 状态={Settings.SpeechSettings.DoubaoDirectory.State} 标题=「{panel.DirectoryTitle}」 "
                  + $"toast=「{_shell.ToastMessage}」 {(refreshedOk ? "OK" : "FAIL")}");

        // ⑮ 拉取失败（有旧缓存）：标题显示失败原因（错误色）、旧目录仍可用、按钮变「重试」；重试成功恢复
        DoubaoFetch = _ => Task.FromException<IReadOnlyList<VoiceInfo>>(
            new SpeechException(SpeechErrorKind.Auth, "AccessKey 或 SecretKey 无效"));
        await panel.RefreshDoubaoCommand.ExecuteAsync(null);
        await Task.Delay(300);
        bool failedOk = Settings.SpeechSettings.DoubaoDirectory.State == DoubaoDirectoryState.Failed
                        && panel.DirectoryTitle == "音色列表更新失败：AccessKey 或 SecretKey 无效"
                        && panel.DirectoryDetail == "仍使用 12-16 23:05 的 12 个音色"
                        && panel.DirectoryActionText == "重试"
                        && panel.DirectoryActionEnabled && panel.ShowDirectoryAction
                        && panel.DirectoryIsError && !panel.DirectoryIsMuted
                        && Settings.SpeechSettings.Catalog.Voices.Count == 12
                        && panel.DefaultSlots.All(s => s.IsEnabled)
                        && panel.TierSummary.StartsWith("12 个音色 · 约 1.47 元/万字符", StringComparison.Ordinal);
        lines.Add($"⑮ 拉取失败(有缓存): 状态={Settings.SpeechSettings.DoubaoDirectory.State} 标题=「{panel.DirectoryTitle}」 "
                  + $"次行=「{panel.DirectoryDetail}」 按钮=「{panel.DirectoryActionText}」 错误色={panel.DirectoryIsError} 弱化={panel.DirectoryIsMuted} "
                  + $"保留音色={Settings.SpeechSettings.Catalog.Voices.Count} {(failedOk ? "OK" : "FAIL")}");

        await WaitToastGoneAsync();
        voice.DoubaoDirectoryCard.BringIntoView();
        await Task.Delay(350);
        Snap(dir, "15k-settings-voice-doubao-fail.png");

        DoubaoFetch = _ => Task.FromResult(ProbeDoubaoVoices());
        await panel.RefreshDoubaoCommand.ExecuteAsync(null);
        await Task.Delay(250);
        bool retryOk = Settings.SpeechSettings.DoubaoDirectory.State == DoubaoDirectoryState.Ready
                       && panel.DirectoryTitle == "已获取 12 个音色"
                       && !panel.DirectoryIsError
                       && _shell.ToastMessage == "音色列表已更新：12 个音色";
        lines.Add($"⑯ 重试成功: 状态={Settings.SpeechSettings.DoubaoDirectory.State} 标题=「{panel.DirectoryTitle}」 "
                  + $"toast=「{_shell.ToastMessage}」 {(retryOk ? "OK" : "FAIL")}");

        // ⑰ 单档选择器：默认音色行就地展开 → 无档位胶囊、槽内也不显示说明行（说明仍保留在 VM 供设置页档位行使用）、
        //    12 个音色按目录顺序、描述不带档位短名、搜索按场景命中、空态无「在全部档位里搜」、选中写库收起
        Settings.SelectVoiceTab(SettingsViewModel.VoiceTab.Voices);
        await Task.Delay(350);
        voice.DefaultVoiceList.BringIntoView();
        await Task.Delay(250);
        panel.ToggleDefaultVoicePickerCommand.Execute(narrator);
        await Task.Delay(450);
        var doubaoSlotRow = voice.DefaultVoiceList.ItemContainerGenerator.ContainerFromIndex(0);
        var doubaoPickerView = FindDescendant<VoicePickerView>(doubaoSlotRow);
        int doubaoCount = narrator.Picker.Options.Count;
        bool dbChipsOk = narrator.Picker.TierChips.Count == 0
                         && !narrator.Picker.HasTierFilter
                         && !narrator.Picker.ShowTierSummary
                         && doubaoPickerView?.TierChipList.Visibility == Visibility.Collapsed
                         && doubaoPickerView?.VoicePickerTierSummary.Visibility == Visibility.Collapsed;
        string[] expectedDoubaoNames = ["擎苍", "悬疑解说", "温柔淑女", "四郎", "小何", "老周", "阿澈", "小芽", "云舒", "墨言", "阿嬷", "星野"];
        bool pickerInitOk = narrator.IsExpanded && narrator.Picker.IsOpen
                            && doubaoCount == 12
                            && narrator.Picker.Options.Select(o => o.Name).SequenceEqual(expectedDoubaoNames)
                            && narrator.Picker.Options[0].Description == "有声阅读 · 男 · 中年"
                            && narrator.Picker.Options.All(o => !o.Description.Contains("3.0", StringComparison.Ordinal))
                            && narrator.Picker.Options.Count(o => o.IsCurrent) == 1
                            && narrator.Picker.TierSummary == "豆包 3.0 · 12 个音色 · 约 1.47 元/万字符"
                            && Math.Abs((doubaoPickerView?.VoiceListScroller.ActualHeight ?? 0) - 228) < 1.5;
        lines.Add($"⑰ 单档选择器: 展开={narrator.IsExpanded} 音色项={doubaoCount} 胶囊={narrator.Picker.TierChips.Count} "
                  + $"胶囊行={doubaoPickerView?.TierChipList.Visibility} 说明行={doubaoPickerView?.VoicePickerTierSummary.Visibility} "
                  + $"说明=「{narrator.Picker.TierSummary}」 首项={narrator.Picker.Options.FirstOrDefault()?.Name}/{narrator.Picker.Options.FirstOrDefault()?.Description} "
                  + $"当前标记={narrator.Picker.Options.Count(o => o.IsCurrent)} 列表高={doubaoPickerView?.VoiceListScroller.ActualHeight:0} "
                  + $"{(dbChipsOk && pickerInitOk ? "OK" : "FAIL")}");
        await WaitToastGoneAsync();
        voice.DefaultVoiceList.BringIntoView();
        await Task.Delay(400);
        Snap(dir, "15j-settings-voice-doubao-picker.png");

        narrator.Picker.Filter = "角色扮演";
        await Task.Delay(180);
        string[] rolePlayNames = [.. narrator.Picker.Options.Select(o => o.Name)];
        bool filterOk = rolePlayNames.SequenceEqual(["四郎", "小何", "老周", "阿嬷", "星野"])
                        && narrator.Picker.Options.All(o => o.Description.StartsWith("角色扮演", StringComparison.Ordinal));
        narrator.Picker.Filter = "不存在的音色";
        await Task.Delay(180);
        bool emptyOk = narrator.Picker.IsEmpty
                       && narrator.Picker.EmptyText == "没有匹配的音色"
                       && !narrator.Picker.CanSearchAllTiers
                       && doubaoPickerView?.SearchAllTiersButton.Visibility == Visibility.Collapsed;
        lines.Add($"⑱ 豆包选择器搜索: 角色扮演命中={string.Join("/", rolePlayNames)} 无结果文案=「{narrator.Picker.EmptyText}」 "
                  + $"跨档搜索={narrator.Picker.CanSearchAllTiers} 按钮={doubaoPickerView?.SearchAllTiersButton.Visibility} "
                  + $"{(filterOk && emptyOk ? "OK" : "FAIL")}");

        narrator.Picker.Filter = string.Empty;
        await Task.Delay(180);
        var yunshu = narrator.Picker.Options.First(o => o.Name == "云舒");
        narrator.Picker.SelectCommand.Execute(yunshu);
        await Task.Delay(400);
        bool pickOk = narrator.VoiceId == "multi_female_yunshu_v3_uranus_bigtts"
                      && narrator.VoiceName == "云舒"
                      && panel.NarratorVoiceId == "multi_female_yunshu_v3_uranus_bigtts"
                      && Settings.SpeechSettings.NarratorVoiceId == "multi_female_yunshu_v3_uranus_bigtts"
                      && !narrator.IsExpanded
                      && _shell.ToastMessage == "旁白默认音色：云舒";
        lines.Add($"⑲ 豆包选中默认音色: 行=「{narrator.Label}={narrator.VoiceName}」 存储={Settings.SpeechSettings.NarratorVoiceId} "
                  + $"收起={!narrator.IsExpanded} toast=「{_shell.ToastMessage}」 {(pickOk ? "OK" : "FAIL")}");

        // 还原豆包旁白默认音色为擎苍（后面的探针与再次运行从预设开始）
        await Settings.SpeechSettings.SetDefaultVoiceAsync(VoiceGender.Unspecified, DoubaoVoiceCatalog.DefaultNarratorVoiceId);
        panel.Reload();
        await Task.Delay(250);

        // ⑳ 切回腾讯云（语音服务页签）：凭据区恢复、豆包凭据区与目录状态卡收起；两条分隔线保持可见。
        //    再切到「音色与缓存」页签核对四档分段恢复可见。
        Settings.SelectVoiceTab(SettingsViewModel.VoiceTab.Service);
        await Task.Delay(250);
        await panel.SelectProviderCommand.ExecuteAsync(TencentVoiceCatalog.ProviderId);
        await Task.Delay(450);
        bool backOk = panel.IsTencentProvider && !panel.IsDoubaoProvider
                      && panel.ProviderHint == "四档音色，按档位计价；需要腾讯云语音合成密钥。"
                      && voice.TencentCredentials.Visibility == Visibility.Visible
                      && voice.DoubaoCredentials.Visibility == Visibility.Collapsed
                      && voice.DoubaoDirectoryCard.Visibility == Visibility.Collapsed
                      && !panel.ShowDirectoryCard
                      && panel.ShowTierSelector
                      && panel.TierOptions.Count == 4
                      && panel.TierOptions[0].IsSelected
                      && panel.TierSummary.StartsWith("23 个音色 · 约 2.5 元/万字", StringComparison.Ordinal)
                      && panel.DefaultSlots.All(s => s.IsEnabled)
                      && panel.DefaultSlots.Select(s => s.VoiceName).SequenceEqual(["云大渊", "云大围", "云小团"])
                      && panel.DefaultVoiceHint.StartsWith("当前档位的默认音色", StringComparison.Ordinal)
                      && voice.DividerTop.IsVisible && voice.DividerPlatform.IsVisible
                      && _shell.ToastMessage == "语音平台：腾讯云";
        Settings.SelectVoiceTab(SettingsViewModel.VoiceTab.Voices);
        await Task.Delay(300);
        bool tierSegBack = voice.TierSegHost.Visibility == Visibility.Visible && panel.ShowTierSelector;
        lines.Add($"⑳ 切回腾讯云: 平台={panel.ProviderName} 档位分段={voice.TierSegHost.Visibility}/显示={panel.ShowTierSelector} "
                  + $"档位数={panel.TierOptions.Count} 说明=「{panel.TierSummary}」 默认行={string.Join(" / ", panel.DefaultSlots.Select(s => s.VoiceName))} "
                  + $"豆包卡={voice.DoubaoDirectoryCard.Visibility} 分隔线={voice.DividerTop.IsVisible}/{voice.DividerPlatform.IsVisible} "
                  + $"分段恢复={tierSegBack} toast=「{_shell.ToastMessage}」 {(backOk && tierSegBack ? "OK" : "FAIL")}");

        // 还原为系统朗读，后面的探针按默认方式继续
        panel.IsSystemMode = true;
        await Task.Delay(300);

        Settings.BackToHomeCommand.Execute(null);
        await Task.Delay(200);
        _shell.CloseDrawer();
        await Task.Delay(250);
        File.WriteAllLines(Path.Combine(dir, "diag-voice.txt"), lines);
    }

    /// <summary>
    /// tts 切片：先跑朗读页签守卫（①–⑫），再显式准备豆包凭据与 12 个音色目录缓存跑豆包就绪态守卫（⑬–⑯），
    /// 最后合并一次写出 diag-tts.txt，不依赖 voice 切片先跑。
    /// </summary>
    private async Task DumpTtsCombinedAsync(string dir)
    {
        var lines = new List<string>();
        await DumpTtsPanelAsync(lines, dir);

        // 原流程里豆包就绪态承接「设置 · 朗读」探针写入的豆包凭据与目录缓存（假 ListSpeakers + 固定时钟）。
        // 合并进 tts 切片后在这里自备同一初态，使 tts 可独立或与任意切片组合运行。
        var speechSettings = Settings.SpeechSettings!;
        await speechSettings.SetProviderAsync(DoubaoVoiceCatalog.ProviderId);
        await speechSettings.SetDoubaoSecretAsync(
            "doubao-probe-api-key-0001",
            "AKLTprobe-access-key-0001",
            "probe-secret-key-0002");
        if (speechSettings.PendingDoubaoRefresh is { } pending) await pending;
        await speechSettings.SetDefaultVoiceAsync(VoiceGender.Unspecified, DoubaoVoiceCatalog.DefaultNarratorVoiceId);
        await speechSettings.SetDefaultVoiceAsync(VoiceGender.Male, DoubaoVoiceCatalog.DefaultMaleVoiceId);
        await speechSettings.SetDefaultVoiceAsync(VoiceGender.Female, DoubaoVoiceCatalog.DefaultFemaleVoiceId);
        Settings.VoicePanel?.Reload();
        Settings.CloseSubPage();
        _shell.CloseDrawer();
        await Task.Delay(250);

        await DumpDoubaoTtsAsync(lines, dir);
        File.WriteAllLines(Path.Combine(dir, "diag-tts.txt"), lines);
    }

    /// <summary>
    /// 朗读页签 · 豆包目录就绪态（规范 v2.8 §3.13）：承接上方自备的豆包凭据与目录缓存，
    /// 核对角标、常驻目录提示条隐藏、角色行音色名，以及单档音色选择子页（无档位胶囊、保留说明行、
    /// 12 个音色按目录顺序、场景搜索命中、空态无「在全部档位里搜」、选定即生效）。
    /// 结束后还原为腾讯云 + 系统朗读，后续探针不受影响。
    /// </summary>
    private async Task DumpDoubaoTtsAsync(List<string> lines, string dir)
    {
        _shell.OpenDrawer(DrawerTab.Tts);
        await Task.Delay(350);
        var panel = Drawer.PanelTts;
        var speechSettings = Settings.SpeechSettings!;
        await speechSettings.SetProviderAsync(DoubaoVoiceCatalog.ProviderId);
        await speechSettings.SetModeAsync(TtsReadMode.Cloud);
        await Task.Delay(400);
        await WaitToastGoneAsync();

        Reader.Speech.LoadRoster(
        [
            new SpeechRoleEntry(SpeechScript.NarratorSpeaker, RoleGender.Unknown, speechSettings.NarratorVoiceId, IsFixed: false, IsPresent: true),
            new SpeechRoleEntry("林晚", RoleGender.Female, speechSettings.FemaleVoiceId, IsFixed: false, IsPresent: true),
        ]);
        await Task.Delay(200);
        var role = Reader.Speech.TempGroup.Present[0];
        bool readyOk = Reader.Speech.ProviderBadge == "豆包 3.0 · 24k"
                       && Reader.Speech.ProviderName == DoubaoVoiceCatalog.DisplayName
                       && Reader.SpeechPhase == SpeechHomePhase.Ready
                       && panel.SpeechReadyPane.Visibility == Visibility.Visible
                       && panel.SpeechReadyStartButton.IsVisible
                       && !panel.SpeechStartButton.IsVisible
                       && panel.SpeechPillLabel.Text == "已就绪"
                       && panel.SpeechStageLabel.Text == "12 个音色可用 · 默认音色已设置"
                       && panel.SpeechBookCard.IsVisible
                       && !Reader.ShowCatalogMissing
                       && panel.SpeechCatalogMissingBanner.Visibility == Visibility.Collapsed
                       && Reader.Speech.Narrator?.VoiceName == "擎苍"
                       && role.VoiceId == DoubaoVoiceCatalog.DefaultFemaleVoiceId
                       && role.VoiceName == "温柔淑女"
                       && role.Subtitle == "温柔淑女 · 女声";
        lines.Add($"⑬ 豆包目录就绪: 阶段={Reader.SpeechPhase} 徽标=「{panel.SpeechPillLabel.Text}」 就绪页={panel.SpeechReadyPane.Visibility} "
                  + $"开始按钮={panel.SpeechReadyStartButton.Visibility} 服务副行=「{panel.SpeechStageLabel.Text}」 书籍卡={panel.SpeechBookCard.Visibility} "
                  + $"角标=\"{Reader.Speech.ProviderBadge}\" 平台=\"{Reader.Speech.ProviderName}\" "
                  + $"提示条={panel.SpeechCatalogMissingBanner.Visibility} 常驻已隐藏={!Reader.ShowCatalogMissing} "
                  + $"旁白=「{Reader.Speech.Narrator?.VoiceName}」 临时行=「{role.Subtitle}」 {(readyOk ? "OK" : "FAIL")}");
        Snap(dir, "14g-drawer-tts-doubao.png");

        // ⑭ 音色选择子页：单档没有档位胶囊、保留说明行；12 个音色、描述不带档位短名、当前只标一个、列表固定高 228
        Reader.Speech.OpenRolePickerCommand.Execute(role);
        await Task.Delay(450);
        var picker = panel.SpeechPickPicker;
        var p = Reader.Speech.Picker;
        bool pickOpen = Reader.Speech.IsPickingVoice
                        && panel.SpeechHomeScroll.Visibility != Visibility.Visible
                        && panel.SpeechPickScroll.Visibility == Visibility.Visible
                        && panel.SpeechPickName.Text == "林晚"
                        && panel.SpeechPickSub.Text == "临时角色 · 当前 温柔淑女"
                        && p.TierChips.Count == 0
                        && !p.HasTierFilter
                        && picker.TierChipList.Visibility == Visibility.Collapsed
                        && picker.VoicePickerTierSummary.Visibility == Visibility.Visible
                        && p.TierSummary == "豆包 3.0 · 12 个音色 · 约 1.47 元/万字符"
                        && p.Options.Count == 12
                        && p.Options.Count(o => o.IsCurrent) == 1
                        && p.Options[0].Name == "擎苍"
                        && p.Options[0].Description == "有声阅读 · 男 · 中年"
                        && p.Options.All(o => !o.Description.Contains("3.0", StringComparison.Ordinal))
                        && Math.Abs(picker.VoiceListScroller.ActualHeight - 228) < 1.5;
        lines.Add($"⑭ 豆包选择子页: 子页可见={panel.SpeechPickScroll.Visibility} 角色=「{panel.SpeechPickName.Text}」 副行=「{panel.SpeechPickSub.Text}」 "
                  + $"档位胶囊={p.TierChips.Count} 胶囊行={picker.TierChipList.Visibility} 说明行={picker.VoicePickerTierSummary.Visibility} "
                  + $"说明=「{p.TierSummary}」 可选音色={p.Options.Count} 当前标记={p.Options.Count(o => o.IsCurrent)} "
                  + $"列表高={picker.VoiceListScroller.ActualHeight:0} {(pickOpen ? "OK" : "FAIL")}");
        Snap(dir, "14h-drawer-tts-doubao-pick.png");

        // ⑮ 搜索：场景词命中角色扮演 5 个；无结果时空态文案「没有匹配的音色」且不出现「在全部档位里搜」
        p.Filter = "角色扮演";
        await Task.Delay(180);
        string[] hits = [.. p.Options.Select(o => o.Name)];
        bool filterOk = hits.SequenceEqual(["四郎", "小何", "老周", "阿嬷", "星野"])
                        && p.Options.All(o => o.Description.StartsWith("角色扮演", StringComparison.Ordinal));
        p.Filter = "不存在的音色";
        await Task.Delay(180);
        bool emptyOk = p.IsEmpty
                       && p.EmptyText == "没有匹配的音色"
                       && !p.CanSearchAllTiers
                       && picker.SearchAllTiersButton.Visibility == Visibility.Collapsed
                       && Math.Abs(picker.VoiceListScroller.ActualHeight - 228) < 1.5;
        p.Filter = string.Empty;
        await Task.Delay(180);
        lines.Add($"⑮ 豆包选择器搜索: 角色扮演命中={string.Join("/", hits)} 无结果文案=「{p.EmptyText}」 "
                  + $"跨档搜索={p.CanSearchAllTiers} 按钮={picker.SearchAllTiersButton.Visibility} "
                  + $"清空恢复={p.Options.Count} {(filterOk && emptyOk && p.Options.Count == 12 ? "OK" : "FAIL")}");

        // ⑯ 选定音色：写回角色行（不带档位后缀）、自动返回列表、toast 报角色与生效时机
        var chosen = p.Options.First(o => o.Name == "小何");
        p.SelectCommand.Execute(chosen);
        await Task.Delay(350);
        bool selectOk = !Reader.Speech.IsPickingVoice
                        && panel.SpeechHomeScroll.Visibility == Visibility.Visible
                        && panel.SpeechPickScroll.Visibility != Visibility.Visible
                        && role.VoiceId == "multi_female_xiaohe_v3_uranus_bigtts"
                        && role.VoiceName == "小何"
                        && role.Subtitle == "小何 · 女声"
                        && _shell.ToastMessage == "林晚 → 小何 · 下一句生效";
        lines.Add($"⑯ 豆包选定音色: 临时角色=「{role.Subtitle}」 音色={role.VoiceId} 返回列表={panel.SpeechHomeScroll.Visibility} "
                  + $"toast=「{_shell.ToastMessage}」 {(selectOk ? "OK" : "FAIL")}");

        // 还原：平台回到腾讯云、朗读方式回到系统朗读，面板回到空态，后续探针不受影响
        await speechSettings.SetProviderAsync(TencentVoiceCatalog.ProviderId);
        await speechSettings.SetModeAsync(TtsReadMode.System);
        Reader.IsTtsActive = false;
        Reader.Speech.Clear();
        _shell.CloseDrawer();
        await Task.Delay(300);
    }

    /// <summary>朗读设置「语音服务」页的分组分隔线几何与交互属性（规范 v2.9）：1px 高、不可聚焦不参与命中。</summary>
    private static string DividerGeometry(VoicePanelView host, out bool ok)
    {
        var parts = new List<string>();
        bool all = true;
        // 窗口开着 UseLayoutRounding：1 DIP 的线在非 100% 缩放下会被舍入到整物理像素，高度略大于 1（至多 1 + 1/缩放）
        double scale = VisualTreeHelper.GetDpi(host).DpiScaleY;
        // (名称, 线, 自身边距 左/上/右/下, 相对 host 的左边距, 相对 host 的宽度内缩)
        foreach (var (name, line, left, top, right, bottom, originX, inset) in new[]
                 {
                     ("上", host.DividerTop, 12.0, 2.0, 12.0, 12.0, 12.0, 24.0),
                     // 组内分隔线在「在线服务」分组里：自身左右 6，分组再缩进 6 → 相对 host 12（原型 .set-div.in-group）
                     ("平台", host.DividerPlatform, 6.0, 12.0, 6.0, 12.0, 12.0, 24.0),
                 })
        {
            var margin = line.Margin;
            var origin = line.TranslatePoint(new Point(0, 0), host);
            // 开启 UseLayoutRounding 时 1 DIP 的线在非 100% 缩放下会舍入成整物理像素：
            // 125% 时可能是 1px（0.8 DIP）或 2px（1.6 DIP），所以下界放到 1 个物理像素
            bool fits = line.Height == 1
                        && line.ActualHeight >= 1 / scale - 0.01
                        && line.ActualHeight <= 1 + 1 / scale + 0.01
                        && Math.Abs(margin.Left - left) < 0.01 && Math.Abs(margin.Right - right) < 0.01
                        && Math.Abs(margin.Top - top) < 0.01 && Math.Abs(margin.Bottom - bottom) < 0.01
                        && Math.Abs(origin.X - originX) < 1.0
                        && Math.Abs(line.ActualWidth - (host.ActualWidth - inset)) < 0.6
                        && !line.Focusable && !line.IsHitTestVisible
                        && line.SnapsToDevicePixels && line.IsVisible;
            all &= fits;
            parts.Add($"{name}(高={line.ActualHeight:0.##}/请求={line.Height:0.##} 宽={line.ActualWidth:0}/{host.ActualWidth - inset:0} X={origin.X:0.#} "
                      + $"边距={margin.Left:0},{margin.Top:0},{margin.Right:0},{margin.Bottom:0} 可见={line.IsVisible} 命中={line.IsHitTestVisible} {(fits ? "ok" : "bad")})");
        }
        ok = all;
        return $"缩放={scale:0.##} " + string.Join(" ", parts);
    }

}
#endif
