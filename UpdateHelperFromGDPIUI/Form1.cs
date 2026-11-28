using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using GDPIUI.WizardShared;
using UpdateHelperFromGDPIUI.Models;
using UpdateHelperFromGDPIUI.Services;

namespace UpdateHelperFromGDPIUI
{
    public partial class Form1 : Form
    {
        private readonly LocalizationService _localization = new LocalizationService();
        private readonly GoodbyeDpiScanner _scanner = new GoodbyeDpiScanner();
        private readonly MigrationArchiveService _archiveService = new MigrationArchiveService();
        private readonly SystemRequirementsService _requirementsService = new SystemRequirementsService();
        private readonly PrerequisiteInstallerService _prerequisiteInstaller;
        private readonly CdpiInstallerService _cdpiInstaller;
        private CancellationTokenSource _operationCancellation;
        private ScanResult _scanResult;
        private ArchiveCreationResult _archiveResult;
        private SystemRequirementsReport _requirementsReport;
        private CdpiInstallationResult _installationResult;
        private CdpiInstallationMode _installationMode;
        private int _currentPage;
        private bool _busy;
        private bool _initializingLanguage;
        private bool _closeWhenIdle;
        private readonly bool _removeLegacyApplication;
        private readonly bool _sourceProvidedByGoodbyeDpiUi;
        private bool _restartRequired;
        private bool _migrationArchiveTransferred;
        private string _migrationTransferWarning;
        private string _temporaryMigrationDirectory;
        private string _lastLoggedCdpiStage;
        private string _lastLoggedPrerequisiteStage;
#if DEBUG
        private readonly string _debugCdpiPackagePath;
        private readonly bool _debugForceOsUnsupported;
        private readonly bool _debugForceFrameworkMissing;
        private readonly bool _debugForceDesktopRuntimeMissing;
        private readonly bool _debugForceDiskSpaceInsufficient;
        private readonly bool _debugForceDiskSpaceUnknown;
        private readonly bool _debugForceRequirementsReady;
#endif

        public Form1()
            : this(Environment.GetCommandLineArgs())
        {
        }

        internal Form1(string[] commandLineArguments)
        {
            _prerequisiteInstaller = new PrerequisiteInstallerService(_requirementsService);
            _cdpiInstaller = new CdpiInstallerService();
            InitializeComponent();
            InitializeWizardControls();
            InitializeLanguageSelector();
            InitializeReleaseSourceSelector();
            string providedSource;
            _sourceProvidedByGoodbyeDpiUi = SourceLocator.TryGetGoodbyeDpiPath(
                commandLineArguments,
                out providedSource);
            _removeLegacyApplication = !HasCommandLineFlag(commandLineArguments, "--no-remove");
            _removeLegacyCheckBox.Checked = _removeLegacyApplication;
            _removeLegacyCheckBox.Enabled = _removeLegacyApplication;
            _createRecoveryBackupCheckBox.Checked = false;
            _createRecoveryBackupCheckBox.Visible = false;
            _createRecoveryBackupCheckBox.Enabled = false;
            _removeLegacyCheckBox.CheckedChanged += RemoveLegacyCheckBox_CheckedChanged;
#if DEBUG
            _debugCdpiPackagePath = ReadDebugCdpiPackagePath(commandLineArguments);
            _debugForceOsUnsupported = HasCommandLineFlag(commandLineArguments, "--force-os-unsupported");
            _debugForceFrameworkMissing = HasCommandLineFlag(commandLineArguments, "--force-framework-missing");
            _debugForceDesktopRuntimeMissing = HasCommandLineFlag(commandLineArguments, "--force-desktop-runtime-missing")
                || HasCommandLineFlag(commandLineArguments, "--force-runtime-missing");
            _debugForceDiskSpaceInsufficient = HasCommandLineFlag(commandLineArguments, "--force-disk-space-insufficient");
            _debugForceDiskSpaceUnknown = HasCommandLineFlag(commandLineArguments, "--force-disk-space-unknown");
            _debugForceRequirementsReady = HasCommandLineFlag(commandLineArguments, "--force-requirements-ready");
#endif
            string source = SourceLocator.FindInitialSource(commandLineArguments);
            _sourceTextBox.Text = source ?? string.Empty;
            FileLogService.Info(
                "Wizard",
                "Wizard initialized. LogPath=" + FileLogService.LogPath
                + "; DetectedSource=" + (_sourceTextBox.Text.Length == 0
                    ? "<not found>"
                    : _sourceTextBox.Text)
                + "; SourceProvidedByGoodbyeDpiUi=" + _sourceProvidedByGoodbyeDpiUi
                + "; RemoveLegacyApplicationAllowed=" + _removeLegacyApplication);
#if DEBUG
            FileLogService.Info(
                "Wizard",
                "Debug CDPIUI package override="
                + (string.IsNullOrEmpty(_debugCdpiPackagePath)
                    ? "<not set>"
                    : _debugCdpiPackagePath)
                + "; ForceOsUnsupported=" + _debugForceOsUnsupported
                + "; ForceFrameworkMissing=" + _debugForceFrameworkMissing
                + "; ForceDesktopRuntimeMissing=" + _debugForceDesktopRuntimeMissing
                + "; ForceDiskSpaceInsufficient=" + _debugForceDiskSpaceInsufficient
                + "; ForceDiskSpaceUnknown=" + _debugForceDiskSpaceUnknown
                + "; ForceRequirementsReady=" + _debugForceRequirementsReady);
#endif
            ConfigureSourcePageForLaunchMode();
            ApplyLocalization();
            ShowPage(0);
            if (_sourceProvidedByGoodbyeDpiUi)
            {
                Shown += Form1_Shown;
            }
            FormClosing += Form1_FormClosing;
            FormClosed += delegate
            {
                DeleteTemporaryMigrationDirectory();
                _prerequisiteInstaller.Dispose();
                _cdpiInstaller.Dispose();
            };
        }

        private void InitializeLanguageSelector()
        {
            _initializingLanguage = true;
            _languageComboBox.Items.Clear();
            _languageComboBox.Items.Add("Русский");
            _languageComboBox.Items.Add("English");
            _languageComboBox.SelectedIndex = _localization.Language == AppLanguage.Russian ? 0 : 1;
            _initializingLanguage = false;
        }

        private void InitializeReleaseSourceSelector()
        {
            _releaseSourceComboBox.Items.Clear();
            _releaseSourceComboBox.Items.Add("GitHub");
            _releaseSourceComboBox.Items.Add("GitLab");
            _releaseSourceComboBox.SelectedIndex = 0;
        }

        private void LanguageComboBox_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (_initializingLanguage || _languageComboBox.SelectedIndex < 0)
            {
                return;
            }

            _localization.Language = _languageComboBox.SelectedIndex == 0 ? AppLanguage.Russian : AppLanguage.English;
            ApplyLocalization();
            UpdateScanSummary();
            UpdateReview();
            UpdateRequirementsDisplay();
        }

