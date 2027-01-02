using Cantibeam.Ai;
using Cantibeam.App.ViewModels;
using Cantibeam.Core.Settings;
using Cantibeam.Mcp;

namespace Cantibeam.App.Tests.ViewModels;

public sealed class OptionsViewModelTests
{
    private static OptionsViewModel Create(AppSettings settings) =>
        new(settings, [new ScreenInfo(null, 1920, 1080, true), new ScreenInfo(null, 1280, 720, false)], ["White on Black", "Lower Third"], ["KJV", "NBV"]);

    [Fact]
    public async Task The_sound_device_is_chosen_and_kept_when_it_is_not_connected()
    {
        var settings = new AppSettings { SoundDevice = "{usb}" };
        var vm = Create(settings);
        Assert.Equal(["The computer's default", "The chosen device (not connected now)"], vm.SoundDevices.Select(d => d.ToString()));
        await vm.LoadSoundDevicesAsync(Task.FromResult<IReadOnlyList<(string, string)>>([("{usb}", "Mixer"), ("{hdmi}", "Beamer")]));
        Assert.Equal("Mixer", vm.SoundDevice!.ToString());
        vm.SoundDevice = vm.SoundDevices[2];
        vm.Apply();
        Assert.Equal("{hdmi}", settings.SoundDevice);
        vm.SoundDevice = vm.SoundDevices[0];
        vm.Apply();
        Assert.Null(settings.SoundDevice);
    }

    [Fact]
    public void The_place_of_the_notices_is_the_bottom_until_another_is_chosen()
    {
        var settings = new AppSettings();
        var vm = Create(settings);
        Assert.Equal("At the bottom", vm.NoticePositionChoice.ToString());
        vm.NoticePositionChoice = vm.NoticePositions[2];
        vm.Apply();
        Assert.Equal(NoticePosition.Top, settings.NoticePosition);
        Assert.Equal("At the top", Create(settings).NoticePositionChoice.ToString());
    }

    [Fact]
    public async Task Signals_are_listed_tested_and_stored()
    {
        var settings = new AppSettings { Signals = ["osc:Dim=10.0.0.5:8000 /dim 1", "junk"], MidiOutputDevice = "Desk" };
        var vm = Create(settings);
        vm.MidiOutputNames = ["Synth"];
        Assert.Equal(["The first MIDI device found", "Synth", "Desk"], vm.MidiOutputs.Select(o => o.ToString()));
        Assert.Equal("Desk", vm.MidiOutput!.Device);

        var row = Assert.Single(vm.SignalRows);
        Assert.Equal(("Dim", SignalKind.Osc, true), (row.Name, row.Kind.Kind, row.IsValid));
        string? answer = null;
        vm.SendSignal = _ => Task.FromResult(answer);
        await row.TestCommand.ExecuteAsync(null);
        Assert.Equal("Sent.", row.Result);
        answer = "Nobody there.";
        await row.TestCommand.ExecuteAsync(null);
        Assert.Equal("Nobody there.", row.Result);

        vm.AddSignalCommand.Execute(null);
        vm.AddSignalCommand.Execute(null);
        vm.AddSignalCommand.Execute(null);
        var added = vm.SignalRows[1];
        Assert.False(added.TestCommand.CanExecute(null));
        added.Name = "Scene";
        added.Kind = SignalKindChoice.All[2];
        added.Kind = null!;
        added.Target = "http://obs/scene";
        Assert.True(added.TestCommand.CanExecute(null));
        vm.SignalRows[2].Name = "Not complete";
        vm.RemoveSignalCommand.Execute(vm.SignalRows[3]);
        vm.MidiOutput = vm.MidiOutputs[0];
        vm.Apply();
        Assert.Equal(["osc:Dim=10.0.0.5:8000 /dim 1", "http:Scene=http://obs/scene"], settings.Signals);
        Assert.Null(settings.MidiOutputDevice);
    }

