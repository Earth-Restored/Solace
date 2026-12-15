using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Solace.Db.Migrator.Core;
using Solace.Mobile.Android.Services;

namespace Solace.Mobile.Android;

public sealed partial class MainView : UserControl
{
    private readonly DispatcherTimer _logRefreshTimer;
    private MobileSettings? _settings;
    private string? _filesDir;
    private bool _suppressSettingsSave;
    private bool _logsDirty;
    private AvailableUpdateInfo? _availableUpdate;
    private Action? _cancelUpdateDownload;

    public MainView()
    {
        InitializeComponent();

        _logRefreshTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(250),
        };
        _logRefreshTimer.Tick += OnLogRefreshTick;

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        var activity = MainActivity.Current;
        _filesDir = activity?.FilesDir?.AbsolutePath;

        if (!string.IsNullOrEmpty(_filesDir))
        {
            _suppressSettingsSave = true;
            try
            {
                _settings = MobileSettingsStore.LoadOrCreate(_filesDir);
                SyncSettingsToUi();
            }
            finally
            {
                _suppressSettingsSave = false;
            }
        }

        if (_settings is { OnboardingCompleted: false })
        {
            ShowPanel(SetupPanel);
        }
        else
        {
            ShowPanel(DashboardPanel);
        }

        var controller = SolaceServerController.Instance;
        controller.StatusChanged += OnStatusChanged;
        controller.LogAppended += OnLogAppended;

        ApplyState(controller.State, controller.StatusMessage);
        _logsDirty = true;
        _logRefreshTimer.Start();

