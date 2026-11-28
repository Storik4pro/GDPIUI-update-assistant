using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using GDPIUI.WizardShared;
using RollbackHelperFromCDPIUI.Models;
using RollbackHelperFromCDPIUI.Services;

namespace RollbackHelperFromCDPIUI
{
    internal sealed class RollbackForm : Form
    {
        private const int DefaultContentPadding = WizardControlFactory.ContentPadding;
        private const int DefaultPagePadding = WizardControlFactory.PagePadding;
        private const int DefaultElementMargin = WizardControlFactory.ElementMargin;
        private static readonly Size DefaultSmallButtonSize = WizardControlFactory.SmallButtonSize;

        private readonly LocalizationService localization = new LocalizationService();
        private readonly GitHubReleaseService releaseService = new GitHubReleaseService();
        private readonly RollbackService rollbackService;
        private readonly string[] arguments;
        private Panel contentPanel;
        private Panel footerPanel;
        private Panel[] pages;
        private Label languageGlyphIcon;
        private ComboBox languageComboBox;
        private Button backButton;
        private Button nextButton;
        private Button cancelButton;
        private Label welcomeTitleLabel;
        private Label welcomeSubtitleLabel;
        private Label welcomeDescriptionLabel;
        private Label restoreModeLabel;
        private RadioButton msiModeRadioButton;
        private RadioButton portableModeRadioButton;
        private Label backupLabel;
        private Label destinationLabel;
        private Button backupBrowseButton;
        private Button destinationBrowseButton;
        private TextBox backupTextBox;
        private TextBox destinationTextBox;
        private Label welcomeStatusLabel;
        private Label readyTitleLabel;
        private Label readySubtitleLabel;
        private Label readyWarningLabel;
        private TextBox readySummaryTextBox;
        private Label progressTitleLabel;
        private Label progressSubtitleLabel;
        private Label progressLogLabel;
        private Label progressStatusLabel;
        private Label progressDetailsLabel;
        private ProgressBar progressBar;
        private Label resultTitleLabel;
        private Label resultSubtitleLabel;
        private TextBox resultTextBox;
        private PictureBox IconGlyph;
        private int pageWorkWidth;
        private int pageTitleWidth;
        private int currentPage;
        private bool busy;
        private bool initializingLanguage;
        private bool initializingRestoreMode;
        private bool restoreParametersProvided;
        private bool rollbackContractInvalid;
        private bool canCancelOperation;
        private bool closeAfterOperation;
        private bool? lastResultSuccess;
        private string lastResultError;
        private CancellationTokenSource operationCancellation;
        private LegacyReleaseAsset releaseAsset;
        private GoodbyeDpiRestoreMode restoreMode = GoodbyeDpiRestoreMode.Msi;

        internal RollbackForm(string[] commandLineArguments)
        {
            arguments = commandLineArguments ?? new string[0];
            rollbackService = new RollbackService(releaseService);
            InitializeWindow();
            BuildInterface();
            InitializeLanguageSelector();
            ApplyLocalization();
            backupTextBox.Text = SourceLocator.FindInitialBackup(arguments);
            destinationTextBox.Text = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "GoodbyeDPI_UI");
            ApplyStartupRollbackContract();
            ShowPage(0);
            if (restoreParametersProvided)
            {
                Shown += RollbackForm_Shown;
            }
            FormClosing += RollbackForm_FormClosing;
            FormClosed += delegate
            {
                operationCancellation?.Dispose();
                releaseService.Dispose();
            };
            FileLogService.Info(
                "Wizard",
                "Initialized. Backup=" + (backupTextBox.Text.Length == 0 ? "<not found>" : backupTextBox.Text)
                + "; Destination=" + destinationTextBox.Text
                + "; Mode=" + restoreMode
                + "; ContractProvided=" + restoreParametersProvided
                + "; Log=" + FileLogService.LogPath);
        }

        private void InitializeWindow()
        {
            WizardControlFactory.ConfigureFixedInstallerWindow(this);
            Text = localization.Get("WindowTitle");
            Icon = WizardVisuals.GetIconFromResource(
                typeof(RollbackForm).Assembly,
                "RollbackHelperFromCDPIUI.Assets.Rollback.ico");
        }