    [Fact]
    public void Defaults_show_sensible_choices()
    {
        var vm = Create(new AppSettings());
        Assert.Equal(-1, vm.ProjectorScreen.Index);
        Assert.Equal(["Automatic (first non-primary screen)", "None", "Screen 1: 1920x1080 (primary)", "Screen 2: 1280x720", "NDI over the network (no screen needed)"], vm.ProjectorScreens.Select(s => s.ToString()));
        Assert.False(vm.IsNdiUsed);
        vm.StageScreen = vm.StageScreens[^1];
        Assert.True(vm.IsNdiUsed);
        vm.StageScreen = vm.StageScreens[0];
        Assert.Equal(-2, vm.StageScreen.Index);
        Assert.Equal(-2, vm.Output2Screen.Index);
        Assert.Equal(OptionsViewModel.SameAsProjector, vm.Output2Theme);
        Assert.Equal([OptionsViewModel.SameAsProjector, "White on Black", "Lower Third"], vm.Output2Themes);
        Assert.True(vm.Output2FollowsBlack);
        Assert.False(vm.NdiSendsOutput2);
        Assert.Equal("Lower Third", Create(new AppSettings { Output2ThemeName = "Lower Third" }).Output2Theme);
        Assert.Equal(OptionsViewModel.SameAsProjector, Create(new AppSettings { Output2ThemeName = "Deleted" }).Output2Theme);
        Assert.Equal(UiTheme.Light, vm.UiThemeChoice.Value);
        Assert.Equal("Light", vm.UiThemeChoice.ToString());
        Assert.Equal(string.Empty, vm.Language.Code);
        Assert.False(vm.LanguageChanged);
        Assert.Equal(OptionsViewModel.SameAsSongs, vm.DefaultBibleThemeName);
        Assert.Equal([OptionsViewModel.SameAsSongs, "White on Black", "Lower Third"], vm.BibleThemeNames);
        Assert.Equal("KJV", vm.DefaultBible);
        Assert.False(vm.AiEnabled);
        Assert.Equal("Off", vm.AiProviderChoice.ToString());
        Assert.Equal(LyricsTranslator.DefaultPrompt, vm.TranslationPrompt);
        Assert.Contains("{language}", vm.TranslationPromptHelp, StringComparison.Ordinal);
        Assert.Equal("http://localhost:11434/v1", vm.CustomServerExample);
        Assert.False(vm.HasRemotePassword);
        Assert.Equal("Needed for the remote control", vm.RemotePasswordHint);
        Assert.False(vm.HasMcpToken);
        Assert.Equal(McpServerHost.Endpoint(1112), vm.McpEndpoint);
        Assert.Equal(OperatingSystem.IsWindows() ? "The key is stored encrypted for your Windows account." : "On this system the key is not encrypted, only encoded in the settings file. Keep your user folder private.", vm.AiKeyStorageNote);

        // With no Bibles the default stays empty.
        Assert.Null(new OptionsViewModel(new AppSettings(), [], [], []).DefaultBible);
    }

    [Fact]
    public void Report_and_backup_choices_round_trip()
    {
        var settings = new AppSettings();
        var vm = Create(settings);
        Assert.Equal(Cantibeam.Core.Reports.ReportPeriod.Last12Months, vm.DefaultReportPeriod.Period);
        Assert.Equal(7, vm.ReportPeriods.Count);
        Assert.Equal(5, vm.SongUsageKeepYears);
        Assert.True(vm.AutoBackup);
        Assert.Equal(10, vm.AutoBackupKeep);
        Assert.Null(vm.AutoBackupFolder);

        vm.DefaultReportPeriod = vm.ReportPeriods[0];
        vm.SongUsageKeepYears = 500;
        vm.AutoBackup = false;
        vm.AutoBackupKeep = 0;
        vm.AutoBackupFolder = " D:/Backups ";
        vm.Apply();
        Assert.Equal(Cantibeam.Core.Reports.ReportPeriod.LastMonth, settings.DefaultReportPeriod);
        Assert.Equal(100, settings.SongUsageKeepYears);
        Assert.False(settings.AutoBackup);
        Assert.Equal(1, settings.AutoBackupKeep);
        Assert.Equal("D:/Backups", settings.AutoBackupFolder);

        var again = Create(settings);
        again.UseDefaultBackupFolderCommand.Execute(null);
        again.SongUsageKeepYears = null;
        again.AutoBackupKeep = null;
        again.Apply();
        Assert.Null(settings.AutoBackupFolder);
        Assert.Equal(5, settings.SongUsageKeepYears);
        Assert.Equal(10, settings.AutoBackupKeep);
    }

    [Fact]
    public async Task The_backup_folder_is_chosen_with_the_folder_picker()
    {
        var vm = new OptionsViewModel(new AppSettings(), [], [], []) { PickFolder = () => Task.FromResult<string?>("E:/Safe"), DefaultBackupFolder = "C:/data/backups" };
        Assert.Equal("C:/data/backups", vm.DefaultBackupFolder);
        await vm.ChooseBackupFolderCommand.ExecuteAsync(null);
        Assert.Equal("E:/Safe", vm.AutoBackupFolder);
    }

    [Fact]
    public void The_lyrics_page_content_round_trips()
    {
        var settings = new AppSettings();
        var vm = Create(settings);
        Assert.True(vm.LyricsPageShowTitle);
        Assert.True(vm.LyricsPageShowChords);
        Assert.Equal(string.Empty, vm.LyricsPageIdleText);

        vm.LyricsPageShowTitle = false;
        vm.LyricsPageShowChords = false;
        Assert.True(vm.LyricsPageShowPictures);
        vm.LyricsPageShowPictures = false;
        vm.LyricsPageIdleText = "  Welcome  ";
        vm.Apply();
        Assert.False(settings.LyricsPageShowTitle);
        Assert.False(settings.LyricsPageShowChords);
        Assert.False(settings.LyricsPageShowPictures);
        Assert.Equal("Welcome", settings.LyricsPageIdleText);

        var again = Create(settings);
        Assert.False(again.LyricsPageShowTitle);
        Assert.Equal("Welcome", again.LyricsPageIdleText);
        again.LyricsPageIdleText = "   ";
        again.Apply();
        Assert.Null(settings.LyricsPageIdleText);
    }