        private void ApplyLocalization()
        {
            Text = _localization.Get("AppTitle");
            _backButton.Text = _localization.Get("Back");
            _cancelButton.Text = _localization.Get("Cancel");
            _sourceBrowseButton.Text = _localization.Get("Browse");
            _welcomeTitleLabel.Text = _localization.Get("WelcomeTitle");
            _welcomeDescriptionLabel.Text = _localization.Get(
                _sourceProvidedByGoodbyeDpiUi ? "WelcomeAutomaticText" : "WelcomeText");
            _sourceLabel.Text = _localization.Get("SourceLabel");
            _sourceHintLabel.Text = _localization.Get("SourceHint");
            _requirementsTitleLabel.Text = _localization.Get("RequirementsTitle");
            _requirementsDescriptionLabel.Text = _localization.Get("RequirementsText");
            _operatingSystemNameLabel.Text = _localization.Get("OperatingSystem");
            _frameworkNameLabel.Text = _localization.Get("DotNetFramework");
            _desktopRuntimeNameLabel.Text = _localization.Get("DesktopRuntime");
            _diskSpaceNameLabel.Text = _localization.Get("DiskSpace");
            _requirementsRecheckButton.Text = _localization.Get("Recheck");
            _selectionTitleLabel.Text = _localization.Get("SelectTitle");
            _selectionDescriptionLabel.Text = _localization.Get("SelectText");
            _presetsCheckBox.Text = _localization.Get("Presets");
            _settingsCheckBox.Text = _localization.Get("Settings");
            _listsCheckBox.Text = _localization.Get("Lists");
            _destinationTitleLabel.Text = _localization.Get("DestinationTitle");
            _destinationDescriptionLabel.Text = _localization.Get("DestinationText");
            _installTitleLabel.Text = _localization.Get("InstallTitle");
            _installDescriptionLabel.Text = _localization.Get("InstallText");
            _releaseSourceLabel.Text = _localization.Get("ReleaseSource");
            _installModeLabel.Text = _localization.Get("InstallMode");
            _portableDestinationLabel.Text = _localization.Get("PortableDestination");
            _portableDestinationBrowseButton.Text = _localization.Get("Browse");
            _removeLegacyCheckBox.Text = _localization.Get("RemoveGoodbyeDpiUi");
            _createRecoveryBackupCheckBox.Text = _localization.Get("CreateRecoveryBackup");
            UpdateInstallationModeDisplay();
            UpdateRequirementsDisplay();
            UpdateNavigation();
            if (_installationResult != null)
            {
                string installDirectory = string.IsNullOrWhiteSpace(_installationResult.InstallationDirectory)
                    ? _localization.Get("UnknownValue")
                    : _installationResult.InstallationDirectory;
                string backupDirectory = string.IsNullOrWhiteSpace(_installationResult.InstallationDirectory)
                    ? _localization.Get("UnknownValue")
                    : Path.Combine(_installationResult.InstallationDirectory, ".old");
                UpdateInstallationResultText(installDirectory, backupDirectory);
            }
        }

        private void ShowPage(int pageIndex)
        {
            _currentPage = WizardControlFactory.ShowPage(_pages, pageIndex, IconGlyph);
            UpdateNavigation();
        }

        private void UpdateNavigation()
        {
            _backButton.Enabled = !_busy
                && ((_currentPage == 1 && !_sourceProvidedByGoodbyeDpiUi)
                    || (_currentPage == 2
                        && (!_sourceProvidedByGoodbyeDpiUi
                            || _requirementsReport == null
                            || !_requirementsReport.IsReady))
                    || _currentPage == 3 ||
                    (_currentPage == 4 && _installationResult == null)
                    || (_currentPage == 5 && _installationResult == null));
            bool requirementsCanContinue = _currentPage != 1
                || (!_restartRequired
                    && _requirementsReport != null
                    && _requirementsReport.CanInstallPrerequisites);
            _nextButton.Enabled = !_busy && requirementsCanContinue;
            if (_currentPage == 5)
            {
                _nextButton.Text = _localization.Get("Finish");
            }
            else if (_currentPage == 4)
            {
                _nextButton.Text = _localization.Get(
                    _installationResult == null ? "Install" : "Retry");
            }
            else if (_currentPage == 1
                && _requirementsReport != null
                && _requirementsReport.HasInstallablePrerequisites)
            {
                _nextButton.Text = _localization.Get("Install");
            }
            else
            {
                _nextButton.Text = _localization.Get("Next");
            }
            _cancelButton.Enabled = true;
            _languageComboBox.Enabled = !_busy;
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            _sourceTextBox.Enabled = !busy;
            _sourceBrowseButton.Enabled = !busy;
            _presetsCheckBox.Enabled = !busy;
            _settingsCheckBox.Enabled = !busy;
            _listsCheckBox.Enabled = !busy;
            _requirementsRecheckButton.Enabled = !busy;
            _releaseSourceComboBox.Enabled = !busy;
            _portableDestinationTextBox.Enabled = !busy;
            _portableDestinationBrowseButton.Enabled = !busy;
            _removeLegacyCheckBox.Enabled = !busy && _removeLegacyApplication;
            UpdateRecoveryBackupOption();
            UseWaitCursor = busy;
            UpdateNavigation();
            if (!busy && _closeWhenIdle)
            {
                _closeWhenIdle = false;
                BeginInvoke(new Action(Close));
            }
        }

        private async void NextButton_Click(object sender, EventArgs e)
        {
            if (_busy)
            {
                return;
            }

            if (_currentPage == 0)
            {
                await ScanSourceAsync();
            }
            else if (_currentPage == 1)
            {
                await ContinueFromRequirementsAsync();
            }
            else if (_currentPage == 2)
            {
                UpdateReview();
                ShowPage(3);
                await CreateArchivesAsync();
            }
            else if (_currentPage == 3)
            {
                await CreateArchivesAsync();
            }
            else if (_currentPage == 4)
            {
                await InstallCdpiuiAsync();
            }
            else
            {
                FinishWizard();
            }
        }

        private void BackButton_Click(object sender, EventArgs e)
        {
            if (_busy)
            {
                return;
            }

            if (_currentPage == 5 && _installationResult == null)
            {
                ShowPage(2);
            }
            else if (_currentPage == 4 && _installationResult == null)
            {
                ShowPage(2);
            }
            else if (_currentPage == 2
                && _requirementsReport != null
                && _requirementsReport.IsReady)
            {
                ShowPage(0);
            }
            else if (_currentPage > 0 && _currentPage < 5)
            {
                ShowPage(_currentPage - 1);
            }
        }

        private void CancelButton_Click(object sender, EventArgs e)
        {
            if (_busy)
            {
                _operationCancellation?.Cancel();
                return;
            }
            Close();
        }