        private void BuildInterface()
        {
            SuspendLayout();
            pageWorkWidth = WizardControlFactory.GetPageWorkWidth(this);
            pageTitleWidth = pageWorkWidth - WizardControlFactory.HeaderIconSize;

            footerPanel = WizardControlFactory.CreateFooterPanel();
            languageGlyphIcon = CreateSmallGlyph("\uF2B7", new Point(DefaultContentPadding, 18));
            languageComboBox = new WizardComboBox
            {
                Location = new Point(DefaultContentPadding + 30, 18),
                Size = new Size(100, 27)
            };
            languageComboBox.SelectedIndexChanged += LanguageComboBox_SelectedIndexChanged;

            backButton = WizardControlFactory.CreateNavigationButton(new Point(280, 17));
            nextButton = WizardControlFactory.CreateNavigationButton(new Point(386, 17));
            cancelButton = WizardControlFactory.CreateNavigationButton(new Point(500, 17));
            backButton.Click += BackButton_Click;
            nextButton.Click += NextButton_Click;
            cancelButton.Click += CancelButton_Click;
            footerPanel.Controls.Add(languageGlyphIcon);
            footerPanel.Controls.Add(languageComboBox);
            footerPanel.Controls.Add(backButton);
            footerPanel.Controls.Add(nextButton);
            footerPanel.Controls.Add(cancelButton);

            contentPanel = WizardControlFactory.CreateContentPanel();
            pages = new[]
            {
                CreateWelcomePage(),
                CreateReadyPage(),
                CreateProgressPage(),
                CreateResultPage()
            };
            foreach (Panel page in pages)
            {
                page.Dock = DockStyle.Fill;
                page.Visible = false;
                contentPanel.Controls.Add(page);
            }

            IconGlyph = WizardVisuals.CreateHeaderIcon(
                typeof(RollbackForm).Assembly,
                "RollbackHelperFromCDPIUI.Assets.Rollback.ico");
            contentPanel.Controls.Add(IconGlyph);
            IconGlyph.BringToFront();

            Controls.Add(contentPanel);
            Controls.Add(footerPanel);
            ResumeLayout(true);
        }

        private Panel CreateWelcomePage()
        {
            Panel page = CreatePage(out welcomeTitleLabel, out welcomeSubtitleLabel);
            welcomeDescriptionLabel = CreateBodyLabel(
                new Point(DefaultPagePadding, 105),
                new Size(pageWorkWidth, 42));

            restoreModeLabel = CreateFieldLabel(new Point(DefaultPagePadding, 157));
            msiModeRadioButton = new RadioButton
            {
                AutoSize = true,
                Checked = true,
                Location = new Point(DefaultPagePadding + 170, 155),
                UseVisualStyleBackColor = true
            };
            portableModeRadioButton = new RadioButton
            {
                AutoSize = true,
                Location = new Point(DefaultPagePadding + 300, 155),
                UseVisualStyleBackColor = true
            };
            msiModeRadioButton.CheckedChanged += RestoreModeRadioButton_CheckedChanged;
            portableModeRadioButton.CheckedChanged += RestoreModeRadioButton_CheckedChanged;

            Label backupGlyph = CreateSmallGlyph("\uE8B7", new Point(DefaultPagePadding, 187));
            backupLabel = CreateFieldLabel(new Point(DefaultPagePadding + 30, 192));
            backupTextBox = new TextBox
            {
                Location = new Point(DefaultPagePadding, 219),
                Size = new Size(pageWorkWidth - DefaultSmallButtonSize.Width - DefaultElementMargin, 27)
            };
            backupBrowseButton = WizardControlFactory.CreateSmallButton(
                new Point(Size.Width - DefaultPagePadding - DefaultSmallButtonSize.Width, 217));
            backupBrowseButton.Click += BackupBrowseButton_Click;

            Label destinationGlyph = CreateSmallGlyph("\uE8B7", new Point(DefaultPagePadding, 263));
            destinationLabel = CreateFieldLabel(new Point(DefaultPagePadding + 30, 268));
            destinationTextBox = new TextBox
            {
                Location = new Point(DefaultPagePadding, 295),
                Size = new Size(pageWorkWidth - DefaultSmallButtonSize.Width - DefaultElementMargin, 27)
            };
            destinationBrowseButton = WizardControlFactory.CreateSmallButton(
                new Point(Size.Width - DefaultPagePadding - DefaultSmallButtonSize.Width, 293));
            destinationBrowseButton.Click += DestinationBrowseButton_Click;
            welcomeStatusLabel = new Label
            {
                AutoSize = false,
                ForeColor = Color.FromArgb(190, 54, 45),
                Location = new Point(DefaultPagePadding, 335),
                Size = new Size(pageWorkWidth, 62)
            };

            page.Controls.Add(welcomeDescriptionLabel);
            page.Controls.Add(restoreModeLabel);
            page.Controls.Add(msiModeRadioButton);
            page.Controls.Add(portableModeRadioButton);
            page.Controls.Add(backupGlyph);
            page.Controls.Add(backupLabel);
            page.Controls.Add(backupTextBox);
            page.Controls.Add(backupBrowseButton);
            page.Controls.Add(destinationGlyph);
            page.Controls.Add(destinationLabel);
            page.Controls.Add(destinationTextBox);
            page.Controls.Add(destinationBrowseButton);
            page.Controls.Add(welcomeStatusLabel);
            return page;
        }