    [Fact]
    public void The_lyrics_page_look_round_trips_and_resets()
    {
        var settings = new AppSettings();
        var vm = Create(settings);
        Assert.Equal(OptionsViewModel.DeviceFont, vm.LyricsPageFont);
        Assert.Equal(OptionsViewModel.DeviceFont, vm.LyricsPageFonts[0]);
        Assert.Contains("Georgia", vm.LyricsPageFonts);
        Assert.Equal(100, vm.LyricsPageTextSize);
        Assert.Equal(Avalonia.Media.Color.Parse("#101318"), vm.LyricsPageBackgroundColor);

        vm.LyricsPageFont = "Georgia";
        vm.LyricsPageTextSize = 999;
        vm.LyricsPageTextColor = Avalonia.Media.Color.Parse("#112233");
        vm.LyricsPageBackgroundColor = Avalonia.Media.Colors.White;
        vm.Apply();
        Assert.Equal("Georgia", settings.LyricsPageFont);
        Assert.Equal(300, settings.LyricsPageTextSize);
        Assert.Equal("#112233", settings.LyricsPageTextColor);
        Assert.Equal("#FFFFFF", settings.LyricsPageBackgroundColor);

        // A font typed into the settings file is offered too; Reset goes back to the defaults.
        settings.LyricsPageFont = "Comic Neue";
        var again = Create(settings);
        Assert.Equal("Comic Neue", again.LyricsPageFont);
        Assert.Equal("Comic Neue", again.LyricsPageFonts[^1]);
        again.ResetLyricsPageLookCommand.Execute(null);
        again.LyricsPageTextSize = null;
        again.Apply();
        Assert.Null(settings.LyricsPageFont);
        Assert.Equal(100, settings.LyricsPageTextSize);
        Assert.Equal(LyricsPageLook.DefaultTextColor, settings.LyricsPageTextColor);
        Assert.Equal(LyricsPageLook.DefaultBackgroundColor, settings.LyricsPageBackgroundColor);
    }