        private void SourceBrowseButton_Click(object sender, EventArgs e)
        {
            using (FolderBrowserDialog dialog = new FolderBrowserDialog())
            {
                dialog.Description = _localization.Get("SourceDialog");
                dialog.SelectedPath = Directory.Exists(_sourceTextBox.Text) ? _sourceTextBox.Text : string.Empty;
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    _sourceTextBox.Text = dialog.SelectedPath;
                }
            }
        }

        private void PortableDestinationBrowseButton_Click(object sender, EventArgs e)
        {
            using (FolderBrowserDialog dialog = new FolderBrowserDialog())
            {
                dialog.Description = _localization.Get("PortableDestinationDialog");
                dialog.ShowNewFolderButton = true;
                string current = _portableDestinationTextBox.Text.Trim();
                if (Directory.Exists(current))
                {
                    dialog.SelectedPath = current;
                }
                else if (!string.IsNullOrWhiteSpace(current))
                {
                    try
                    {
                        DirectoryInfo parent = Directory.GetParent(current);
                        dialog.SelectedPath = parent != null && parent.Exists
                            ? parent.FullName
                            : string.Empty;
                    }
                    catch (ArgumentException)
                    {
                        dialog.SelectedPath = string.Empty;
                    }
                }
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    _portableDestinationTextBox.Text = dialog.SelectedPath;
                }
            }
        }

        private void PrepareInstallationPage()
        {
            _installationResult = null;
            _installationMode = CdpiInstallerService.DetectInstallationMode(_scanResult.SourceRoot);
            if (_installationMode == CdpiInstallationMode.Portable
                && string.IsNullOrWhiteSpace(_portableDestinationTextBox.Text))
            {
                _portableDestinationTextBox.Text = CdpiInstallerService.GetDefaultPortableDestination(
                    _scanResult.SourceRoot);
            }
            _installStatusLabel.ForeColor = System.Drawing.Color.FromArgb(76, 87, 101);
            _installStatusLabel.Text = _localization.Get("ArchivesReadyForInstall");
            _installProgressBar.Visible = false;
            UpdateInstallationModeDisplay();
        }

        private void UpdateInstallationModeDisplay()
        {
            if (_installModeValueLabel == null)
            {
                return;
            }
            bool portable = _installationMode == CdpiInstallationMode.Portable;
            _installModeValueLabel.Text = _localization.Get(portable ? "InstallModePortable" : "InstallModeMsi");
            _portableDestinationLabel.Visible = portable;
            _portableDestinationTextBox.Visible = portable;
            _portableDestinationBrowseButton.Visible = portable;
        }

        private async Task InstallCdpiuiAsync()
        {
            if (_archiveResult == null || _scanResult == null)
            {
                ShowPage(3);
                return;
            }
            _requirementsReport = GetSystemRequirementsReport();
            if (!_requirementsReport.IsReady)
            {
                UpdateRequirementsDisplay();
                ShowPage(1);
                return;
            }
            SetBusy(true);
            _installProgressBar.Visible = true;
            _installProgressBar.Style = ProgressBarStyle.Marquee;
            _installProgressBar.MarqueeAnimationSpeed = 24;
            _installStatusLabel.ForeColor = System.Drawing.Color.FromArgb(76, 87, 101);
            _installStatusLabel.Text = _localization.Get("CdpiInstallPreparing");
            _operationCancellation = new CancellationTokenSource();
            MigrationHandoffSession handoff = null;
            try
            {
                CancellationToken token = _operationCancellation.Token;
                _lastLoggedCdpiStage = null;
                FileLogService.Info(
                    "Migration",
                    "Installation and handoff started. MigrationId="
                    + _archiveResult.MigrationId.ToString("D")
                    + "; Archive=" + _archiveResult.MigrationArchivePath
                    + "; SHA256=" + _archiveResult.MigrationArchiveSha256
                    + "; Mode=" + _installationMode);
                handoff = MigrationHandoffSession.Create(_archiveResult);
                FileLogService.Info(
                    "Migration handoff",
                    "Authenticated status listener created. Pipe=" + handoff.PipeName);
                handoff.Start(
                    new Progress<MigrationHandoffProgress>(UpdateMigrationHandoffProgress),
                    token);

                if (_installationResult == null)
                {
                    CdpiInstallationRequest request = new CdpiInstallationRequest
                    {
                        Source = _releaseSourceComboBox.SelectedIndex == 1
                            ? CdpiReleaseSource.GitLab
                            : CdpiReleaseSource.GitHub,
                        Mode = _installationMode,
                        LegacySourceRoot = _scanResult.SourceRoot,
                        PortableDestination = _portableDestinationTextBox.Text.Trim(),
                        LaunchArguments = handoff.ActivationArgument,
#if DEBUG
                        DebugPackagePath = _debugCdpiPackagePath,
#endif
                    };
                    Progress<CdpiInstallProgress> progress =
                        new Progress<CdpiInstallProgress>(UpdateCdpiInstallProgress);
                    _installationResult = await _cdpiInstaller.InstallAndLaunchAsync(
                        request, progress, token);
                    FileLogService.Info(
                        "CDPIUI installer",
                        "Installation result. Directory="
                        + (_installationResult.InstallationDirectory ?? "<unknown>")
                        + "; Executable=" + (_installationResult.ExecutablePath ?? "<unknown>")
                        + "; RestartRequired=" + _installationResult.RestartRequired
                        + "; LaunchObserved=" + _installationResult.LaunchObserved
                        + "; LaunchError="
                        + (_installationResult.LaunchError ?? "<none>"));
                }
                else
                {
                    FileLogService.Info(
                        "Migration handoff",
                        "Retry requested; activating the installed CDPIUI again.");
                    await CdpiInstallerService.ActivateAsync(
                        _installationResult,
                        handoff.ActivationArgument);
                    _installationResult.LaunchObserved = true;
                    _installationResult.LaunchError = null;
                }

                if (_installationResult.RestartRequired)
                {
                    FileLogService.Warning(
                        "Migration",
                        "Migration was deferred because Windows Installer requires a restart.");
                    ShowInstallationResult();
                    return;
                }

                if (!_installationResult.LaunchObserved)
                {
                    await CdpiInstallerService.ActivateAsync(
                        _installationResult,
                        handoff.ActivationArgument);
                    _installationResult.LaunchObserved = true;
                    _installationResult.LaunchError = null;
                }
                FileLogService.Info(
                    "Migration",
                    "CDPIUI was launched with the migration activation argument. "
                    + "The Welcome wizard now owns migration progress. MigrationId="
                    + _archiveResult.MigrationId.ToString("D"));

                _migrationTransferWarning = null;
                try
                {
                    _migrationArchiveTransferred = await handoff.WaitForArchiveTransferAsync(
                        () => CdpiInstallerService.ActivateAsync(
                            _installationResult,
                            handoff.ActivationArgument),
                        token);
                    DeleteTemporaryMigrationDirectory();
                    if (_migrationArchiveTransferred)
                    {
                        FileLogService.Info(
                            "Migration archive",
                            "Temporary package was removed after CDPIUI staged it.");
                    }
                    else
                    {
                        FileLogService.Warning(
                            "Migration archive",
                            "Temporary package was removed after CDPIUI rejected the transfer.");
                        _migrationTransferWarning = _localization.Get("MigrationDataNotTransferred");
                    }
                }
                catch (Exception exception)
                {
                    _migrationTransferWarning = _localization.Format(
                        "MigrationDataTransferWarning",
                        exception.Message);
                    FileLogService.Warning(
                        "Migration handoff",
                        "CDPIUI was launched, but archive staging was not confirmed. "
                        + exception.Message);
                }
                ShowInstallationResult();
            }
            catch (OperationCanceledException)
            {
                FileLogService.Warning("Migration", "Installation or migration was canceled.");
                _installStatusLabel.Text = _localization.Get("OperationCancelled");
            }
            catch (Exception exception)
            {
                FileLogService.Error("Migration", "Installation or migration failed.", exception);
                _installStatusLabel.ForeColor = System.Drawing.Color.FromArgb(190, 54, 45);
                _installStatusLabel.Text = _localization.Format(
                    _installationResult == null ? "CdpiInstallFailed" : "MigrationHandoffFailed",
                    exception.Message);
            }
            finally
            {
                handoff?.Dispose();
                _operationCancellation.Dispose();
                _operationCancellation = null;
                _installProgressBar.Visible = false;
                SetBusy(false);
            }
        }

        private void UpdateCdpiInstallProgress(CdpiInstallProgress progress)
        {
            if (progress == null)
            {
                return;
            }
            if (!string.Equals(_lastLoggedCdpiStage, progress.Stage, StringComparison.Ordinal))
            {
                _lastLoggedCdpiStage = progress.Stage;
                FileLogService.Info(
                    "CDPIUI installer",
                    "Stage=" + progress.Stage
                    + "; Detail=" + (progress.Details ?? "<none>"));
            }
            string text = _localization.Get("CdpiStage_" + progress.Stage);
            if ((progress.Stage == "download" || progress.Stage == "extract")
                && progress.TotalBytes.HasValue
                && progress.TotalBytes.Value > 0)
            {
                int percent = (int)Math.Min(100, progress.BytesReceived * 100 / progress.TotalBytes.Value);
                _installProgressBar.Style = ProgressBarStyle.Blocks;
                _installProgressBar.Value = percent;
                text += " " + FormatBytes(progress.BytesReceived)
                    + " / " + FormatBytes(progress.TotalBytes.Value);
            }
            else
            {
                _installProgressBar.Style = ProgressBarStyle.Marquee;
                _installProgressBar.MarqueeAnimationSpeed = 24;
            }
            _installStatusLabel.Text = text;
        }

        private void UpdateMigrationHandoffProgress(MigrationHandoffProgress progress)
        {
            if (progress == null)
            {
                return;
            }
            FileLogService.Info(
                "Migration handoff",
                "State=" + progress.State
                + "; Progress=" + progress.Progress.ToString("0.##", CultureInfo.InvariantCulture)
                + "; ErrorCode=" + (progress.ErrorCode ?? "<none>")
                + "; Message=" + (progress.Message ?? "<none>"));
        }

        private void ShowInstallationResult()
        {
            ShowPage(5);
            _removeLegacyCheckBox.Visible = !_installationResult.RestartRequired;
            _removeLegacyCheckBox.Checked = _removeLegacyApplication;
            _removeLegacyCheckBox.Enabled = _removeLegacyApplication;
            _createRecoveryBackupCheckBox.Checked = false;
            _createRecoveryBackupCheckBox.Visible = !_installationResult.RestartRequired
                && _removeLegacyApplication
                && _removeLegacyCheckBox.Checked;
            _createRecoveryBackupCheckBox.Enabled = _createRecoveryBackupCheckBox.Visible;
            _resultTitleLabel.Text = _localization.Get("CdpiInstalledTitle");
            _progressStatusLabel.Text = _installationResult.RestartRequired
                ? _localization.Get("RestartRequiredShort")
                : _localization.Get("CdpiLaunchCompleted");
            _progressBar.Style = ProgressBarStyle.Blocks;
            _progressBar.Value = 100;
            string installDirectory = string.IsNullOrWhiteSpace(_installationResult.InstallationDirectory)
                ? _localization.Get("UnknownValue")
                : _installationResult.InstallationDirectory;
            string backupDirectory = string.IsNullOrWhiteSpace(_installationResult.InstallationDirectory)
                ? _localization.Get("UnknownValue")
                : Path.Combine(_installationResult.InstallationDirectory, ".old");
            UpdateInstallationResultText(installDirectory, backupDirectory);
        }

        private void RemoveLegacyCheckBox_CheckedChanged(object sender, EventArgs e)
        {
            UpdateRecoveryBackupOption();
            if (_installationResult != null && !_installationResult.RestartRequired)
            {
                string installDirectory = string.IsNullOrWhiteSpace(_installationResult.InstallationDirectory)
                    ? _localization.Get("UnknownValue")
                    : _installationResult.InstallationDirectory;
                string backupDirectory = string.IsNullOrWhiteSpace(_installationResult.InstallationDirectory)
                    ? _localization.Get("UnknownValue")
                    : Path.Combine(_installationResult.InstallationDirectory, ".old");
                UpdateInstallationResultText(installDirectory, backupDirectory);
            }
        }

        private void UpdateRecoveryBackupOption()
        {
            if (_createRecoveryBackupCheckBox == null || _removeLegacyCheckBox == null)
            {
                return;
            }

            bool available = _installationResult != null
                && !_installationResult.RestartRequired
                && _removeLegacyApplication
                && _removeLegacyCheckBox.Checked;
            _createRecoveryBackupCheckBox.Visible = available;
            _createRecoveryBackupCheckBox.Enabled = available && !_busy;
            if (!available)
            {
                _createRecoveryBackupCheckBox.Checked = false;
            }
        }

        private void UpdateInstallationResultText(string installDirectory, string backupDirectory)
        {
            if (_installationResult == null || _resultTextBox == null)
            {
                return;
            }

            bool createBackup = _createRecoveryBackupCheckBox != null
                && _createRecoveryBackupCheckBox.Checked;
            string backupValue = createBackup
                ? backupDirectory
                : _localization.Get("BackupNotRequested");
            _resultDescriptionLabel.Text = _installationResult.RestartRequired
                ? _localization.Get("CdpiRestartText")
                : _localization.Get(createBackup
                    ? "CdpiInstalledTextWithBackup"
                    : "CdpiInstalledTextNoBackup");
            _resultTextBox.Text = _localization.Get("CdpiVersion") + ": " + _installationResult.Version
                + Environment.NewLine + _localization.Get("ReleaseSource") + ": " + _installationResult.Source
                + Environment.NewLine + _localization.Get("InstallMode") + ": "
                + _localization.Get(_installationResult.Mode == CdpiInstallationMode.Msi
                    ? "InstallModeMsi" : "InstallModePortable")
                + Environment.NewLine + _localization.Get("InstallDirectory") + ": " + installDirectory
                + Environment.NewLine + _localization.Get("MigrationId") + ": "
                + _archiveResult.MigrationId.ToString("D")
                + Environment.NewLine + Environment.NewLine
                + _localization.Get("BackupDirectory") + ": " + backupValue
                + (string.IsNullOrWhiteSpace(_migrationTransferWarning)
                    ? string.Empty
                    : Environment.NewLine + Environment.NewLine + _migrationTransferWarning);
        }

        private void FinishWizard()
        {
            if (_installationResult == null || _installationResult.RestartRequired)
            {
                Close();
                return;
            }

            bool removeLegacyApplication =
                _removeLegacyApplication && _removeLegacyCheckBox.Checked;
            bool createRecoveryBackup = removeLegacyApplication
                && _createRecoveryBackupCheckBox.Checked;
            SetBusy(true);
            _progressStatusLabel.Text = _localization.Get(createRecoveryBackup
                ? "FinalizationPreparing"
                : "FinalizationPreparingNoBackup");
            _progressBar.Style = ProgressBarStyle.Marquee;
            _progressBar.MarqueeAnimationSpeed = 24;
            try
            {
                LegacyRemovalService.ScheduleBackupAndOptionalRemoval(
                    _scanResult.SourceRoot,
                    _installationResult.InstallationDirectory,
                    removeLegacyApplication,
                    createRecoveryBackup);
                FileLogService.Info(
                    "Finalization",
                    "Finalization scheduled after helper exit. RemoveLegacyApplication="
                    + removeLegacyApplication
                    + "; CreateRecoveryBackup=" + createRecoveryBackup);
                SetBusy(false);
                Close();
            }
            catch (Exception exception)
            {
                FileLogService.Error(
                    "Finalization",
                    "The .old backup and optional GoodbyeDPI-UI removal could not be scheduled.",
                    exception);
                _progressStatusLabel.Text = _localization.Format(
                    createRecoveryBackup ? "FinalizationFailed" : "FinalizationFailedNoBackup",
                    exception.Message);
                _progressBar.Style = ProgressBarStyle.Blocks;
                _progressBar.Value = 0;
                SetBusy(false);
            }
        }

        private void RequirementsRecheckButton_Click(object sender, EventArgs e)
        {
            if (_busy)
            {
                return;
            }
            _restartRequired = false;
            CheckSystemRequirements();
            if (_requirementsReport != null && _requirementsReport.IsReady)
            {
                ShowPage(2);
            }
        }

        private void CheckSystemRequirements()
        {
            try
            {
                _requirementsReport = GetSystemRequirementsReport();
                FileLogService.Info(
                    "Requirements",
                    "Check completed. OS=" + _requirementsReport.OperatingSystem.State
                    + " (" + (_requirementsReport.OperatingSystem.DetectedVersion ?? "<unknown>") + ")"
                    + "; .NET Framework=" + _requirementsReport.DotNetFramework.State
                    + " (" + (_requirementsReport.DotNetFramework.DetectedVersion ?? "<unknown>") + ")"
                    + "; .NET Desktop Runtime=" + _requirementsReport.DotNetDesktopRuntime.State
                    + " (" + (_requirementsReport.DotNetDesktopRuntime.DetectedVersion ?? "<unknown>") + ")"
                    + "; DiskSpace=" + _requirementsReport.DiskSpace.State
                    + " (" + (_requirementsReport.DiskSpace.DetectedVersion ?? "<unknown>") + ")"
                    + "; RID=" + (_requirementsReport.RuntimeIdentifier ?? "<unknown>"));
                UpdateRequirementsDisplay();
            }
            catch (Exception exception)
            {
                FileLogService.Error("Requirements", "System requirements check failed.", exception);
                _requirementsReport = null;
                _requirementsMessageLabel.ForeColor = System.Drawing.Color.FromArgb(190, 54, 45);
                _requirementsMessageLabel.Text = _localization.Format("RequirementsCheckFailed", exception.Message);
            }
            UpdateNavigation();
        }

        private SystemRequirementsReport GetSystemRequirementsReport()
        {
            SystemRequirementsReport report = _requirementsService.Check();
#if DEBUG
            if (_debugForceOsUnsupported)
            {
                report.OperatingSystem.State = RequirementState.Unsupported;
                report.OperatingSystem.DetectedVersion = "DEBUG";
            }
            if (_debugForceFrameworkMissing)
            {
                report.DotNetFramework.State = RequirementState.Missing;
                report.DotNetFramework.DetectedVersion = null;
            }
            if (_debugForceDesktopRuntimeMissing)
            {
                report.DotNetDesktopRuntime.State = RequirementState.Missing;
                report.DotNetDesktopRuntime.DetectedVersion = null;
            }
            if (_debugForceDiskSpaceInsufficient)
            {
                report.DiskSpace.State = RequirementState.Insufficient;
                report.DiskSpace.DetectedVersion = "0 GB (DEBUG)";
            }
            if (_debugForceDiskSpaceUnknown)
            {
                report.DiskSpace.State = RequirementState.Unknown;
                report.DiskSpace.DetectedVersion = null;
            }
            if (_debugForceRequirementsReady)
            {
                report.OperatingSystem.State = RequirementState.Ready;
                report.DotNetFramework.State = RequirementState.Ready;
                report.DotNetDesktopRuntime.State = RequirementState.Ready;
                report.DiskSpace.State = RequirementState.Ready;
            }
#endif
            return report;
        }

        private async Task ContinueFromRequirementsAsync()
        {
            if (_requirementsReport == null)
            {
                CheckSystemRequirements();
            }
            if (_requirementsReport == null || !_requirementsReport.CanInstallPrerequisites)
            {
                return;
            }
            if (_requirementsReport.IsReady)
            {
                ShowPage(2);
                return;
            }

            await InstallPrerequisitesAsync();
        }

        private async Task InstallPrerequisitesAsync()
        {
            SetBusy(true);
            _requirementsProgressBar.Visible = true;
            _requirementsProgressBar.Style = ProgressBarStyle.Marquee;
            _requirementsProgressBar.MarqueeAnimationSpeed = 24;
            _requirementsMessageLabel.ForeColor = System.Drawing.Color.FromArgb(76, 87, 101);
            _requirementsMessageLabel.Text = _localization.Get("PrerequisitePreparing");
            _operationCancellation = new CancellationTokenSource();
            try
            {
                _lastLoggedPrerequisiteStage = null;
                Progress<PrerequisiteProgress> progress = new Progress<PrerequisiteProgress>(UpdatePrerequisiteProgress);
                if (_requirementsReport.DotNetFramework.State == RequirementState.Missing)
                {
                    PrerequisiteInstallationResult frameworkResult = await _prerequisiteInstaller
                        .InstallDotNetFramework472Async(
                            progress,
                            _operationCancellation.Token);
                    LogPrerequisiteResult(".NET Framework", frameworkResult);
                    _restartRequired = frameworkResult.RestartRequired;
                }

                _requirementsReport = GetSystemRequirementsReport();
                if (!_restartRequired
                    && _requirementsReport.DotNetDesktopRuntime.State == RequirementState.Missing)
                {
                    PrerequisiteInstallationResult runtimeResult = await _prerequisiteInstaller
                        .InstallDotNet8DesktopRuntimeAsync(
                            _requirementsReport.RuntimeIdentifier,
                            progress,
                            _operationCancellation.Token);
                    LogPrerequisiteResult(".NET Desktop Runtime", runtimeResult);
                    _restartRequired = runtimeResult.RestartRequired;
                }

                _requirementsReport = GetSystemRequirementsReport();
                UpdateRequirementsDisplay();
                if (_restartRequired)
                {
                    _requirementsMessageLabel.ForeColor = System.Drawing.Color.FromArgb(164, 104, 20);
                    _requirementsMessageLabel.Text = _localization.Get("RestartRequired");
                }
                else if (_requirementsReport.IsReady)
                {
                    ShowPage(2);
                }
            }
            catch (OperationCanceledException)
            {
                FileLogService.Warning("Prerequisites", "Prerequisite installation was canceled.");
                _requirementsMessageLabel.Text = _localization.Get("OperationCancelled");
            }
            catch (Exception exception)
            {
                FileLogService.Error("Prerequisites", "Prerequisite installation failed.", exception);
                _requirementsMessageLabel.ForeColor = System.Drawing.Color.FromArgb(190, 54, 45);
                _requirementsMessageLabel.Text = _localization.Format("PrerequisiteFailed", exception.Message);
            }
            finally
            {
                _operationCancellation.Dispose();
                _operationCancellation = null;
                _requirementsProgressBar.Visible = false;
                SetBusy(false);
            }
        }

        private static void LogPrerequisiteResult(
            string product,
            PrerequisiteInstallationResult result)
        {
            FileLogService.Info(
                "Prerequisites",
                product + " installer finished. Success=" + result.Success
                + "; Version=" + (result.InstalledVersion ?? "<unknown>")
                + "; ExitCode=" + result.ExitCode.ToString(CultureInfo.InvariantCulture)
                + "; RestartRequired=" + result.RestartRequired);
        }

        private void UpdatePrerequisiteProgress(PrerequisiteProgress progress)
        {
            if (progress == null)
            {
                return;
            }
            if (!string.Equals(_lastLoggedPrerequisiteStage, progress.Stage, StringComparison.Ordinal))
            {
                _lastLoggedPrerequisiteStage = progress.Stage;
                FileLogService.Info(
                    "Prerequisites",
                    "Stage=" + progress.Stage
                    + "; Detail=" + (progress.Details ?? "<none>"));
            }
            string text = _localization.Get("PrerequisiteStage_" + progress.Stage);
            if ((progress.Stage == "download" || progress.Stage == "framework-download")
                && progress.TotalBytes.HasValue
                && progress.TotalBytes.Value > 0)
            {
                int percent = (int)Math.Min(100, progress.BytesReceived * 100 / progress.TotalBytes.Value);
                _requirementsProgressBar.Style = ProgressBarStyle.Blocks;
                _requirementsProgressBar.Value = percent;
                text += " " + FormatBytes(progress.BytesReceived) + " / " + FormatBytes(progress.TotalBytes.Value);
            }
            else
            {
                _requirementsProgressBar.Style = ProgressBarStyle.Marquee;
                _requirementsProgressBar.MarqueeAnimationSpeed = 24;
            }
            _requirementsMessageLabel.Text = text;
        }

        private async Task ScanSourceAsync()
        {
            string source = _sourceTextBox.Text.Trim();
            if (!GoodbyeDpiScanner.LooksLikeSource(source))
            {
                _sourceStatusLabel.Text = _localization.Get("SourceRequired");
                return;
            }

            SetBusy(true);
            _sourceStatusLabel.ForeColor = System.Drawing.Color.FromArgb(76, 87, 101);
            _sourceStatusLabel.Text = _localization.Get("Scanning");
            _operationCancellation = new CancellationTokenSource();
            try
            {
                CancellationToken token = _operationCancellation.Token;
                _scanResult = await Task.Run(() => _scanner.Scan(source, token), token);
                FileLogService.Info(
                    "Source scan",
                    "Scan completed. Source=" + _scanResult.SourceRoot
                    + "; Items=" + _scanResult.Items.Count
                    + "; Diagnostics=" + _scanResult.Diagnostics.Count
                    + "; HasErrors=" + _scanResult.HasErrors);
                if (_scanResult.HasErrors)
                {
                    string details = string.Join(Environment.NewLine, _scanResult.Diagnostics
                        .Where(item => item.Severity == DiagnosticSeverity.Error)
                        .Select(item => item.Code + ": " + item.Message));
                    _sourceStatusLabel.ForeColor = System.Drawing.Color.FromArgb(190, 54, 45);
                    _sourceStatusLabel.Text = _localization.Get("ScanFailed") + Environment.NewLine + details;
                    return;
                }

                _sourceTextBox.Text = _scanResult.SourceRoot;
                UpdateScanSummary();
                CheckSystemRequirements();
                ShowPage(_requirementsReport != null && _requirementsReport.IsReady ? 2 : 1);
            }
            catch (OperationCanceledException)
            {
                FileLogService.Warning("Source scan", "Source scan was canceled.");
                _sourceStatusLabel.Text = _localization.Get("OperationCancelled");
            }
            catch (Exception exception)
            {
                FileLogService.Error("Source scan", "Source scan failed.", exception);
                _sourceStatusLabel.ForeColor = System.Drawing.Color.FromArgb(190, 54, 45);
                _sourceStatusLabel.Text = _localization.Format("UnexpectedError", exception.Message);
            }
            finally
            {
                _operationCancellation.Dispose();
                _operationCancellation = null;
                SetBusy(false);
            }
        }

        private void UpdateRequirementsDisplay()
        {
            if (_requirementsTitleLabel == null)
            {
                return;
            }
            if (_requirementsReport == null)
            {
                SetRequirementLabels(null, _operatingSystemStatusLabel, _operatingSystemDetailsLabel);
                SetRequirementLabels(null, _frameworkStatusLabel, _frameworkDetailsLabel);
                SetRequirementLabels(null, _desktopRuntimeStatusLabel, _desktopRuntimeDetailsLabel);
                SetRequirementLabels(null, _diskSpaceStatusLabel, _diskSpaceDetailsLabel);
                ConfigureRequirementsPage();
                return;
            }

            SetRequirementLabels(
                _requirementsReport.OperatingSystem, _operatingSystemStatusLabel, _operatingSystemDetailsLabel);
            SetRequirementLabels(
                _requirementsReport.DotNetFramework, _frameworkStatusLabel, _frameworkDetailsLabel);
            SetRequirementLabels(
                _requirementsReport.DotNetDesktopRuntime, _desktopRuntimeStatusLabel, _desktopRuntimeDetailsLabel);
            SetRequirementLabels(
                _requirementsReport.DiskSpace, _diskSpaceStatusLabel, _diskSpaceDetailsLabel);
            ConfigureRequirementsPage();

            if (_restartRequired)
            {
                _requirementsMessageLabel.ForeColor = System.Drawing.Color.FromArgb(164, 104, 20);
                _requirementsMessageLabel.Text = _localization.Get("RestartRequired");
            }
            else if (_requirementsReport.IsReady)
            {
                _requirementsMessageLabel.ForeColor = System.Drawing.Color.FromArgb(38, 125, 73);
                _requirementsMessageLabel.Text = _localization.Get("RequirementsReady");
            }
            else if (_requirementsReport.HasInstallablePrerequisites)
            {
                _requirementsMessageLabel.ForeColor = System.Drawing.Color.FromArgb(164, 104, 20);
                _requirementsMessageLabel.Text = _localization.Get("PrerequisitesRequired");
            }
            else
            {
                _requirementsMessageLabel.ForeColor = System.Drawing.Color.FromArgb(190, 54, 45);
                _requirementsMessageLabel.Text = _localization.Get("RequirementsBlocked");
            }
        }

        private void ConfigureRequirementsPage()
        {
            bool installableOnly = _requirementsReport != null
                && _requirementsReport.HasInstallablePrerequisites;
            _requirementsTitleLabel.Text = _localization.Get(
                installableOnly ? "RequirementsPlatformsTitle" : "RequirementsTitle");
            _requirementsDescriptionLabel.Text = _localization.Get(
                installableOnly ? "RequirementsPlatformsText" : "RequirementsText");

            Panel[] rows =
            {
                _operatingSystemRow,
                _frameworkRow,
                _desktopRuntimeRow,
                _diskSpaceRow
            };
            RequirementCheck[] checks = _requirementsReport == null
                ? new RequirementCheck[rows.Length]
                : new[]
                {
                    _requirementsReport.OperatingSystem,
                    _requirementsReport.DotNetFramework,
                    _requirementsReport.DotNetDesktopRuntime,
                    _requirementsReport.DiskSpace
                };
            int top = 112;
            for (int index = 0; index < rows.Length; index++)
            {
                bool visible = _requirementsReport == null
                    || checks[index] == null
                    || checks[index].State != RequirementState.Ready;
                rows[index].Visible = visible;
                if (visible)
                {
                    rows[index].Top = top;
                    top += rows[index].Height + 4;
                }
            }

            _requirementsRecheckButton.Visible = !installableOnly;
            _requirementsMessageLabel.Left = installableOnly
                ? DefaultPagePadding
                : DefaultPagePadding + 150 + DefaultElementMargin;
            _requirementsMessageLabel.Width = installableOnly
                ? PageWorkWidth
                : PageWorkWidth - 150 - DefaultElementMargin;
        }

        private void SetRequirementLabels(RequirementCheck check, Label statusLabel, Label detailsLabel)
        {
            RequirementState state = check == null ? RequirementState.Unknown : check.State;
            string statusKey;
            System.Drawing.Color color;
            switch (state)
            {
                case RequirementState.Ready:
                    statusKey = "RequirementReady";
                    color = System.Drawing.Color.FromArgb(38, 125, 73);
                    break;
                case RequirementState.Missing:
                    statusKey = "RequirementMissing";
                    color = System.Drawing.Color.FromArgb(164, 104, 20);
                    break;
                case RequirementState.Insufficient:
                    statusKey = "RequirementInsufficient";
                    color = System.Drawing.Color.FromArgb(190, 54, 45);
                    break;
                case RequirementState.Unsupported:
                    statusKey = "RequirementUnsupported";
                    color = System.Drawing.Color.FromArgb(190, 54, 45);
                    break;
                default:
                    statusKey = "RequirementUnknown";
                    color = System.Drawing.Color.FromArgb(76, 87, 101);
                    break;
            }

            statusLabel.ForeColor = color;
            statusLabel.Text = _localization.Get(statusKey);
            if (check == null)
            {
                detailsLabel.Text = string.Empty;
            }
            else if (string.IsNullOrWhiteSpace(check.DetectedVersion))
            {
                detailsLabel.Text = _localization.Format("RequiredVersion", check.RequiredVersion);
            }
            else
            {
                detailsLabel.Text = _localization.Format(
                    "DetectedVersion", check.DetectedVersion, check.RequiredVersion);
            }
        }

        private void UpdateScanSummary()
        {
            if (_scanResult == null)
            {
                return;
            }

            int presets = _scanResult.OfKind(MigrationItemKind.Preset).Count();
            int settings = _scanResult.OfKind(MigrationItemKind.ApplicationSetting).Count();
            int lists = _scanResult.OfKind(MigrationItemKind.SiteList).Count();
            int binaries = _scanResult.OfKind(MigrationItemKind.BinaryResource).Count();
            long totalSize = _scanResult.Items.Sum(item => item.Size);
            _scanSummaryLabel.Text = _localization.Format("FoundSummary", presets, settings, lists, binaries, FormatBytes(totalSize));

            int warningCount = _scanResult.Diagnostics.Count(item => item.Severity == DiagnosticSeverity.Warning);
            _warningsLabel.Text = warningCount == 0
                ? _localization.Get("NoWarnings")
                : _localization.Format("Warnings", warningCount);
            _diagnosticsListBox.Items.Clear();
            foreach (MigrationDiagnostic diagnostic in _scanResult.Diagnostics.Where(item => item.Severity != DiagnosticSeverity.Information).Take(100))
            {
                _diagnosticsListBox.Items.Add(diagnostic.Code + ": " + diagnostic.RelatedPath);
            }
            _diagnosticsListBox.Visible = _diagnosticsListBox.Items.Count > 0;

        }

        private void SelectionCheckBox_CheckedChanged(object sender, EventArgs e)
        {
            UpdateReview();
        }

        private MigrationSelection CreateSelection()
        {
            return new MigrationSelection
            {
                IncludePresets = _presetsCheckBox.Checked,
                IncludeApplicationSettings = _settingsCheckBox.Checked,
                IncludeSiteLists = _listsCheckBox.Checked,
                CreateRecoveryBackup = false
            };
        }

        private void UpdateReview()
        {
            if (_scanResult == null || _reviewLabel == null)
            {
                return;
            }

            MigrationSelection selection = CreateSelection();
            var selectedItems = selection.SelectItems(_scanResult, false).ToList();
            if (selectedItems.Count == 0)
            {
                _reviewLabel.Text = _localization.Get("NoDataSelectedSummary");
                return;
            }
            int presetCount = selectedItems.Count(item => item.Kind == MigrationItemKind.Preset);
            int resourceCount = selectedItems.Count(item => item.Kind == MigrationItemKind.SiteList || item.Kind == MigrationItemKind.BinaryResource);
            long selectedSize = selectedItems.Sum(item => item.Size);
            if (_localization.Language == AppLanguage.Russian)
            {
                _reviewLabel.Text = "В пакет миграции будет добавлено:" + Environment.NewLine
                    + "• пресетов: " + presetCount.ToString(CultureInfo.CurrentCulture) + Environment.NewLine
                    + "• списков и ресурсов: " + resourceCount.ToString(CultureInfo.CurrentCulture) + Environment.NewLine
                    + "• общий размер: " + FormatBytes(selectedSize) + Environment.NewLine
                    + "Набор пресетов: «Перенесенные из GoodbyeDPI-UI».";
            }
            else
            {
                _reviewLabel.Text = "The migration package will contain:" + Environment.NewLine
                    + "• presets: " + presetCount.ToString(CultureInfo.CurrentCulture) + Environment.NewLine
                    + "• lists and resources: " + resourceCount.ToString(CultureInfo.CurrentCulture) + Environment.NewLine
                    + "• total size: " + FormatBytes(selectedSize) + Environment.NewLine
                    + "Preset collection: “Migrated from GoodbyeDPI-UI”.";
            }
        }

        private async Task CreateArchivesAsync()
        {
            if (_scanResult == null)
            {
                ShowPage(0);
                return;
            }

            _requirementsReport = GetSystemRequirementsReport();
            if (!_requirementsReport.IsReady)
            {
                UpdateRequirementsDisplay();
                ShowPage(1);
                return;
            }

            DeleteTemporaryMigrationDirectory();
            string destination = CreateTemporaryMigrationDirectory();
            _archiveResult = null;
            _installationResult = null;
            _migrationArchiveTransferred = false;
            _migrationTransferWarning = null;
            _destinationDescriptionLabel.Text = _localization.Get("CreatingArchive");
            SetBusy(true);
            _operationCancellation = new CancellationTokenSource();

            try
            {
                CancellationToken token = _operationCancellation.Token;
                Progress<string> progress = new Progress<string>(path =>
                    _destinationDescriptionLabel.Text = _localization.Get("CreatingArchive"));
                MigrationSelection selection = CreateSelection();
                Task minimumDisplayDelay = Task.Delay(TimeSpan.FromSeconds(1), token);
                _archiveResult = await Task.Run(
                    () => _archiveService.CreateArchives(_scanResult, selection, destination, progress, token),
                    token);
                await minimumDisplayDelay;
                FileLogService.Info(
                    "Migration archive",
                    "Archive created. MigrationId=" + _archiveResult.MigrationId.ToString("D")
                    + "; Path=" + _archiveResult.MigrationArchivePath
                    + "; SHA256=" + _archiveResult.MigrationArchiveSha256
                    + "; Files=" + _archiveResult.CreatedFiles.Count);

                PrepareInstallationPage();
                ShowPage(4);
            }
            catch (OperationCanceledException)
            {
                FileLogService.Warning("Migration archive", "Archive creation was canceled.");
                _archiveResult = null;
                _destinationTitleLabel.Text = _localization.Get("FailedTitle");
                _destinationDescriptionLabel.Text = _localization.Get("OperationCancelled");
                DeleteTemporaryMigrationDirectory();
            }
            catch (Exception exception)
            {
                FileLogService.Error("Migration archive", "Archive creation failed.", exception);
                _archiveResult = null;
                _destinationTitleLabel.Text = _localization.Get("FailedTitle");
                _destinationDescriptionLabel.Text = _localization.Format("UnexpectedError", exception.Message);
                DeleteTemporaryMigrationDirectory();
            }
            finally
            {
                _operationCancellation.Dispose();
                _operationCancellation = null;
                SetBusy(false);
            }
        }

        private string CreateTemporaryMigrationDirectory()
        {
            string root = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "GDPIUI-Updater",
                "Migration");
            _temporaryMigrationDirectory = Path.Combine(root, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_temporaryMigrationDirectory);
            return _temporaryMigrationDirectory;
        }

        private void DeleteTemporaryMigrationDirectory()
        {
            string directory = _temporaryMigrationDirectory;
            if (string.IsNullOrWhiteSpace(directory))
            {
                return;
            }

            try
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, true);
                }
                _temporaryMigrationDirectory = null;
            }
            catch (Exception exception)
            {
                FileLogService.Warning(
                    "Migration archive",
                    "Temporary migration directory could not be removed. Path="
                    + directory + "; Error=" + exception.Message);
            }
        }

        private static string FormatBytes(long bytes)
        {
            string[] units = { "B", "KB", "MB", "GB" };
            double value = Math.Max(0, bytes);
            int unit = 0;
            while (value >= 1024 && unit < units.Length - 1)
            {
                value /= 1024;
                unit++;
            }
            return value.ToString(unit == 0 ? "0" : "0.##", CultureInfo.CurrentCulture) + " " + units[unit];
        }