        private Panel CreateReadyPage()
        {
            Panel page = CreatePage(out readyTitleLabel, out readySubtitleLabel);
            readySummaryTextBox = new TextBox
            {
                Location = new Point(DefaultPagePadding, 120),
                Size = new Size(pageWorkWidth, 225),
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = Color.FromArgb(247, 247, 247),
                BorderStyle = BorderStyle.FixedSingle
            };
            readyWarningLabel = CreateBodyLabel(
                new Point(DefaultPagePadding, 360),
                new Size(pageWorkWidth, 42));
            readyWarningLabel.BackColor = Color.FromArgb(255, 248, 230);
            readyWarningLabel.ForeColor = Color.FromArgb(111, 75, 15);
            readyWarningLabel.Padding = new Padding(10, 7, 10, 7);
            page.Controls.Add(readySummaryTextBox);
            page.Controls.Add(readyWarningLabel);
            return page;
        }

        private Panel CreateProgressPage()
        {
            Panel page = CreatePage(out progressTitleLabel, out progressSubtitleLabel);
            progressStatusLabel = new Label
            {
                AutoSize = true,
                Font = new Font("Segoe UI Semibold", 9.5F),
                Location = new Point(DefaultPagePadding, 130)
            };
            progressDetailsLabel = new Label
            {
                AutoSize = false,
                AutoEllipsis = true,
                ForeColor = Color.FromArgb(70, 70, 70),
                Location = new Point(DefaultPagePadding, 157),
                Size = new Size(pageWorkWidth, 28)
            };
            progressBar = new ProgressBar
            {
                Location = new Point(DefaultPagePadding, 195),
                Size = new Size(pageWorkWidth, 18),
                Minimum = 0,
                Maximum = 100
            };
            progressLogLabel = CreateBodyLabel(
                new Point(DefaultPagePadding, 354),
                new Size(pageWorkWidth, 40));
            page.Controls.Add(progressStatusLabel);
            page.Controls.Add(progressDetailsLabel);
            page.Controls.Add(progressBar);
            page.Controls.Add(progressLogLabel);
            return page;
        }

        private Panel CreateResultPage()
        {
            Panel page = WizardControlFactory.CreatePage();
            resultTitleLabel = CreateTitleLabel();
            resultSubtitleLabel = CreateBodyLabel();
            resultTextBox = new TextBox
            {
                Location = new Point(DefaultPagePadding, 125),
                Size = new Size(pageWorkWidth, 235),
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = Color.White
            };
            page.Controls.Add(resultTitleLabel);
            page.Controls.Add(resultSubtitleLabel);
            page.Controls.Add(resultTextBox);
            return page;
        }