    [Fact]
    public void Apply_round_trips_every_choice_and_clamps_numbers()
    {
        var settings = new AppSettings();
        var vm = Create(settings);
        vm.ProjectorScreen = vm.ProjectorScreens[3];
        vm.StageScreen = vm.StageScreens[1];
        vm.Output2Screen = vm.Output2Screens[2];
        vm.Output2Theme = "Lower Third";
        vm.Output2FollowsBlack = false;
        vm.NdiSendsOutput2 = true;
        vm.NdiTransparent = true;
        vm.UiThemeChoice = vm.UiThemes[2];
        vm.Language = vm.Languages.First(l => l.Code == "nl");
        Assert.True(vm.LanguageChanged);
        vm.DefaultThemeName = "Lower Third";
        vm.DefaultBibleThemeName = "White on Black";
        vm.ItemThemesOverrideDefault = false;
        vm.DefaultBible = "NBV";
        vm.MaxLinesPerSlide = 99;
        vm.MaxVersesPerSlide = null;
        vm.ShowSongFooter = false;
        vm.SongFooterFirstSlideOnly = true;
        vm.CapitaliseFirstLetter = true;
        Assert.Contains("God, Heer, Jezus", vm.StandardWords, StringComparison.Ordinal);
        vm.OwnWords = " Vader \r\n\r\nhallelujah = halleluja\n-U";
        vm.ChurchCcliNumber = " 123 ";
        vm.FadeMilliseconds = 9000;
        vm.MinFontSize = 120;
        vm.MaxFontSize = 60;
        vm.ClearLiveOnRemove = false;
        vm.AdvanceToNextItem = false;
        vm.StageShowChords = false;
        vm.LogoPath = "logo.png";
        vm.LogoSizePercent = 1;
        vm.NdiEnabled = true;
        vm.NdiName = "  Church  ";
        vm.RemoteEnabled = true;
        vm.RemotePort = 80;
        vm.NewRemotePassword = "secret";
        vm.LyricsPageCustomHtml = "  <b>hi</b>  ";
        vm.McpPort = 99999;
        vm.TranslationPrompt = "Translate into {language}.\r\nCarefully.";

        vm.Apply();

        Assert.Equal(1, settings.ProjectorScreen);
        Assert.Equal("?|1280x720", settings.ProjectorScreenKey);
        Assert.Equal(0, settings.StageScreen);
        Assert.Equal("?|1920x1080", settings.StageScreenKey);
        Assert.Equal((1, "?|1280x720", "Lower Third", false, true), (settings.Output2Screen, settings.Output2ScreenKey, settings.Output2ThemeName, settings.Output2FollowsBlack, settings.NdiSendsOutput2));
        Assert.Equal(UiTheme.Dark, settings.UiTheme);
        Assert.Equal("nl", settings.Language);
        Assert.Equal("Lower Third", settings.DefaultThemeName);
        Assert.Equal("White on Black", settings.DefaultBibleThemeName);
        Assert.False(settings.ItemThemesOverrideDefault);
        Assert.Equal("NBV", settings.DefaultBible);
        Assert.Equal(40, settings.MaxLinesPerSlide);
        Assert.Equal(2, settings.MaxVersesPerSlide);
        Assert.False(settings.ShowSongFooter);
        Assert.True(settings.SongFooterFirstSlideOnly);
        Assert.True(settings.CapitaliseFirstLetter);
        Assert.Equal("Vader\nhallelujah = halleluja\n-U", settings.OwnWords);
        Assert.Equal("123", settings.ChurchCcliNumber);
        Assert.Equal(5000, settings.FadeMilliseconds);
        Assert.Equal(60, settings.MinFontSize);
        Assert.Equal(120, settings.MaxFontSize);
        Assert.False(settings.ClearLiveOnRemove);
        Assert.False(settings.AdvanceToNextItem);
        Assert.False(settings.StageShowChords);
        Assert.Equal("logo.png", settings.LogoPath);
        Assert.Equal(5, settings.LogoSizePercent);
        Assert.True(settings.NdiEnabled);
        Assert.True(settings.NdiTransparent);
        Assert.Equal("Church", settings.NdiName);
        Assert.True(settings.RemoteEnabled);
        Assert.Equal(1024, settings.RemotePort);
        Assert.True(RemotePassword.Verify("secret", settings.RemotePasswordHash));
        Assert.Equal("<b>hi</b>", settings.LyricsPageCustomHtml);
        Assert.Equal(65535, settings.McpPort);
        Assert.Equal("Translate into {language}.\nCarefully.", settings.TranslationPrompt);

        // Opened again, the stored values show, and blanks fall back to defaults.
        var again = Create(settings);
        Assert.True(again.HasRemotePassword);
        Assert.Equal("Leave empty to keep the current password", again.RemotePasswordHint);
        Assert.Equal("White on Black", again.DefaultBibleThemeName);
        Assert.Equal("NBV", again.DefaultBible);
        again.DefaultBibleThemeName = OptionsViewModel.SameAsSongs;
        again.Language = again.Languages[0];
        again.LogoPath = " ";
        again.NdiName = " ";
        again.LyricsPageCustomHtml = " ";
        again.TranslationPrompt = LyricsTranslator.DefaultPrompt.ReplaceLineEndings("\r\n");
        again.MaxLinesPerSlide = null;
        again.FadeMilliseconds = null;
        again.MinFontSize = null;
        again.MaxFontSize = null;
        again.LogoSizePercent = null;
        again.RemotePort = null;
        again.Apply();
        Assert.Null(settings.DefaultBibleThemeName);
        Assert.Null(settings.Language);
        Assert.Null(settings.LogoPath);
        Assert.Equal("Cantibeam", settings.NdiName);
        Assert.Null(settings.LyricsPageCustomHtml);
        Assert.Null(settings.TranslationPrompt);
        Assert.Equal(8, settings.MaxLinesPerSlide);
        Assert.Equal(300, settings.FadeMilliseconds);
        Assert.Equal(24, settings.MinFontSize);
        Assert.Equal(96, settings.MaxFontSize);
        Assert.Equal(50, settings.LogoSizePercent);
        Assert.Equal(1111, settings.RemotePort);
        Assert.True(RemotePassword.Verify("secret", settings.RemotePasswordHash));
    }

    [Fact]
    public async Task Logo_is_chosen_through_the_dialog_and_can_be_removed()
    {
        var vm = new OptionsViewModel(new AppSettings(), [], [], []) { PickImage = () => Task.FromResult<string?>("church.png") };
        await vm.ChooseLogoCommand.ExecuteAsync(null);
        Assert.Equal("church.png", vm.LogoPath);
        vm.RemoveLogoCommand.Execute(null);
        Assert.Null(vm.LogoPath);

        var cancelled = new OptionsViewModel(new AppSettings { LogoPath = "kept.png" }, [], [], []) { PickImage = () => Task.FromResult<string?>(null) };
        await cancelled.ChooseLogoCommand.ExecuteAsync(null);
        Assert.Equal("kept.png", cancelled.LogoPath);
        var noDialog = new OptionsViewModel(new AppSettings(), [], [], []);
        await noDialog.ChooseLogoCommand.ExecuteAsync(null);
        Assert.Null(noDialog.LogoPath);
    }