#if DEBUG
        private static string ReadDebugCdpiPackagePath(string[] arguments)
        {
            if (arguments == null)
            {
                return null;
            }
            for (int index = 0; index < arguments.Length; index++)
            {
                string argument = arguments[index];
                if (string.Equals(
                    argument, "--cdpiuipath", StringComparison.OrdinalIgnoreCase))
                {
                    return index + 1 < arguments.Length ? arguments[index + 1] : null;
                }
                const string prefix = "--cdpiuipath=";
                if (argument != null &&
                    argument.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    return argument.Substring(prefix.Length);
                }
            }
            return null;
        }
#endif

        private static bool HasCommandLineFlag(string[] arguments, string flag)
        {
            return arguments != null && arguments.Any(argument =>
                string.Equals(argument, flag, StringComparison.OrdinalIgnoreCase));
        }

        private void ConfigureSourcePageForLaunchMode()
        {
            if (!_sourceProvidedByGoodbyeDpiUi)
            {
                return;
            }

            _sourceLabel.Visible = false;
            _sourceTextBox.Visible = false;
            _sourceBrowseButton.Visible = false;
            _sourceHintLabel.Visible = false;
            _sourceStatusLabel.Top = 165;
            _sourceStatusLabel.Height = 120;
        }

        private async void Form1_Shown(object sender, EventArgs e)
        {
            Shown -= Form1_Shown;
            await ScanSourceAsync();
        }

        private void Form1_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (!_busy)
            {
                return;
            }

            e.Cancel = true;
            DialogResult answer = MessageBox.Show(
                this,
                _localization.Get("ConfirmClose"),
                _localization.Get("AppTitle"),
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning);
            if (answer == DialogResult.Yes)
            {
                _closeWhenIdle = true;
                _operationCancellation?.Cancel();
            }
        }
    }
}