        if (activity is not null)
        {
            CurrentVersionText.Text = $"Installed version: {AndroidUpdateService.GetInstalledVersion(activity)} ({AndroidUpdateService.GetDeviceAbi()})";
            _ = CheckForUpdatesAsync(forceRefresh: false);
        }
    }

    private void OnUnloaded(object? sender, RoutedEventArgs e)
    {
        _logRefreshTimer.Stop();
        var controller = SolaceServerController.Instance;
        controller.StatusChanged -= OnStatusChanged;
        controller.LogAppended -= OnLogAppended;
    }

    private void SyncSettingsToUi()
    {
        if (_settings is null)
        {
            return;
        }

        AdminPasswordText.Text = _settings.InitialAdminPassword;
        EulaCheckBox.IsChecked = _settings.AcceptMinecraftEula;
        BuildplatesCheckBox.IsChecked = _settings.EnableBuildplates;
        SetupEulaCheckBox.IsChecked = _settings.AcceptMinecraftEula;
        SetupBuildplatesCheckBox.IsChecked = _settings.EnableBuildplates;
        UpdateChannelComboBox.SelectedIndex = _settings.UpdateChannel is UpdateChannel.Prerelease ? 1 : 0;
        BuildplateMemoryComboBox.SelectedIndex = _settings.BuildplateMaxMemoryMb switch
        {
            <= 768 => 0,
            <= 1024 => 1,
            <= 1536 => 2,
            _ => 3,
        };
        RefreshResourcePackStatus();
    }

    private void RefreshResourcePackStatus()
    {
        if (string.IsNullOrEmpty(_filesDir))
        {
            return;
        }

        GenoaPackStatusText.Text = ResourcePackImporter.IsGenoaPackImported(_filesDir)
            ? "Genoa resource pack: Imported"
            : "Genoa resource pack: Default stub";
        MinecraftAssetsStatusText.Text = ResourcePackImporter.AreMinecraftAssetsImported(_filesDir)
            ? "Minecraft 1.20.5 textures: Imported"
            : "Minecraft 1.20.5 textures: Not imported";
    }

    private void ShowPanel(Control activePanel)
    {
        SetupPanel.IsVisible = ReferenceEquals(activePanel, SetupPanel);
        DashboardPanel.IsVisible = ReferenceEquals(activePanel, DashboardPanel);
        SettingsPanel.IsVisible = ReferenceEquals(activePanel, SettingsPanel);
        InfoPanel.IsVisible = ReferenceEquals(activePanel, InfoPanel);
    }

    private void OnStatusChanged(object? sender, SolaceServerController.StatusChangedEventArgs args)
        => Dispatcher.UIThread.Post(() => ApplyState(args.State, args.Message));

    private void OnLogAppended(object? sender, SolaceServerController.LogAppendedEventArgs args)
        => _logsDirty = true;

    private void OnLogRefreshTick(object? sender, EventArgs e)
    {
        if (!_logsDirty || !LogsExpander.IsExpanded)
        {
            return;
        }

        _logsDirty = false;
        LogsBox.Text = string.Join(Environment.NewLine, SolaceServerController.Instance.GetLogSnapshot());
        LogsBox.CaretIndex = LogsBox.Text.Length;
    }

    private void OnLogsExpandedChanged(object? sender, RoutedEventArgs e)
    {
        if (LogsExpander.IsExpanded)
        {
            _logsDirty = true;
            OnLogRefreshTick(this, EventArgs.Empty);
        }
    }

    private void ApplyState(MobileServerState state, string message)
    {
        StatusText.Text = $"Status: {message}";
        StartButton.IsEnabled = state is MobileServerState.Stopped or MobileServerState.Faulted;
        StopButton.IsEnabled = state is not MobileServerState.Stopped and not MobileServerState.Stopping and not MobileServerState.Faulted;
        OpenPortalButton.IsEnabled = state is MobileServerState.Running;
        ImportV0Button.IsEnabled = state is MobileServerState.Running;
    }

    private void OnGenerateSetupPasswordClick(object? sender, RoutedEventArgs e)
        => SetupAdminPasswordBox.Text = MobileSettingsStore.GenerateAdminPassword();

    private void OnFinishSetupClick(object? sender, RoutedEventArgs e)
    {
        var activity = MainActivity.Current;
        if (activity is not null && !activity.IsBackgroundAllowed())
        {
            BackgroundWarningBanner.IsVisible = true;
            return;
        }

        CompleteOnboarding();
    }

    private void OnContinueWithoutBackgroundClick(object? sender, RoutedEventArgs e)
        => CompleteOnboarding();

    private void CompleteOnboarding()
    {
        BackgroundWarningBanner.IsVisible = false;

        if (_settings is not null && !string.IsNullOrEmpty(_filesDir))
        {
            var enteredPassword = SetupAdminPasswordBox.Text?.Trim();
            if (!string.IsNullOrEmpty(enteredPassword))
            {
                _settings.InitialAdminPassword = enteredPassword;
            }

            _settings.AcceptMinecraftEula = SetupEulaCheckBox.IsChecked is true;
            _settings.EnableBuildplates = SetupBuildplatesCheckBox.IsChecked is true;
            _settings.OnboardingCompleted = true;
            MobileSettingsStore.Save(_filesDir, _settings);

            _suppressSettingsSave = true;
            try
            {
                SyncSettingsToUi();
            }
            finally
            {
                _suppressSettingsSave = false;
            }
        }

        ShowPanel(DashboardPanel);
    }

    private void OnOpenSettingsClick(object? sender, RoutedEventArgs e)
        => ShowPanel(SettingsPanel);

    private void OnOpenInfoClick(object? sender, RoutedEventArgs e)
        => ShowPanel(InfoPanel);

    private void OnBackToDashboardClick(object? sender, RoutedEventArgs e)
        => ShowPanel(DashboardPanel);

    private void OnStartClick(object? sender, RoutedEventArgs e)
    {
        var activity = MainActivity.Current;
        if (activity is null)
        {
            return;
        }

        activity.RequestNotificationPermissionIfNeeded();
        SolaceServerController.RequestStart(activity);
    }

    private void OnStopClick(object? sender, RoutedEventArgs e)
    {
        var activity = MainActivity.Current;
        if (activity is null)
        {
            return;
        }

        SolaceServerController.RequestStop(activity);
    }

    private void OnOpenPortalClick(object? sender, RoutedEventArgs e)
    {
        var token = Solace.WebPortal.WebPortalHost.CreateLocalAdminAutoLoginToken();
        MainActivity.Current?.OpenUrlInBrowser($"http://127.0.0.1:5000/Account/LocalAutoLogin?token={Uri.EscapeDataString(token)}");
    }

    private void OnCopyAdminPasswordClick(object? sender, RoutedEventArgs e)
    {
        if (_settings is not null)
        {
            MainActivity.Current?.CopyToClipboard("Solace Admin Password", _settings.InitialAdminPassword);
        }
    }

    private void OnPermissionsClick(object? sender, RoutedEventArgs e)
    {
        var activity = MainActivity.Current;
        if (activity is null)
        {
            return;
        }

        activity.RequestNotificationPermissionIfNeeded();
        activity.RequestBatteryOptimizationExemption();
    }

    private void OnSettingsChanged(object? sender, RoutedEventArgs e)
    {
        if (_suppressSettingsSave || _settings is null || string.IsNullOrEmpty(_filesDir))
        {
            return;
        }

        _settings.AcceptMinecraftEula = EulaCheckBox.IsChecked is true;
        _settings.EnableBuildplates = BuildplatesCheckBox.IsChecked is true;
        MobileSettingsStore.Save(_filesDir, _settings);
    }

    private void OnUpdateChannelChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressSettingsSave || _settings is null || string.IsNullOrEmpty(_filesDir))
        {
            return;
        }

        _settings.UpdateChannel = UpdateChannelComboBox.SelectedIndex is 1
            ? UpdateChannel.Prerelease
            : UpdateChannel.Stable;
        MobileSettingsStore.Save(_filesDir, _settings);
    }

    private void OnBuildplateMemoryChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressSettingsSave || _settings is null || string.IsNullOrEmpty(_filesDir))
        {
            return;
        }

        _settings.BuildplateMaxMemoryMb = BuildplateMemoryComboBox.SelectedIndex switch
        {
            0 => 768,
            1 => 1024,
            3 => 2048,
            _ => 1536,
        };
        MobileSettingsStore.Save(_filesDir, _settings);
    }

    private async void OnImportGenoaPackClick(object? sender, RoutedEventArgs e)
    {
        var activity = MainActivity.Current;
        if (activity is null || string.IsNullOrEmpty(_filesDir))
        {
            return;
        }

        ImportGenoaPackButton.IsEnabled = false;
        ImportMinecraftJarButton.IsEnabled = false;
        ResourcePackStatusText.IsVisible = true;
        ResourcePackStatusText.Text = "Select vanilla Genoa resource pack...";

        string? pickedFile = null;
        try
        {
            pickedFile = await activity.PickGenoaPackAsync();
            if (string.IsNullOrEmpty(pickedFile))
            {
                ResourcePackStatusText.Text = "Import cancelled.";
                return;
            }

            ResourcePackStatusText.Text = "Importing Genoa resource pack...";
            await Task.Run(() => ResourcePackImporter.ImportGenoaPackAsync(pickedFile, _filesDir, CancellationToken.None));
            RefreshResourcePackStatus();
            ResourcePackStatusText.Text = "Genoa resource pack imported. Restart the server if it is currently running.";
        }
        catch (Exception exception)
        {
            SolaceServerController.Instance.AppendLog($"[ERR] Genoa pack import failed: {exception.Message}");
            ResourcePackStatusText.Text = $"Genoa pack import failed: {exception.Message}";
        }
        finally
        {
            if (!string.IsNullOrEmpty(pickedFile))
            {
                try
                {
                    File.Delete(pickedFile);
                }
                catch
                {
                }
            }

            ImportGenoaPackButton.IsEnabled = true;
            ImportMinecraftJarButton.IsEnabled = true;
        }
    }

    private async void OnImportMinecraftJarClick(object? sender, RoutedEventArgs e)
    {
        var activity = MainActivity.Current;
        if (activity is null || string.IsNullOrEmpty(_filesDir))
        {
            return;
        }

        ImportGenoaPackButton.IsEnabled = false;
        ImportMinecraftJarButton.IsEnabled = false;
        ResourcePackStatusText.IsVisible = true;
        ResourcePackStatusText.Text = "Select Minecraft 1.20.5 client .jar...";

        string? pickedFile = null;
        try
        {
            pickedFile = await activity.PickMinecraftJarAsync();
            if (string.IsNullOrEmpty(pickedFile))
            {
                ResourcePackStatusText.Text = "Import cancelled.";
                return;
            }

            ResourcePackStatusText.Text = "Extracting Minecraft 1.20.5 textures (this may take a moment)...";
            var count = await Task.Run(() => ResourcePackImporter.ImportMinecraftJarAsync(pickedFile, _filesDir, CancellationToken.None));
            RefreshResourcePackStatus();
            ResourcePackStatusText.Text = $"Imported {count} Minecraft 1.20.5 asset files.";
        }
        catch (Exception exception)
        {
            SolaceServerController.Instance.AppendLog($"[ERR] Minecraft .jar import failed: {exception.Message}");
            ResourcePackStatusText.Text = $"Minecraft .jar import failed: {exception.Message}";
        }
        finally
        {
            if (!string.IsNullOrEmpty(pickedFile))
            {
                try
                {
                    File.Delete(pickedFile);
                }
                catch
                {
                }
            }

            ImportGenoaPackButton.IsEnabled = true;
            ImportMinecraftJarButton.IsEnabled = true;
        }
    }

    private async void OnCheckUpdatesClick(object? sender, RoutedEventArgs e)
    {
        CheckUpdatesButton.IsEnabled = false;
        UpdateCheckStatusText.IsVisible = true;
        UpdateCheckStatusText.Text = "Checking GitHub Releases...";
        try
        {
            await CheckForUpdatesAsync(forceRefresh: true);
        }
        finally
        {
            CheckUpdatesButton.IsEnabled = true;
        }
    }

    private async Task CheckForUpdatesAsync(bool forceRefresh)
    {
        var activity = MainActivity.Current;
        if (activity is null || _settings is null || string.IsNullOrEmpty(_filesDir))
        {
            return;
        }

        try
        {
            var update = await AndroidUpdateService.CheckForUpdateAsync(
                activity,
                _filesDir,
                _settings.UpdateChannel,
                forceRefresh,
                CancellationToken.None);

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _availableUpdate = update;
                if (update is not null)
                {
                    UpdateBannerTitle.Text = $"Update available: {update.TagName}";
                    UpdateBanner.IsVisible = true;
                    if (forceRefresh)
                    {
                        UpdateCheckStatusText.IsVisible = true;
                        UpdateCheckStatusText.Text = $"Found {update.TagName} ({update.ApkAssetName}). Return to Dashboard to download & install.";
                    }
                }
                else
                {
                    UpdateBanner.IsVisible = false;
                    if (forceRefresh)
                    {
                        UpdateCheckStatusText.IsVisible = true;
                        UpdateCheckStatusText.Text = "You are up to date.";
                    }
                }
            });
        }
        catch (Exception ex)
        {
            if (forceRefresh)
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    UpdateCheckStatusText.IsVisible = true;
                    UpdateCheckStatusText.Text = $"Update check failed: {ex.Message}";
                });
            }
        }
    }

    private async void OnDownloadUpdateClick(object? sender, RoutedEventArgs e)
    {
        var activity = MainActivity.Current;
        if (activity is null || _availableUpdate is null)
        {
            return;
        }

        if (!activity.CanInstallPackages())
        {
            UpdateProgressText.IsVisible = true;
            UpdateProgressText.Text = "Allow 'Install unknown apps' for Solace Server, then tap Download & Install again.";
            activity.RequestInstallPackagesPermission();
            return;
        }

        var cacheDir = activity.CacheDir?.AbsolutePath ?? _filesDir ?? Path.GetTempPath();
        _cancelUpdateDownload?.Invoke();

        using var cts = new CancellationTokenSource();
        _cancelUpdateDownload = cts.Cancel;

        DownloadUpdateButton.IsEnabled = false;
        CancelUpdateButton.IsVisible = true;
        UpdateProgressBar.IsVisible = true;
        UpdateProgressBar.IsIndeterminate = true;
        UpdateProgressBar.Value = 0;
        UpdateProgressText.IsVisible = true;
        UpdateProgressText.Text = "Starting download...";

        try
        {
            var progress = new Progress<UpdateDownloadProgress>(p =>
            {
                if (p.Percent is { } pct)
                {
                    UpdateProgressBar.IsIndeterminate = false;
                    UpdateProgressBar.Value = pct;
                    var downloadedMb = p.BytesDownloaded / (1024.0 * 1024.0);
                    var totalMb = (p.TotalBytes ?? 0) / (1024.0 * 1024.0);
                    UpdateProgressText.Text = string.Create(
                        CultureInfo.InvariantCulture,
                        $"{p.Stage} {downloadedMb:F1} / {totalMb:F1} MB ({pct:F0}%)");
                }
                else
                {
                    UpdateProgressBar.IsIndeterminate = true;
                    UpdateProgressText.Text = p.Stage;
                }
            });

            var apkPath = await AndroidUpdateService.DownloadAndVerifyApkAsync(
                _availableUpdate,
                cacheDir,
                progress,
                cts.Token);

            activity.InstallApk(apkPath);
        }
        catch (OperationCanceledException)
        {
            UpdateProgressText.Text = "Download cancelled.";
        }
        catch (Exception ex)
        {
            SolaceServerController.Instance.AppendLog($"[ERR] Auto-update failed: {ex.Message}");
            UpdateProgressText.Text = $"Update failed: {ex.Message}";
        }
        finally
        {
            _cancelUpdateDownload = null;
            DownloadUpdateButton.IsEnabled = true;
            CancelUpdateButton.IsVisible = false;
            UpdateProgressBar.IsIndeterminate = false;
        }
    }

    private void OnCancelUpdateClick(object? sender, RoutedEventArgs e)
        => _cancelUpdateDownload?.Invoke();

    private void OnCopyEndpointClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Avalonia.Controls.Button { Tag: string endpoint })
        {
            MainActivity.Current?.CopyToClipboard("Solace Endpoint", endpoint);
        }
    }

    private void OnCopyLogsClick(object? sender, RoutedEventArgs e)
    {
        var logs = string.Join(Environment.NewLine, SolaceServerController.Instance.GetLogSnapshot());
        if (!string.IsNullOrEmpty(logs))
        {
            MainActivity.Current?.CopyToClipboard("Solace Server Logs", logs);
        }
    }

    private void OnClearLogsClick(object? sender, RoutedEventArgs e)
    {
        SolaceServerController.Instance.ClearLogs();
        LogsBox.Text = string.Empty;
        _logsDirty = false;
    }

    private async void OnImportV0BackupClick(object? sender, RoutedEventArgs e)
    {
        var activity = MainActivity.Current;
        if (activity is null || _settings is null || string.IsNullOrEmpty(_filesDir))
        {
            return;
        }

        ImportV0Button.IsEnabled = false;
        MigrationStatusText.IsVisible = true;
        MigrationStatusText.Text = "Select solace-v0-backup.zip...";

        string? pickedZip = null;
        try
        {
            pickedZip = await activity.PickBackupZipAsync();
            if (string.IsNullOrEmpty(pickedZip))
            {
                MigrationStatusText.Text = "Import cancelled.";
                return;
            }

            MigrationStatusText.Text = "Migrating < 1.0.0 SQLite databases into PostgreSQL 18...";
            var progress = new Progress<SolaceMigrationProgress>(p =>
            {
                var line = $"[migrator] {p.Stage}: {p.Message}";
                SolaceServerController.Instance.AppendLog(line);
                MigrationStatusText.Text = $"{p.Stage}: {p.Message}";
            });

            var options = new SolaceMigrationOptions
            {
                OldPath = string.Empty,
                PostgresHost = "127.0.0.1",
                PostgresPort = 5432,
                PostgresUsername = "postgres",
                PostgresPassword = _settings.PostgresPassword,
                ObjectStoreEndpoint = "http://127.0.0.1:5052",
            };

            await Task.Run(async () =>
            {
                await using var zipStream = File.OpenRead(pickedZip);
                var engine = new SolaceMigrationEngine();
                await engine.MigrateFromZipArchiveAsync(
                    zipStream,
                    options,
                    tempDirectory: Path.Combine(_filesDir, "tmp-migration"),
                    progress: progress,
                    cancellationToken: CancellationToken.None);
            });

            MigrationStatusText.Text = "Migration complete! Restart the server if needed to refresh caches.";
        }
        catch (Exception exception)
        {
            SolaceServerController.Instance.AppendLog($"[ERR] v0 migration failed: {exception.Message}");
            MigrationStatusText.Text = $"Migration failed: {exception.Message}";
        }
        finally
        {
            if (!string.IsNullOrEmpty(pickedZip))
            {
                try
                {
                    File.Delete(pickedZip);
                }
                catch
                {
                }
            }

            ImportV0Button.IsEnabled = SolaceServerController.Instance.State is MobileServerState.Running;
        }
    }
}