    [Fact]
    public async Task Switching_on_the_MCP_server_makes_a_token_and_setups_can_be_copied()
    {
        var copied = new List<string>();
        var settings = new AppSettings();
        var vm = new OptionsViewModel(settings, [], [], []) { CopyText = text => { copied.Add(text); return Task.CompletedTask; } };

        // Nothing to copy without a token.
        await vm.CopyMcpTokenCommand.ExecuteAsync(null);
        Assert.Empty(copied);

        vm.McpEnabled = true;
        Assert.True(vm.HasMcpToken);
        var token = vm.McpToken;
        Assert.True(token.Length >= BearerToken.MinimumLength);
        vm.McpEnabled = false;
        vm.McpEnabled = true;
        Assert.Equal(token, vm.McpToken);

        vm.McpPort = 2000;
        Assert.Equal(McpServerHost.Endpoint(2000), vm.McpEndpoint);
        await vm.CopyMcpTokenCommand.ExecuteAsync(null);
        await vm.CopyClaudeCodeSetupCommand.ExecuteAsync(null);
        await vm.CopyCodexSetupCommand.ExecuteAsync(null);
        await vm.CopyOpenCodeSetupCommand.ExecuteAsync(null);
        Assert.Equal(token, copied[0]);
        Assert.Equal(McpServerHost.ClaudeCodeCommand(2000, token), copied[1]);
        Assert.Equal(McpServerHost.CodexConfig(2000, token), copied[2]);
        Assert.Equal(McpServerHost.OpenCodeConfig(2000, token), copied[3]);
        Assert.Equal("Copied.", vm.McpCopyStatus);

        vm.NewMcpTokenCommand.Execute(null);
        Assert.NotEqual(token, vm.McpToken);
        Assert.StartsWith("A new token was made.", vm.McpCopyStatus, StringComparison.Ordinal);

        vm.Apply();
        Assert.True(settings.McpEnabled);
        Assert.Equal(2000, settings.McpPort);
        Assert.Equal(vm.McpToken, settings.McpTokenValue);
        Assert.Equal(vm.McpToken, new OptionsViewModel(settings, [], [], []).McpToken);

        // Without a clipboard nothing happens.
        await new OptionsViewModel(settings, [], [], []).CopyMcpTokenCommand.ExecuteAsync(null);
    }

    [Fact]
    public void AI_service_keys_and_models_are_kept_per_provider()
    {
        var settings = new AppSettings();
        var vm = Create(settings);
        vm.AiProviderChoice = vm.AiProviderChoices.First(p => p.Value == AiProvider.Claude);
        Assert.True(vm.AiEnabled);
        Assert.False(vm.AiIsCustom);
        Assert.Equal("Empty uses claude-opus-5-5", vm.AiModelHint);
        Assert.False(vm.HasAiKey);
        Assert.Equal("Needed for this service", vm.AiKeyHint);
        Assert.True(vm.HasAiKeyPage);
        Assert.Equal(new Uri(vm.AiKeyPage!), vm.AiKeyPageUri);
        vm.AiModel = "claude-model";
        vm.AiLightModel = " claude-small ";
        vm.NewAiApiKey = " sk-ant-key ";

        vm.AiProviderChoice = vm.AiProviderChoices.First(p => p.Value == AiProvider.Custom);
        Assert.Equal(string.Empty, vm.AiModel);
        Assert.Equal(string.Empty, vm.AiLightModel);
        Assert.Equal(string.Empty, vm.NewAiApiKey);
        Assert.True(vm.AiIsCustom);
        Assert.Equal("Needed, for example llama3.1", vm.AiModelHint);
        Assert.Equal("Only if the server asks for one", vm.AiKeyHint);
        Assert.False(vm.HasAiKeyPage);
        Assert.Null(vm.AiKeyPageUri);

        // Back to Claude: the model typed earlier returns.
        vm.AiProviderChoice = vm.AiProviderChoices.First(p => p.Value == AiProvider.Claude);
        Assert.Equal("claude-model", vm.AiModel);
        vm.NewAiApiKey = " sk-ant-key ";
        vm.AiBaseUrl = " ";
        vm.Apply();

        Assert.Equal(AiProvider.Claude, settings.AiProvider);
        Assert.Equal("claude-model", settings.AiModel);
        Assert.Null(settings.AiBaseUrl);
        Assert.Equal("sk-ant-key", settings.ToAiConfig()?.ApiKey);

        // The lighter model is kept per service and used only by the small tasks.
        Assert.Equal("claude-small", settings.AiLightModels["Claude"]);
        Assert.Equal("claude-model", settings.ToAiConfig()!.EffectiveModel);
        Assert.Equal("claude-small", settings.ToAiConfig()!.Light().EffectiveModel);

        settings.AiLightModels.Clear();
        Assert.Equal("claude-model", settings.ToAiConfig()!.Light().EffectiveModel);

        var again = Create(settings);
        Assert.True(again.HasAiKey);
        Assert.Equal("Leave empty to keep the current key", again.AiKeyHint);
        again.RemoveAiKeyCommand.Execute(null);
        Assert.False(again.HasAiKey);
        again.AiModel = " ";
        again.AiBaseUrl = " http://localhost:1/v1 ";
        again.ResetTranslationPromptCommand.Execute(null);
        again.Apply();
        Assert.Empty(settings.AiApiKeys);
        Assert.Null(settings.AiModel);
        Assert.Equal("http://localhost:1/v1", settings.AiBaseUrl);
        Assert.Null(settings.ToAiConfig());
    }