        private Panel CreatePage(out Label titleLabel, out Label subtitleLabel)
        {
            Panel page = WizardControlFactory.CreatePage();
            titleLabel = CreateTitleLabel();
            subtitleLabel = CreateBodyLabel();
            page.Controls.Add(titleLabel);
            page.Controls.Add(subtitleLabel);
            return page;
        }

        private static Label CreateTitleLabel(Point? location = null)
        {
            return WizardControlFactory.CreateTitleLabel(location);
        }

        private Label CreateBodyLabel(Point? location = null, Size? size = null)
        {
            return WizardControlFactory.CreateDescriptionLabel(pageTitleWidth, location, size);
        }

        private static Label CreateFieldLabel(Point location)
        {
            return WizardControlFactory.CreateFieldLabel(location);
        }

        private static Label CreateSmallGlyph(string glyph, Point location)
        {
            return WizardControlFactory.CreateSmallGlyph(glyph, location);
        }

        private void ShowPage(int pageIndex)
        {
            currentPage = WizardControlFactory.ShowPage(pages, pageIndex, IconGlyph);
            UpdateNavigation();
        }

        private void InitializeLanguageSelector()
        {
            initializingLanguage = true;
            languageComboBox.Items.Clear();
            languageComboBox.Items.Add("Русский");
            languageComboBox.Items.Add("English");
            languageComboBox.SelectedIndex = localization.Language == AppLanguage.Russian ? 0 : 1;
            initializingLanguage = false;
        }

        private void LanguageComboBox_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (initializingLanguage || languageComboBox.SelectedIndex < 0)
            {
                return;
            }

