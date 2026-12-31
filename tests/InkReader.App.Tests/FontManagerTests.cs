using System.IO;
using InkReader.App.Services;
using InkReader.App.ViewModels;
using InkReader.App.ViewModels.Settings;
using Xunit;

namespace InkReader.App.Tests;

public sealed class FontManagerTests : IAsyncLifetime
{
    private TestHost _host = null!;
    private string _tempDir = string.Empty;
    private string _fontsDir = string.Empty;

    public async Task InitializeAsync()
    {
        _host = await TestHost.CreateAsync();
        _tempDir = Path.Combine(Path.GetTempPath(), "InkReaderFontTests_" + Guid.NewGuid().ToString("N")[..8]);
        _fontsDir = Path.Combine(_tempDir, "fonts");
        Directory.CreateDirectory(_tempDir);
    }

    public Task DisposeAsync()
    {
        _host.Dispose();
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); }
        catch { /* 临时字体文件可能被 DirectWrite 短暂缓存 */ }
        return Task.CompletedTask;
    }

    private string? CopySampleSystemTtf(string fileName)
    {
        string sysFonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        foreach (string candidate in new[] { "georgia.ttf", "arial.ttf", "times.ttf" })
        {
            string full = Path.Combine(sysFonts, candidate);
            if (!File.Exists(full)) continue;
            string dest = Path.Combine(_tempDir, fileName);
            File.Copy(full, dest, overwrite: true);
            return dest;
        }
        return null;
    }

    private static string? SecondSampleSystemTtf(string tempDir, string fileName)
    {
        string sysFonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        foreach (string candidate in new[] { "verdana.ttf", "cour.ttf", "consola.ttf" })
        {
            string full = Path.Combine(sysFonts, candidate);
            if (!File.Exists(full)) continue;
            string dest = Path.Combine(tempDir, fileName);
            File.Copy(full, dest, overwrite: true);
            return dest;
        }
        return null;
    }

    private FontManagerViewModel CreateVm()
    {
        var presets = BodyFonts.All;
        var current = presets[0];
        FontManagerViewModel? vm = null;
        vm = new FontManagerViewModel(
            _host.CreateStore(),
            _host.Messenger,
            presets,
            () => current,
            f =>
            {
                current = f;
                vm?.SyncSelection(f);
            },
            _fontsDir,
            () =>
            [
                new FontOptionVm
                {
                    Name = "Georgia",
                    FamilyName = "Georgia",
                    Stack = BodyFontResolver.MakeSystemStack("Georgia"),
                    DisplayName = "Georgia",
                    Source = FontSourceKind.System,
                },
            ]);
        return vm;
    }

    [Fact]
    public void FontSizeBounds_AreExpandedTo10Through48()
    {
        Assert.Equal(10, SettingsViewModel.MinFontSize);
        Assert.Equal(48, SettingsViewModel.MaxFontSize);

        var settings = new SettingsViewModel(_host.CreateStore(), new TtsService(), _host.Messenger);
        settings.Load(new SettingsStore.Values { FontSize = 5 });
        Assert.Equal(10, settings.FontSize);

        settings.Load(new SettingsStore.Values { FontSize = 99 });
        Assert.Equal(48, settings.FontSize);
    }

    [Fact]
    public void InspectFontFile_RejectsMissingUnsupportedAndCorruptFiles()
    {
        var missing = BodyFontResolver.InspectFontFile(Path.Combine(_tempDir, "nope.ttf"));
        Assert.False(missing.IsValid);

        string txt = Path.Combine(_tempDir, "notes.txt");
        File.WriteAllText(txt, "hello world");
        var unsupported = BodyFontResolver.InspectFontFile(txt);
        Assert.False(unsupported.IsValid);
        Assert.Contains(".ttf", unsupported.Error);

        string bad = Path.Combine(_tempDir, "corrupt.ttf");
        File.WriteAllBytes(bad, new byte[128]);
        var corrupt = BodyFontResolver.InspectFontFile(bad);
        Assert.False(corrupt.IsValid);
    }

    [Fact]
    public void InspectImportAndResolve_WorksWithRealTtfAndFallsBackWhenDeleted()
    {
        string? src = CopySampleSystemTtf("my-font.ttf");
        if (src is null) return;

        var inspected = BodyFontResolver.InspectFontFile(src);
        Assert.True(inspected.IsValid);
        Assert.NotEmpty(inspected.FamilyName);

        var rec = BodyFontResolver.ImportFontFile(src, inspected, _fontsDir);
        Assert.True(File.Exists(Path.Combine(_fontsDir, rec.FileName)));

        string stack = BodyFontResolver.MakeImportedStack(rec.FileName, rec.FamilyName);
        var family = BodyFontResolver.CreateFontFamily(stack, _fontsDir);
        Assert.NotNull(family);
        Assert.NotNull(family.BaseUri);

        // 清理孤儿文件：不在保留列表里的会被删掉
        string orphan = Path.Combine(_fontsDir, "orphan.ttf");
        File.WriteAllBytes(orphan, [1, 2, 3]);
        BodyFontResolver.CleanupOrphanFiles([rec], _fontsDir);
        Assert.False(File.Exists(orphan));
        Assert.True(File.Exists(Path.Combine(_fontsDir, rec.FileName)));

        // 文件缺失时安全回退默认字体栈，不抛异常
        var fallback = BodyFontResolver.CreateFontFamily(BodyFontResolver.MakeImportedStack("missing.ttf", "NoFont"), _fontsDir);
        Assert.Null(fallback.BaseUri);
    }

    [Fact]
    public async Task ImportQueue_DetectsDuplicatesAndInvalid_AndSingleImportAutoApplies()
    {
        string? src = CopySampleSystemTtf("import-one.ttf");
        if (src is null) return;

        string bad = Path.Combine(_tempDir, "bad.txt");
        File.WriteAllText(bad, "bad");

        var vm = CreateVm();
        vm.Open();
        vm.OpenImport();
        Assert.True(vm.IsImportOpen);

        vm.AddFiles([bad, src, src]);
        Assert.Equal(2, vm.PendingItems.Count); // 同路径去重
        Assert.Single(vm.PendingItems, p => p.IsInvalid);
        Assert.Single(vm.PendingItems, p => p.IsReady && p.IsChecked);
        Assert.True(vm.CanConfirmImport);

        await vm.ConfirmImportAsync();
        Assert.False(vm.IsImportOpen);
        Assert.Single(vm.ImportedOptions);
        Assert.True(vm.ImportedOptions[0].IsSelected);
        Assert.Equal(FontFilterCategory.Imported, vm.Category);
        Assert.Contains(_host.Toasts, t => t.Contains("已导入并切换"));

        // 再次添加同族字体应标为已存在
        string dupCopy = Path.Combine(_tempDir, "import-one-copy.ttf");
        File.Copy(src, dupCopy, overwrite: true);
        vm.OpenImport();
        vm.AddFiles([dupCopy]);
        Assert.Single(vm.PendingItems);
        Assert.True(vm.PendingItems[0].IsDuplicate);
        Assert.False(vm.CanConfirmImport);
    }

    [Fact]
    public async Task DeleteActiveImportedFont_FallsBackToDefaultPreset()
    {
        string? src1 = CopySampleSystemTtf("del-one.ttf");
        string? src2 = SecondSampleSystemTtf(_tempDir, "del-two.ttf");
        if (src1 is null) return;

        var vm = CreateVm();
        vm.Open();
        vm.OpenImport();
        vm.AddFiles(src2 is null ? [src1] : [src1, src2]);
        await vm.ConfirmImportAsync();

        var first = vm.ImportedOptions[0];
        vm.SelectFontCommand.Execute(first);
        Assert.True(first.IsSelected);

        vm.RequestDeleteImportedCommand.Execute(first);
        Assert.Single(_host.Confirms);

        await vm.DeleteImportedAsync(first.ImportedId!);
        Assert.DoesNotContain(vm.ImportedOptions, o => o.ImportedId == first.ImportedId);
        Assert.True(BodyFonts.All[0].IsSelected);
    }

    [Fact]
    public void SearchFilterAndEscapeStack_WorkInOrder()
    {
        var vm = CreateVm();
        vm.Open();
        Assert.True(vm.IsOpen);

        vm.SelectCategory(FontFilterCategory.System);
        Assert.Single(vm.FilteredFonts);
        Assert.Equal("Georgia", vm.FilteredFonts[0].DisplayName);

        vm.SearchText = "does-not-exist";
        Assert.True(vm.IsListEmpty);

        vm.OpenImport();
        Assert.True(vm.IsImportOpen);

        Assert.True(vm.HandleEscape());
        Assert.False(vm.IsImportOpen);
        Assert.True(vm.IsOpen);

        Assert.True(vm.HandleEscape());
        Assert.False(vm.IsOpen);

        Assert.False(vm.HandleEscape());
    }
}