    [Fact]
    public void Screens_are_chosen_by_name_and_kept_when_not_connected()
    {
        ScreenInfo laptop = new("Built-in display", 1920, 1080, true);
        ScreenInfo projector = new("EPSON PJ", 1280, 800, false);
        ScreenInfo confidence = new("DELL P2419H", 1920, 1080, false);

        // Chosen when the projector was the second screen; now a monitor is listed before it.
        var settings = new AppSettings { ProjectorScreen = 1, ProjectorScreenKey = projector.Key, StageScreen = 2, StageScreenKey = confidence.Key };
        var vm = new OptionsViewModel(settings, [laptop, confidence, projector], [], []);
        Assert.Equal("Screen 3: EPSON PJ (1280x800)", vm.ProjectorScreen.Label);
        Assert.Equal("Screen 2: DELL P2419H (1920x1080)", vm.StageScreen.Label);
        Assert.Equal("Screen 1: Built-in display (1920x1080) (primary)", vm.ProjectorScreens[2].Label);

        // The projector is not plugged in now: the choice stays, and OK keeps it.
        vm = new OptionsViewModel(settings, [laptop, confidence], [], []);
        Assert.Equal("EPSON PJ (1280x800, not connected)", vm.ProjectorScreen.Label);
        vm.Apply();
        Assert.Equal(projector.Key, settings.ProjectorScreenKey);
        Assert.Equal(1, settings.ProjectorScreen);
        Assert.Equal(1, vm.StageScreen.Index);

        // Settings from before keys were stored use the number.
        vm = new OptionsViewModel(new AppSettings { ProjectorScreen = 0 }, [laptop, confidence], [], []);
        Assert.Equal(0, vm.ProjectorScreen.Index);
        Assert.Equal(laptop.Key, vm.ProjectorScreen.Key);
        var nameless = new OptionsViewModel(new AppSettings { ProjectorScreen = 4, ProjectorScreenKey = "?|800x600" }, [laptop], [], []);
        Assert.Equal("Screen 5 (800x600, not connected)", nameless.ProjectorScreen.Label);
    }