            localization.Language = languageComboBox.SelectedIndex == 0
                ? AppLanguage.Russian
                : AppLanguage.English;
            ApplyLocalization();
        }

        private void RestoreModeRadioButton_CheckedChanged(object sender, EventArgs e)
        {
            if (initializingRestoreMode)
            {
                return;
            }

            GoodbyeDpiRestoreMode selectedMode = portableModeRadioButton.Checked
                ? GoodbyeDpiRestoreMode.Portable
                : GoodbyeDpiRestoreMode.Msi;
            if (restoreMode != selectedMode)
            {
                restoreMode = selectedMode;
                releaseAsset = null;
            }
            UpdateModeDependentText();
            UpdateReadySummary();
        }

        private void ApplyStartupRollbackContract()
        {
            rollbackContractInvalid = false;
            try
            {
                GoodbyeDpiRollbackContract contract;
                if (!GoodbyeDpiRollbackContractFile.TryReadFromBackup(
                    backupTextBox.Text,
                    out contract))
                {
                    return;
                }

                restoreMode = contract.Mode;
                destinationTextBox.Text = contract.DestinationPath;
                restoreParametersProvided = true;
                initializingRestoreMode = true;
                msiModeRadioButton.Checked = restoreMode == GoodbyeDpiRestoreMode.Msi;
                portableModeRadioButton.Checked = restoreMode == GoodbyeDpiRestoreMode.Portable;
                initializingRestoreMode = false;
                welcomeStatusLabel.ForeColor = Color.FromArgb(38, 125, 73);
                welcomeStatusLabel.Text = localization.Get("ContractLoaded");
                UpdateModeDependentText();
            }
            catch (Exception exception) when (
                exception is InvalidDataException
                || exception is IOException
                || exception is UnauthorizedAccessException
                || exception is ArgumentException)
            {
                restoreParametersProvided = false;
                rollbackContractInvalid = true;
                welcomeStatusLabel.ForeColor = Color.FromArgb(190, 54, 45);
                welcomeStatusLabel.Text = localization.Format("ContractInvalid", exception.Message);
                FileLogService.Error("Rollback contract", exception);
            }
        }

        private async void RollbackForm_Shown(object sender, EventArgs e)
        {
            Shown -= RollbackForm_Shown;
            await PrepareReadyPageAsync();
        }

        private void ApplyLocalization()
        {
            Text = localization.Get("WindowTitle");
            welcomeTitleLabel.Text = localization.Get("WelcomeTitle");
            welcomeSubtitleLabel.Text = localization.Get("WelcomeSubtitle");
            welcomeDescriptionLabel.Text = localization.Get("WelcomeText");
            restoreModeLabel.Text = localization.Get("RestoreMode");
            msiModeRadioButton.Text = localization.Get("RestoreModeMsi");
            portableModeRadioButton.Text = localization.Get("RestoreModePortable");
            backupLabel.Text = localization.Get("BackupLabel");
            destinationLabel.Text = localization.Get("DestinationLabel");
            backupBrowseButton.Text = localization.Get("Browse");
            destinationBrowseButton.Text = localization.Get("Browse");
            readyTitleLabel.Text = localization.Get("ReadyTitle");
            readySubtitleLabel.Text = localization.Get("ReadySubtitle");
            progressTitleLabel.Text = localization.Get("InstallingTitle");
            progressLogLabel.Text = localization.Format("LogPath", FileLogService.LogPath);
            UpdateModeDependentText();
            UpdateReadySummary();
            UpdateResultContent();
            UpdateNavigation();
        }

        private void UpdateReadySummary()
        {
            if (readySummaryTextBox == null)
            {
                return;
            }

            string summary = localization.Get("RestoreMode") + ": "
                + localization.Get(restoreMode == GoodbyeDpiRestoreMode.Msi
                    ? "RestoreModeMsi"
                    : "RestoreModePortable")
                + Environment.NewLine + Environment.NewLine
                + localization.Get("BackupDirectory") + ":" + Environment.NewLine
                + backupTextBox.Text + Environment.NewLine + Environment.NewLine
                + localization.Get("InstallDirectory") + ":" + Environment.NewLine
                + destinationTextBox.Text;
            if (restoreParametersProvided)
            {
                summary += Environment.NewLine + Environment.NewLine
                    + localization.Get("ContractSummary");
            }
            if (restoreMode == GoodbyeDpiRestoreMode.Msi && releaseAsset != null)
            {
                summary += Environment.NewLine + Environment.NewLine
                    + localization.Get("ReleaseVersion") + ": "
                    + releaseAsset.Version + Environment.NewLine + Environment.NewLine
                    + localization.Get("PublishedHash") + ":" + Environment.NewLine
                    + releaseAsset.Sha256;
            }
            readySummaryTextBox.Text = summary;
        }

        private void UpdateModeDependentText()
        {
            if (readyWarningLabel != null)
            {
                readyWarningLabel.Text = localization.Get(
                    restoreMode == GoodbyeDpiRestoreMode.Msi
                        ? "ReadyWarningMsi"
                        : "ReadyWarningPortable");
            }
            if (progressSubtitleLabel != null)
            {
                progressSubtitleLabel.Text = localization.Get(
                    restoreMode == GoodbyeDpiRestoreMode.Msi
                        ? "InstallingSubtitleMsi"
                        : "InstallingSubtitlePortable");
            }
        }

        private void UpdateResultContent()
        {
            if (!lastResultSuccess.HasValue || resultTitleLabel == null)
            {
                return;
            }

            bool success = lastResultSuccess.Value;
            resultTitleLabel.Text = localization.Get(success ? "CompletedTitle" : "FailedTitle");
            resultSubtitleLabel.Text = localization.Get(success ? "CompletedSubtitle" : "FailedSubtitle");
            resultTextBox.Text = success
                ? localization.Format("CompletedText", destinationTextBox.Text)
                    + Environment.NewLine + Environment.NewLine
                    + localization.Format("LogPath", FileLogService.LogPath)
                : (lastResultError ?? localization.Get("FailedTitle"))
                    + Environment.NewLine + Environment.NewLine
                    + localization.Format("LogPath", FileLogService.LogPath);
        }

        private void UpdateNavigation()
        {
            backButton.Text = localization.Get("Back");
            cancelButton.Text = localization.Get("Cancel");
            backButton.Enabled = !busy && currentPage == 1 && !restoreParametersProvided;
            cancelButton.Visible = currentPage != 3;
            cancelButton.Enabled = !busy || canCancelOperation;
            if (currentPage == 0)
            {
                nextButton.Text = localization.Get("Next");
                nextButton.Enabled = !busy;
            }
            else if (currentPage == 1)
            {
                nextButton.Text = localization.Get("Install");
                nextButton.Enabled = !busy;
            }
            else if (currentPage == 2)
            {
                nextButton.Text = localization.Get("Install");
                nextButton.Enabled = false;
            }
            else
            {
                nextButton.Text = localization.Get("Finish");
                nextButton.Enabled = !busy;
            }
            bool canEditPlan = !busy && !restoreParametersProvided;
            backupTextBox.Enabled = canEditPlan;
            destinationTextBox.Enabled = canEditPlan;
            backupBrowseButton.Enabled = canEditPlan;
            destinationBrowseButton.Enabled = canEditPlan;
            msiModeRadioButton.Enabled = canEditPlan;
            portableModeRadioButton.Enabled = canEditPlan;
            languageComboBox.Enabled = !busy;
        }

        private void SetBusy(bool value, bool canCancel)
        {
            busy = value;
            canCancelOperation = value && canCancel;
            UseWaitCursor = value;
            UpdateNavigation();
        }

        private async void NextButton_Click(object sender, EventArgs e)
        {
            if (busy)
            {
                return;
            }
            if (currentPage == 0)
            {
                await PrepareReadyPageAsync();
            }
            else if (currentPage == 1)
            {
                await RunRollbackAsync();
            }
            else if (currentPage == 3)
            {
                Close();
            }
        }

        private void BackButton_Click(object sender, EventArgs e)
        {
            if (!busy && currentPage == 1 && !restoreParametersProvided)
            {
                ShowPage(0);
            }
        }

        private void CancelButton_Click(object sender, EventArgs e)
        {
            if (!busy)
            {
                Close();
                return;
            }
            if (canCancelOperation)
            {
                operationCancellation?.Cancel();
            }
        }

        private async Task PrepareReadyPageAsync()
        {
            if (!restoreParametersProvided)
            {
                ApplyStartupRollbackContract();
                if (rollbackContractInvalid)
                {
                    UpdateNavigation();
                    return;
                }
            }
            welcomeStatusLabel.ForeColor = Color.FromArgb(70, 70, 70);
            welcomeStatusLabel.Text = localization.Get(
                restoreMode == GoodbyeDpiRestoreMode.Msi
                    ? "MetadataLoading"
                    : "PlanPreparing");
            try
            {
                operationCancellation = new CancellationTokenSource();
                SetBusy(true, true);
                string requestedBackup = backupTextBox.Text;
                string requestedDestination = destinationTextBox.Text;
                var plan = await Task.Run(
                    () => RollbackService.ValidatePlan(
                        requestedBackup,
                        requestedDestination),
                    operationCancellation.Token);
                backupTextBox.Text = plan.Key;
                destinationTextBox.Text = plan.Value;
                releaseAsset = restoreMode == GoodbyeDpiRestoreMode.Msi
                    ? await releaseService.GetLatestInstallerAsync(operationCancellation.Token)
                    : null;
                UpdateReadySummary();
                welcomeStatusLabel.Text = string.Empty;
                ShowPage(1);
            }
            catch (OperationCanceledException)
            {
                welcomeStatusLabel.Text = localization.Get("OperationCancelled");
            }
            catch (RollbackValidationException exception)
            {
                restoreParametersProvided = false;
                welcomeStatusLabel.ForeColor = Color.FromArgb(190, 54, 45);
                welcomeStatusLabel.Text = localization.Get(
                    exception.Field == RollbackValidationField.Backup
                        ? "BackupInvalid"
                        : "DestinationInvalid");
                FileLogService.Error("Preparation", exception);
            }
            catch (DirectoryNotFoundException)
            {
                restoreParametersProvided = false;
                welcomeStatusLabel.ForeColor = Color.FromArgb(190, 54, 45);
                welcomeStatusLabel.Text = localization.Get("BackupInvalid");
            }
            catch (InvalidDataException exception)
            {
                welcomeStatusLabel.ForeColor = Color.FromArgb(190, 54, 45);
                welcomeStatusLabel.Text = exception.Message;
                FileLogService.Error("Preparation", exception);
            }
            catch (Exception exception)
            {
                welcomeStatusLabel.ForeColor = Color.FromArgb(190, 54, 45);
                welcomeStatusLabel.Text = exception.Message;
                FileLogService.Error("Preparation", exception);
            }
            finally
            {
                operationCancellation?.Dispose();
                operationCancellation = null;
                SetBusy(false, false);
            }
        }

        private async Task RunRollbackAsync()
        {
            if (restoreMode == GoodbyeDpiRestoreMode.Msi && releaseAsset == null)
            {
                ShowPage(0);
                return;
            }
            operationCancellation = new CancellationTokenSource();
            ShowPage(2);
            SetBusy(true, true);
            try
            {
                Progress<RollbackProgress> progress = new Progress<RollbackProgress>(UpdateProgress);
                await rollbackService.RunAsync(
                    restoreMode,
                    releaseAsset,
                    backupTextBox.Text,
                    destinationTextBox.Text,
                    progress,
                    operationCancellation.Token);
                ShowResult(true, null);
            }
            catch (OperationCanceledException)
            {
                ShowResult(false, localization.Get("OperationCancelled"));
            }
            catch (RollbackValidationException exception)
            {
                FileLogService.Error("Rollback", exception);
                ShowResult(
                    false,
                    localization.Get(
                        exception.Field == RollbackValidationField.Backup
                            ? "BackupInvalid"
                            : "DestinationInvalid"));
            }
            catch (Exception exception)
            {
                FileLogService.Error("Rollback", exception);
                ShowResult(false, exception.Message);
            }
            finally
            {
                operationCancellation.Dispose();
                operationCancellation = null;
                SetBusy(false, false);
                if (closeAfterOperation)
                {
                    BeginInvoke(new Action(Close));
                }
            }
        }

        private void UpdateProgress(RollbackProgress progress)
        {
            if (progress == null)
            {
                return;
            }
            canCancelOperation = progress.CanCancel;
            progressStatusLabel.Text = localization.Get("Stage" + UpperFirst(progress.Stage));
            progressDetailsLabel.Text = progress.Details ?? string.Empty;
            progressBar.Style = progress.IsIndeterminate
                ? ProgressBarStyle.Marquee
                : ProgressBarStyle.Blocks;
            if (progress.IsIndeterminate)
            {
                progressBar.MarqueeAnimationSpeed = 24;
            }
            else
            {
                progressBar.Value = Math.Max(0, Math.Min(100, progress.Percentage));
            }
            UpdateNavigation();
        }

        private void ShowResult(bool success, string error)
        {
            lastResultSuccess = success;
            lastResultError = error;
            UpdateResultContent();
            ShowPage(3);
        }

        private void BackupBrowseButton_Click(object sender, EventArgs e)
        {
            using (FolderBrowserDialog dialog = new FolderBrowserDialog())
            {
                dialog.Description = localization.Get("BackupDialog");
                dialog.ShowNewFolderButton = false;
                if (Directory.Exists(backupTextBox.Text))
                {
                    dialog.SelectedPath = backupTextBox.Text;
                }
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    backupTextBox.Text = SourceLocator.NormalizeBackupSelection(dialog.SelectedPath);
                }
            }
        }

        private void DestinationBrowseButton_Click(object sender, EventArgs e)
        {
            using (FolderBrowserDialog dialog = new FolderBrowserDialog())
            {
                dialog.Description = localization.Get("DestinationDialog");
                dialog.ShowNewFolderButton = true;
                if (Directory.Exists(destinationTextBox.Text))
                {
                    dialog.SelectedPath = destinationTextBox.Text;
                }
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    destinationTextBox.Text = dialog.SelectedPath;
                }
            }
        }

        private void RollbackForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (!busy)
            {
                return;
            }
            e.Cancel = true;
            if (!canCancelOperation)
            {
                return;
            }
            DialogResult answer = MessageBox.Show(
                this,
                localization.Get("ConfirmClose"),
                localization.Get("WindowTitle"),
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning);
            if (answer == DialogResult.Yes)
            {
                closeAfterOperation = true;
                operationCancellation?.Cancel();
            }
        }

        private static string UpperFirst(string value)
        {
            return string.IsNullOrEmpty(value)
                ? string.Empty
                : char.ToUpperInvariant(value[0]) + value.Substring(1);
        }
    }
}
