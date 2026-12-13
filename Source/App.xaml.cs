using System.Windows;
namespace Faemyr;

public partial class App : Application
{
    void Window_Loaded(object sender, RoutedEventArgs e) { if (sender is Window window) { window.Icon ??= new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/Faemyr.ico")); NativeAppearance.Apply(window); } }
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Release packaging: would this build's updater accept the signed list?
        if (e.Args is [UpdateSignature.VerifyArgument, var sumsPath, var signaturePath, var tag])
        { Shutdown(UpdateSignature.VerifyFiles(sumsPath, signaturePath, tag)); return; }
        // Old portable and installer shortcuts still work, but the actual Windows
        // process/session always belongs to the renamed executable.
        if (AppBrand.ForwardLegacyLaunch(e.Args))
        { Shutdown(0); return; }
        AppUpdater.RestoreHelperWorkingDirectory(e.Args);
        L.Load();
#if UPDATE_INTEGRATION_TEST
  UpdateIntegrationHooks.Configure();
  if(UpdateIntegrationHooks.CrashStartup(e.Args)){Environment.Exit(57);return;}
  if(UpdateIntegrationHooks.Enabled&&e.Args is ["--update-fixture"]){UpdateIntegrationHooks.Seed();Shutdown(0);return;}
  if(UpdateIntegrationHooks.Enabled&&e.Args is ["--update-unpack-fixture",var archive]){Shutdown(UpdateIntegrationHooks.Unpack(archive));return;}
  if(UpdateIntegrationHooks.Enabled&&e.Args is ["--update-network-fixture"]){Shutdown(await UpdateIntegrationHooks.TestNetwork());return;}
#endif
        // An update unpacked by the previous version: replace that copy's program files, then open it.
        if (e.Args.Length >= 3 && e.Args[0] == AppUpdater.ApplyArgument && int.TryParse(e.Args[2], out int updating))
        { Shutdown(AppUpdater.RunApply(e.Args[1], updating, !e.Args.Contains("--no-relaunch"))); return; }
        if (e.Args.Length >= 5 && e.Args[0] == AppUpdater.SetupArgument && int.TryParse(e.Args[2], out int installing) && UpdateChecker.Parse(e.Args[4]) is { } version)
        { Shutdown(AppUpdater.RunSetup(e.Args[1], installing, e.Args[3], version, !e.Args.Contains("--no-relaunch"))); return; }
        if (e.Args.Length >= 2 && e.Args[0] == AppUpdater.RecoverArgument)
        {
            int? waiting = e.Args.Length > 2 && int.TryParse(e.Args[2], out int pid) ? pid : null;
            Shutdown(AppUpdater.RunRecovery(e.Args[1], waiting, !e.Args.Contains("--no-relaunch")));
            return;
        }
        // Test and benchmark runs never contact lyric services on their own; a test
        // that exercises automatic search clears this flag and injects a mock.
        if (e.Args.Length > 0 && (e.Args[0].EndsWith("-test") || e.Args[0] == "--startup-benchmark") && Environment.GetEnvironmentVariable("FAEMYR_LYRICS_OFFLINE") == null)
            Environment.SetEnvironmentVariable("FAEMYR_LYRICS_OFFLINE", "1");
        // Test output directories are compared with full paths inside the tests;
        // a relative directory would make path-based checks fail spuriously.
        if (e.Args.Length >= 2 && e.Args[0].EndsWith("-test") && !string.IsNullOrWhiteSpace(e.Args[1]))
            e.Args[1] = System.IO.Path.GetFullPath(e.Args[1]);
        // Nor do they check for updates or write daily backups.
        if (e.Args.Length > 0 && (e.Args[0].EndsWith("-test") || e.Args[0].EndsWith("-check") || e.Args[0] == "--startup-benchmark"))
            foreach (string feature in new[] { "UPDATE", "BACKUP", "SCROBBLE", "COVER_ART" })
                if (Environment.GetEnvironmentVariable("FAEMYR_" + feature + "_OFFLINE") == null)
                    Environment.SetEnvironmentVariable("FAEMYR_" + feature + "_OFFLINE", "1");
        // After a restart for a restore, wait until the previous instance has closed its files.
        int wait = Array.IndexOf(e.Args, "--after-exit");
        if (wait >= 0 && wait + 1 < e.Args.Length && int.TryParse(e.Args[wait + 1], out int previous))
            try
            { using var old = System.Diagnostics.Process.GetProcessById(previous); old.WaitForExit(15000); }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
        if (e.Args.Contains("--register-windows-app-only"))
        { var result = DesktopApplicationRegistration.RegisterCurrent(); Shutdown(result.Registered ? 0 : 1); return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--album-discs-test")
        { try { await AlbumDiscsTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "album-discs-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--gallery-sections-test")
        { try { await GallerySectionsTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "gallery-sections-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--album-page-scroll-test")
        { try { await AlbumPageScrollTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "album-page-scroll-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--page-play-test")
        { try { await PagePlayTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "page-play-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--album-quality-test")
        { try { await AlbumQualityTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "album-quality-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--page-backdrop-test")
        { try { await PageBackdropTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "page-backdrop-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--lyrics-auto-live-check")
        { try { await FullscreenLyricsTests.AutoLiveCheck(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "lyrics-auto-live-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--fullscreen-lyrics-test")
        { try { await FullscreenLyricsTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "fullscreen-lyrics-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--maximized-header-test")
        { try { await MaximizedHeaderTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "maximized-header-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--top-bar-test")
        { try { await TopBarTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "top-bar-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--app-registration-test")
        { try { DesktopApplicationRegistrationTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "app-registration-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--windows-media-test")
        { try { await WindowsMediaSessionTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "windows-media-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--window-motion-test")
        { try { await WindowMotionTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "window-motion-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] is "--artist-biography-test" or "--artist-biography-live-check")
        { try { if (e.Args[0] == "--artist-biography-test") await ArtistBiographyTests.Run(e.Args[1]); else await ArtistBiographyTests.Live(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "artist-biography-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--artist-hero-test")
        { try { await ArtistHeroTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "artist-hero-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--playlist-cover-test")
        { try { await PlaylistCoverTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "playlist-cover-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--lyrics-seek-test")
        { try { await LyricsSeekTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "lyrics-seek-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--library-sync-test")
        { try { await LibrarySyncTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "library-sync-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--startup-smoke-test")
        { try { await StartupSmokeTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "startup-smoke-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--desktop-players-test")
        { try { await DesktopPlayersTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "desktop-players-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--endpoint-sharing-test")
        { try { await EndpointSharingTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "endpoint-sharing-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 3 && e.Args[0] == "--inspect-pcm")
        { try { await PcmInspection.Run(e.Args[1], e.Args[2]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "inspection-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--localization-test")
        { try { await LocalizationTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "localization-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--automatic-audio-test")
        { try { await AutomaticAudioTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "automatic-audio-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--pcm-compatibility-test")
        { try { await PcmCompatibilityTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "pcm-compatibility-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--exclusive-probe")
        { try { ExclusiveDiagnostics.Probe(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "exclusive-probe-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--library-tools-test")
        { try { await LibraryToolsTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "library-tools-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--settings-capture")
        { try { await SettingsCapture.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "settings-capture-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--accessibility-test")
        { try { await AccessibilityTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "accessibility-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--scrobbling-test")
        { try { await ScrobblingTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "scrobbling-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--listening-stats-test")
        { try { await ListeningStatsTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "listening-stats-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--collection-ui-test")
        { try { await CollectionUiTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "collection-ui-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--fullscreen-test")
        { try { await FullscreenPlayerTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "fullscreen-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] is "--artist-photo-test" or "--artist-photo-live-test")
        { try { await ArtistPhotoTests.Run(e.Args[1], e.Args[0] == "--artist-photo-live-test"); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "artist-photo-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--customization-test")
        { try { await CustomizationTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "customization-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--visualizer-ui-test")
        { try { await VisualizerUiTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "visualizer-ui-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--visualizer-streaming-test")
        { try { await VisualizerStreamingTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "visualizer-streaming-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--upgrade-ui-test")
        { try { await UpgradeUiTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "upgrade-ui-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--upgrade-test")
        { try { await UpgradeTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "upgrade-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--player-state-test")
        { try { await PlayerStateTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "player-state-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--desktop-playback-test")
        { try { await DesktopPlaybackTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "desktop-playback-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--settings-window-test")
        { try { await SettingsWindowTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "settings-window-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--fullscreen-visualizer-test")
        { try { await FullscreenVisualizerTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "fullscreen-visualizer-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 3 && e.Args[0] == "--seed-benchmark-library")
        { try { await BenchmarkLibrary.Seed(e.Args[1], int.Parse(e.Args[2])); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "seed-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--app-update-test")
        { try { await AppUpdateTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "app-update-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--maintenance-test")
        { try { await MaintenanceTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "maintenance-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--fullscreen-glass-test")
        { try { await FullscreenGlassTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "fullscreen-glass-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--fullscreen-motion-test")
        { try { await FullscreenMotionTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "fullscreen-motion-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--equalizer-device-test")
        { try { await EqualizerDeviceTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "equalizer-device-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--asio-test")
        { try { await AsioTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "asio-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--playback-experience-test")
        { try { await PlaybackExperienceTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "playback-experience-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--equalizer-test")
        { try { await EqualizerTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "equalizer-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--search-panel-test")
        { try { await SearchPanelTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "search-panel-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--search-text-test")
        { try { await SearchTextTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "search-text-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--library-probe-test")
        { try { await LibraryProbeTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "library-probe-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--decoder-release-test")
        { try { await DecoderReleaseTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "decoder-release-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--wasapi-render-test")
        { try { await ExactWasapiOutTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "wasapi-render-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--audio-safety-test")
        { try { await AudioSafetyTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "audio-safety-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--audio-features-test")
        { try { await AudioFeatureTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "audio-features-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--lyrics-live-check")
        { try { await LyricsTests.LiveCheck(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "lyrics-live-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--experience-test")
        { try { await ExperienceTests.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "experience-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--audio-check")
        { try { await AudioDiagnostics.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.Directory.CreateDirectory(e.Args[1]); System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "audio-error.txt"), ex.ToString()); Shutdown(1); } return; }
        if (e.Args.Length >= 2 && e.Args[0] == "--self-test")
        { try { await SelfTest.Run(e.Args[1]); Shutdown(0); } catch (Exception ex) { System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[1], "test-error.txt"), ex.ToString()); Shutdown(1); } return; }
        ErrorLog.Install(this);
        if (!AppUpdater.BeforeStartup(e.Args, out Action? confirmUpdateStartup))
        { Shutdown(1); return; }
        // A restore chosen in Settings → Maintenance happens here, before anything is loaded.
        if (e.Args.Length == 0 || e.Args[0] == "--after-exit" || e.Args[0] == "--register-windows-app")
            DataBackup.ApplyPendingRestore();
        if (e.Args.Length >= 2 && e.Args[0] == "--startup-benchmark")
            StartupMetrics.Start(e.Args[1]);
        if (!StartupMetrics.Enabled && e.Args.Contains("--register-windows-app"))
            DesktopApplicationRegistration.RegisterCurrent();
        Themes.Load();
        var main = new MainWindow { ConfirmUpdateStartup = confirmUpdateStartup };
#if UPDATE_INTEGRATION_TEST
  if(UpdateIntegrationHooks.Enabled){main.Opacity=0;main.ShowInTaskbar=false;}
#endif
        if (StartupMetrics.Enabled)
        { main.Opacity = 0; main.ShowInTaskbar = false; }
        main.Show();
    }
}