    [Fact]
    public void The_remote_control_keeps_a_port_of_its_own()
    {
        var settings = new AppSettings();
        var vm = Create(settings);
        Assert.Equal(1111m, vm.RemotePort);
        Assert.Equal(1113m, vm.RemoteControlPort);

        vm.RemoteControlPort = 1111;
        vm.Apply();
        Assert.Equal(1111, settings.RemotePort);
        Assert.Equal(1112, settings.RemoteControlPort);

        vm.RemotePort = 65535;
        vm.RemoteControlPort = 65535;
        vm.Apply();
        Assert.Equal(65534, settings.RemoteControlPort);

        vm.RemoteControlPort = null;
        vm.Apply();
        Assert.Equal(1113, settings.RemoteControlPort);

        // Encrypted by default; it can be turned off.
        Assert.True(vm.RemoteHttps);
        Assert.DoesNotContain("fingerprint", vm.RemoteHttpsHelp, StringComparison.Ordinal);
        vm.RemoteHttps = false;
        vm.Apply();
        Assert.False(settings.RemoteHttps);
        var withCertificate = new OptionsViewModel(settings, [], [], []) { RemoteCertificateFingerprint = "AB:CD" };
        Assert.False(withCertificate.RemoteHttps);
        Assert.EndsWith("Certificate fingerprint (SHA-256): AB:CD", withCertificate.RemoteHttpsHelp, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_control_token_is_made_when_switched_on_and_can_be_renewed_and_copied()
    {
        var settings = new AppSettings { RemoteControlPort = 2222, RemoteHttps = false };
        var copied = new List<string>();
        var vm = new OptionsViewModel(settings, [], [], []) { CopyText = text => { copied.Add(text); return Task.CompletedTask; } };
        Assert.False(vm.HasControlToken);
        Assert.Contains("port 2222 (http)", vm.ControlAddress, StringComparison.Ordinal);
        await vm.CopyControlTokenCommand.ExecuteAsync(null);
        Assert.Empty(copied);

        vm.ControlApiEnabled = true;
        var first = vm.ControlToken;
        Assert.True(first.Length >= 40);
        vm.NewControlTokenCommand.Execute(null);
        Assert.NotEqual(first, vm.ControlToken);
        Assert.Equal("A new token was made. Enter it in the Stream Deck plugin or Companion again.", vm.ControlCopyStatus);
        await vm.CopyControlTokenCommand.ExecuteAsync(null);
        Assert.Equal([vm.ControlToken], copied);
        Assert.Equal("Copied.", vm.ControlCopyStatus);
        vm.RemoteHttps = true;
        Assert.Contains("(https)", vm.ControlAddress, StringComparison.Ordinal);

        vm.Apply();
        Assert.True(settings.ControlApiEnabled);
        Assert.Equal(vm.ControlToken, settings.ControlTokenValue);
        Assert.True(new OptionsViewModel(settings, [], [], []).ControlApiEnabled);
    }

    [Theory]
    [InlineData("192.168.1.20", "https://192.168.1.20:1113/")]
    [InlineData("192.168.1.20:2000", "https://192.168.1.20:2000/")]
    [InlineData("http://kerk-pc:1113/remote", "http://kerk-pc:1113/remote")]
    [InlineData("https://kerk-pc:443", "https://kerk-pc/")]
    [InlineData("ftp://kerk-pc", null)]
    [InlineData("  ", null)]
    [InlineData("http://", null)]
    public void The_standby_address_is_completed_as_typed(string typed, string? expected) =>
        Assert.Equal(expected, OptionsViewModel.StandbyAddressUri(typed)?.ToString());

    [Fact]
    public void The_standby_settings_are_saved_and_another_address_trusts_its_certificate_anew()
    {
        var settings = new AppSettings { StandbyCertificate = "AB" };
        var vm = new OptionsViewModel(settings, [], [], []);
        Assert.Equal(string.Empty, vm.StandbyAddressProblem);
        vm.StandbyEnabled = true;
        Assert.StartsWith("Type the main computer's", vm.StandbyAddressProblem, StringComparison.Ordinal);
        vm.StandbyAddress = "192.168.1.20";
        Assert.Equal(string.Empty, vm.StandbyAddressProblem);
        vm.StandbyToken = " a-token ";
        vm.StandbyTakeoverSeconds = 500;
        vm.StandbyMirror = true;
        vm.Apply();
        Assert.Equal(("https://192.168.1.20:1113", "a-token", 60, true, true, null),
            (settings.StandbyAddress, settings.StandbyTokenValue, settings.StandbyTakeoverSeconds, settings.StandbyEnabled, settings.StandbyMirror, settings.StandbyCertificate));

        // The same address keeps the trusted certificate; another one forgets it.
        settings.StandbyCertificate = "CD";
        vm = new OptionsViewModel(settings, [], [], []);
        Assert.Equal(("https://192.168.1.20:1113", "a-token"), (vm.StandbyAddress, vm.StandbyToken));
        vm.Apply();
        Assert.Equal("CD", settings.StandbyCertificate);
        vm.StandbyAddress = "192.168.1.21";
        vm.Apply();
        Assert.Null(settings.StandbyCertificate);

        // Without a token it cannot follow.
        vm.StandbyToken = string.Empty;
        vm.Apply();
        Assert.False(settings.StandbyEnabled);
        Assert.Null(settings.StandbyTokenValue);
    }

    [Fact]
    public void The_media_fade_out_is_saved_within_limits()
    {
        var settings = new AppSettings();
        var vm = new OptionsViewModel(settings, [], [], []);
        Assert.Equal(1000m, vm.MediaFadeOutMilliseconds);
        vm.MediaFadeOutMilliseconds = 9000;
        vm.Apply();
        Assert.Equal(5000, settings.MediaFadeOutMilliseconds);
        vm.MediaFadeOutMilliseconds = null;
        vm.Apply();
        Assert.Equal(1000, settings.MediaFadeOutMilliseconds);

        vm.BibleMinFontSize = 70;
        vm.BibleMaxFontSize = 40;
        vm.Apply();
        Assert.Equal((40d, 70d), (settings.BibleMinFontSize!.Value, settings.BibleMaxFontSize!.Value));
        vm.BibleMinFontSize = 2;
        vm.BibleMaxFontSize = null;
        vm.Apply();
        Assert.Equal(8d, settings.BibleMinFontSize);
        Assert.Null(settings.BibleMaxFontSize);

        vm.CaptionModel = " whisper-large ";
        vm.Apply();
        Assert.Equal("whisper-large", settings.CaptionModel);
        vm.CaptionModel = " ";
        vm.Apply();
        Assert.Null(settings.CaptionModel);
    }

    [Fact]
    public void The_stage_layout_and_text_size_are_saved()
    {
        var settings = new AppSettings { StageLayout = StageLayout.ClockAndTimers, StageTextPercent = 50 };
        var vm = new OptionsViewModel(settings, [], [], []);
        Assert.Equal(StageLayout.ClockAndTimers, vm.StageLayoutChoice.Value);
        Assert.Equal(100m, vm.StageTextPercent);
        Assert.Equal(4, vm.StageLayouts.Count);
        Assert.Equal("Lyrics with the whole next slide", vm.StageLayouts[1].ToString());
        vm.StageLayoutChoice = vm.StageLayouts[2];
        vm.StageTextPercent = 175;
        vm.Apply();
        Assert.Equal(StageLayout.LyricsAndProjector, settings.StageLayout);
        Assert.Equal(175, settings.StageTextPercent);
        vm.StageTextPercent = null;
        vm.Apply();
        Assert.Equal(100, settings.StageTextPercent);
        Assert.Equal("projector", StageText.Key(StageLayout.LyricsAndProjector));
        Assert.Equal("lyrics", StageText.Key(StageLayout.Lyrics));
        Assert.Equal(200, StageText.Clamp(900));
    }

    [Fact]
    public void Stream_deck_keys_are_chosen_per_key_and_can_be_reset()
    {
        var settings = new AppSettings { StreamDeckKeys = ["black", "item:4"] };
        var vm = new OptionsViewModel(settings, [], [], []);
        Assert.False(vm.StreamDeckEnabled);
        Assert.Equal(70m, vm.StreamDeckBrightness);
        Assert.Equal(OptionsViewModel.StreamDeckKeysShown, vm.StreamDeckKeys.Count);
        Assert.Equal(StreamDeckLayout.Actions.Count, vm.StreamDeckActions.Count);
        var first = vm.StreamDeckKeys[0];
        Assert.Equal("Key 1", first.Label);
        Assert.Equal("black", first.Choice.Action);
        Assert.Equal("Black screen", first.Choice.ToString());
        Assert.False(first.NeedsArgument);
        Assert.Equal(string.Empty, first.ArgumentHint);
        Assert.Equal("4", vm.StreamDeckKeys[1].Argument);
        Assert.Equal("Item number in the schedule", vm.StreamDeckKeys[1].ArgumentHint);

        first.Choice = vm.StreamDeckActions.First(c => c.Action == "section");
        Assert.True(first.NeedsArgument);
        Assert.Equal("Section, such as C, V2 or B", first.ArgumentHint);
        first.Argument = "V2";
        vm.StreamDeckKeys[2].Choice = vm.StreamDeckActions.First(c => c.Action == "message");
        Assert.Equal("Message for the stage view", vm.StreamDeckKeys[2].ArgumentHint);
        vm.StreamDeckEnabled = true;
        vm.StreamDeckBrightness = 300;
        vm.Apply();
        Assert.True(settings.StreamDeckEnabled);
        Assert.Equal(100, settings.StreamDeckBrightness);
        Assert.Equal(["section:V2", "item:4", "none"], settings.StreamDeckKeys.Take(3));
        Assert.Equal(OptionsViewModel.StreamDeckKeysShown, settings.StreamDeckKeys.Count);

        vm.ResetStreamDeckKeysCommand.Execute(null);
        Assert.Equal("previous-item", vm.StreamDeckKeys[0].Choice.Action);
        Assert.Equal("C", vm.StreamDeckKeys[9].Argument);
        Assert.All(StreamDeckActionChoice.All, c => Assert.False(string.IsNullOrEmpty(c.Label)));

        // An XL's 32 keys stay when they were stored.
        settings.StreamDeckKeys = [.. StreamDeckLayout.Default(32).Select(k => k.ToString())];
        Assert.Equal(32, new OptionsViewModel(settings, [], [], []).StreamDeckKeys.Count);
    }


    [Fact]
    public void The_transition_between_slides_is_off_or_a_fade_from_quick_to_slow()
    {
        var settings = new AppSettings();
        var vm = Create(settings);
        Assert.Equal((300, "Quick fade (0.3 s)"), (vm.Transition.Milliseconds, vm.Transition.Label));
        Assert.Equal([0, 300, 500, 800, 1200, 2000, 3000], vm.Transitions.Select(t => t.Milliseconds));

        // A longer one, and none at all.
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        vm.Transition = vm.Transitions[5];
        Assert.Contains(nameof(vm.Transition), changed);
        vm.Apply();
        Assert.Equal(2000, settings.FadeMilliseconds);
        vm.Transition = vm.Transitions[0];
        vm.Apply();
        Assert.Equal((0, "Cut (no fade)"), (settings.FadeMilliseconds, vm.Transition.Label));

        // A list that goes away sets nothing; a time from an older version stays in the list as it is.
        vm.Transition = null!;
        Assert.Equal(0, vm.Transition.Milliseconds);
        var old = Create(new AppSettings { FadeMilliseconds = 250 });
        Assert.Equal((250, "Fade of 250 ms", 8), (old.Transition.Milliseconds, old.Transition.Label, old.Transitions.Count));
        old.Transition = old.Transitions[2];
        Assert.Equal((500, 7), (old.Transition.Milliseconds, old.Transitions.Count));
    }
}
