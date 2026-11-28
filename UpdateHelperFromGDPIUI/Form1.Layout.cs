using System;
using System.Drawing;
using System.Windows.Forms;
using GDPIUI.WizardShared;

namespace UpdateHelperFromGDPIUI
{
    public partial class Form1
    {
        private const int DefaultContentPadding = WizardControlFactory.ContentPadding;
        private const int DefaultPagePadding = WizardControlFactory.PagePadding;
        private static readonly Size DefaultSmallButtonSize = WizardControlFactory.SmallButtonSize;
        private const int DefaultElementMargin = WizardControlFactory.ElementMargin;
        private int PageWorkWidth = 0;
        private int PageTitleWidth => PageWorkWidth - 58;

        private Panel _contentPanel;
        private Panel _footerPanel;
        private Label _languageGlyphIcon;
        private ComboBox _languageComboBox;
        private PictureBox IconGlyph;
        private Button _backButton;
        private Button _nextButton;
        private Button _cancelButton;
        private Panel[] _pages;

        private TextBox _sourceTextBox;
        private Button _sourceBrowseButton;
        private Label _sourceStatusLabel;
        private Label _welcomeTitleLabel;
        private Label _welcomeDescriptionLabel;
        private Label _sourceLabel;
        private Label _sourceHintLabel;

        private Label _requirementsTitleLabel;
        private Label _requirementsDescriptionLabel;
        private Label _operatingSystemNameLabel;
        private Label _operatingSystemStatusLabel;
        private Label _operatingSystemDetailsLabel;
        private Label _frameworkNameLabel;
        private Label _frameworkStatusLabel;
        private Label _frameworkDetailsLabel;
        private Label _desktopRuntimeNameLabel;
        private Label _desktopRuntimeStatusLabel;
        private Label _desktopRuntimeDetailsLabel;
        private Label _diskSpaceNameLabel;
        private Label _diskSpaceStatusLabel;
        private Label _diskSpaceDetailsLabel;
        private Panel _operatingSystemRow;
        private Panel _frameworkRow;
        private Panel _desktopRuntimeRow;
        private Panel _diskSpaceRow;
        private Button _requirementsRecheckButton;
        private Label _requirementsMessageLabel;
        private ProgressBar _requirementsProgressBar;

        private CheckBox _presetsCheckBox;
        private CheckBox _settingsCheckBox;
        private CheckBox _listsCheckBox;
        private Label _scanSummaryLabel;
        private Label _warningsLabel;
        private ListBox _diagnosticsListBox;
        private Label _selectionTitleLabel;
        private Label _selectionDescriptionLabel;

        private Label _reviewLabel;
        private Label _destinationTitleLabel;
        private Label _destinationDescriptionLabel;

        private Label _installTitleLabel;
        private Label _installDescriptionLabel;
        private Label _releaseSourceLabel;
        private ComboBox _releaseSourceComboBox;
        private Label _installModeLabel;
        private Label _installModeValueLabel;
        private Label _portableDestinationLabel;
        private TextBox _portableDestinationTextBox;
        private Button _portableDestinationBrowseButton;
        private CheckBox _removeLegacyCheckBox;
        private CheckBox _createRecoveryBackupCheckBox;
        private Label _installSecurityLabel;
        private Label _installStatusLabel;
        private ProgressBar _installProgressBar;

        private Label _resultTitleLabel;
        private Label _resultDescriptionLabel;
        private Label _progressStatusLabel;
        private ProgressBar _progressBar;
        private TextBox _resultTextBox;

        private void InitializeWizardControls()
        {
            SuspendLayout();

            WizardControlFactory.ConfigureFixedInstallerWindow(this);
            this.Icon = WizardVisuals.GetIconFromResource(
                typeof(Form1).Assembly,
                "UpdateHelperFromGDPIUI.Assets.Update.ico");

            PageWorkWidth = WizardControlFactory.GetPageWorkWidth(this);

            _footerPanel = WizardControlFactory.CreateFooterPanel();
            _languageGlyphIcon = CreateSmallGlyph("\uF2B7", new Point(DefaultContentPadding, 18));
            _languageComboBox = new WizardComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Location = new Point(DefaultContentPadding + 30, 18),
                Size = new Size(100, 27),
            };
            
            _languageComboBox.SelectedIndexChanged += LanguageComboBox_SelectedIndexChanged;
            _backButton = CreateNavigationButton(new Point(280, 17));
            _nextButton = CreateNavigationButton(new Point(386, 17));
            _cancelButton = CreateNavigationButton(new Point(500, 17));
            _backButton.Click += BackButton_Click;
            _nextButton.Click += NextButton_Click;
            _cancelButton.Click += CancelButton_Click;
            _footerPanel.Controls.Add(_languageGlyphIcon);
            _footerPanel.Controls.Add(_languageComboBox);
            _footerPanel.Controls.Add(_backButton);
            _footerPanel.Controls.Add(_nextButton);
            _footerPanel.Controls.Add(_cancelButton);

            _contentPanel = WizardControlFactory.CreateContentPanel();
            _pages = new[]
            {
                CreateSourcePage(),
                CreateRequirementsPage(),
                CreateSelectionPage(),
                CreateDestinationPage(),
                CreateInstallationPage(),
                CreateResultPage()
            };
            foreach (Panel page in _pages)
            {
                page.Dock = DockStyle.Fill;
                page.Visible = false;
                _contentPanel.Controls.Add(page);
            }
            IconGlyph = WizardVisuals.CreateHeaderIcon(
                typeof(Form1).Assembly,
                "UpdateHelperFromGDPIUI.Assets.Update.ico");
            _contentPanel.Controls.Add(IconGlyph);
            IconGlyph.BringToFront();

            Controls.Add(_contentPanel);
            Controls.Add(_footerPanel);
            ResumeLayout(true);
        }

        private static Button CreateNavigationButton(Point location)
        {
            return WizardControlFactory.CreateNavigationButton(location);
        }

        private static Label CreateTitleLabel(Point? location = null)
        {
            return WizardControlFactory.CreateTitleLabel(location);
        }

        private Label CreateDescriptionLabel(Point? location = null, Size? size = null)
        {
            return WizardControlFactory.CreateDescriptionLabel(PageTitleWidth, location, size);
        }

        private static Label CreateSmallGlyph(string glyph, Point location)
        {
            return WizardControlFactory.CreateSmallGlyph(glyph, location);
        }

        private Panel CreateSourcePage()
        {
            Panel page = new Panel { BackColor = Color.White };
            _welcomeTitleLabel = CreateTitleLabel();
            _welcomeDescriptionLabel = CreateDescriptionLabel();
            _sourceLabel = new Label
            {
                AutoSize = true,
                Font = new Font("Segoe UI", 9F),
                Location = new Point(DefaultPagePadding + 30, 145)
            };
            Label sourceGlyph = CreateSmallGlyph("\uE8B7", new Point(DefaultPagePadding, 140));

            _sourceBrowseButton = new Button
            {
                Location = new Point(this.Size.Width - DefaultPagePadding - DefaultSmallButtonSize.Width, 169),
                Size = DefaultSmallButtonSize,
                UseVisualStyleBackColor = true
            };
            _sourceBrowseButton.Click += SourceBrowseButton_Click;

            _sourceTextBox = new TextBox
            {
                Location = new Point(DefaultPagePadding, 171),
                Size = new Size(PageWorkWidth - DefaultSmallButtonSize.Width - DefaultElementMargin, 27)
            };
            _sourceTextBox.TextChanged += delegate { _sourceStatusLabel.Text = string.Empty; };
            
            _sourceHintLabel = CreateDescriptionLabel(new Point(DefaultPagePadding, 212), new Size(PageWorkWidth, 48));
            _sourceStatusLabel = new Label
            {
                AutoSize = false,
                ForeColor = Color.FromArgb(190, 54, 45),
                Location = new Point(DefaultPagePadding, 277),
                Size = new Size(PageWorkWidth, 72)
            };

            page.Controls.Add(_welcomeTitleLabel);
            page.Controls.Add(_welcomeDescriptionLabel);
            page.Controls.Add(sourceGlyph);
            page.Controls.Add(_sourceLabel);
            page.Controls.Add(_sourceTextBox);
            page.Controls.Add(_sourceBrowseButton);
            page.Controls.Add(_sourceHintLabel);
            page.Controls.Add(_sourceStatusLabel);
            return page;
        }

        private Panel CreateRequirementsPage()
        {
            Panel page = new Panel { BackColor = Color.White };
            _requirementsTitleLabel = CreateTitleLabel();
            _requirementsDescriptionLabel = CreateDescriptionLabel();
            _operatingSystemRow = CreateRequirementRow(
                new Point(DefaultPagePadding, 112), out _operatingSystemNameLabel, out _operatingSystemStatusLabel, out _operatingSystemDetailsLabel);
            _frameworkRow = CreateRequirementRow(
                new Point(DefaultPagePadding, 166), out _frameworkNameLabel, out _frameworkStatusLabel, out _frameworkDetailsLabel);
            _desktopRuntimeRow = CreateRequirementRow(
                new Point(DefaultPagePadding, 220), out _desktopRuntimeNameLabel, out _desktopRuntimeStatusLabel, out _desktopRuntimeDetailsLabel);
            _diskSpaceRow = CreateRequirementRow(
                new Point(DefaultPagePadding, 274), out _diskSpaceNameLabel, out _diskSpaceStatusLabel, out _diskSpaceDetailsLabel);

            _requirementsRecheckButton = new Button
            {
                Location = new Point(DefaultPagePadding, 335),
                Size = new Size(150, DefaultSmallButtonSize.Height),
                UseVisualStyleBackColor = true
            };
            _requirementsRecheckButton.Click += RequirementsRecheckButton_Click;
            _requirementsMessageLabel = CreateDescriptionLabel(
                new Point(DefaultPagePadding + 150 + DefaultElementMargin, 341),
                new Size(PageWorkWidth - 150 - DefaultElementMargin, 42));
            _requirementsProgressBar = new ProgressBar
            {
                Location = new Point(DefaultPagePadding, 385),
                Size = new Size(PageWorkWidth, 18),
                Visible = false
            };

            page.Controls.Add(_requirementsTitleLabel);
            page.Controls.Add(_requirementsDescriptionLabel);
            page.Controls.Add(_operatingSystemRow);
            page.Controls.Add(_frameworkRow);
            page.Controls.Add(_desktopRuntimeRow);
            page.Controls.Add(_diskSpaceRow);
            page.Controls.Add(_requirementsRecheckButton);
            page.Controls.Add(_requirementsMessageLabel);
            page.Controls.Add(_requirementsProgressBar);
            return page;
        }

        private Panel CreateRequirementRow(
            Point location,
            out Label nameLabel,
            out Label statusLabel,
            out Label detailsLabel)
        {
            Panel row = new Panel
            {
                BackColor = Color.FromArgb(247, 248, 250),
                Location = location,
                Size = new Size(PageWorkWidth, 50),
                BorderStyle = BorderStyle.FixedSingle
            };
            nameLabel = new Label
            {
                AutoSize = false,
                Font = new Font("Segoe UI Semibold", 10F),
                Location = new Point(12, 7),
                Size = new Size(143, 50)
            };
            statusLabel = new Label
            {
                AutoSize = false,
                Font = new Font("Segoe UI Semibold", 9.5F),
                Location = new Point(164, 5),
                Size = new Size(PageWorkWidth - 176, 20)
            };
            detailsLabel = new Label
            {
                AutoSize = false,
                ForeColor = Color.FromArgb(70, 70, 70),
                Location = new Point(164, 25),
                Size = new Size(PageWorkWidth - 176, 20),
                AutoEllipsis = true
            };
            row.Controls.Add(nameLabel);
            row.Controls.Add(statusLabel);
            row.Controls.Add(detailsLabel);
            return row;
        }

        private Panel CreateSelectionPage()
        {
            Panel page = new Panel { BackColor = Color.White };
            _selectionTitleLabel = CreateTitleLabel();
            _selectionDescriptionLabel = CreateDescriptionLabel();
            _presetsCheckBox = CreateDataCheckBox(new Point(DefaultPagePadding, 118));
            _settingsCheckBox = CreateDataCheckBox(new Point(DefaultPagePadding, 151));
            _listsCheckBox = CreateDataCheckBox(new Point(DefaultPagePadding, 184));
            _presetsCheckBox.Checked = true;
            _settingsCheckBox.Checked = true;
            _listsCheckBox.Checked = true;
            _presetsCheckBox.CheckedChanged += SelectionCheckBox_CheckedChanged;
            _settingsCheckBox.CheckedChanged += SelectionCheckBox_CheckedChanged;
            _listsCheckBox.CheckedChanged += SelectionCheckBox_CheckedChanged;

            _scanSummaryLabel = new Label
            {
                AutoSize = false,
                Font = new Font("Segoe UI Semibold", 9.5F),
                Location = new Point(DefaultPagePadding, 275),
                Size = new Size(PageWorkWidth, 38)
            };
            _warningsLabel = new Label
            {
                AutoSize = true,
                ForeColor = Color.FromArgb(164, 104, 20),
                Location = new Point(DefaultPagePadding, 316)
            };
            _diagnosticsListBox = new ListBox
            {
                Location = new Point(DefaultPagePadding, 339),
                Size = new Size(PageWorkWidth, 63),
                IntegralHeight = false
            };

            page.Controls.Add(_selectionTitleLabel);
            page.Controls.Add(_selectionDescriptionLabel);
            page.Controls.Add(_presetsCheckBox);
            page.Controls.Add(_settingsCheckBox);
            page.Controls.Add(_listsCheckBox);
            page.Controls.Add(_scanSummaryLabel);
            page.Controls.Add(_warningsLabel);
            page.Controls.Add(_diagnosticsListBox);
            return page;
        }

        private static CheckBox CreateDataCheckBox(Point location)
        {
            return new CheckBox
            {
                AutoSize = true,
                Font = new Font("Segoe UI", 10F),
                Location = location
            };
        }

        private Panel CreateDestinationPage()
        {
            Panel page = new Panel { BackColor = Color.White };
            _destinationTitleLabel = CreateTitleLabel();
            _destinationDescriptionLabel = CreateDescriptionLabel();
            _reviewLabel = new Label
            {
                AutoSize = false,
                BackColor = Color.FromArgb(247, 248, 250),
                ForeColor = Color.FromArgb(32, 32, 32),
                Padding = new Padding(12),
                Location = new Point(DefaultPagePadding, 125),
                Size = new Size(PageWorkWidth, 220),
                BorderStyle = BorderStyle.FixedSingle
            };

            page.Controls.Add(_destinationTitleLabel);
            page.Controls.Add(_destinationDescriptionLabel);
            page.Controls.Add(_reviewLabel);
            return page;
        }

        private Panel CreateInstallationPage()
        {
            Panel page = new Panel { BackColor = Color.White };
            _installTitleLabel = CreateTitleLabel();
            _installDescriptionLabel = CreateDescriptionLabel();
            _releaseSourceLabel = CreateFieldLabel(new Point(DefaultPagePadding, 119));
            _releaseSourceComboBox = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Location = new Point(DefaultPagePadding + 163, 116),
                Size = new Size(180, 25)
            };
            _installModeLabel = CreateFieldLabel(new Point(DefaultPagePadding, 159));
            _installModeValueLabel = new Label
            {
                AutoSize = true,
                Font = new Font("Segoe UI Semibold", 10F),
                ForeColor = Color.FromArgb(44, 74, 116),
                Location = new Point(DefaultPagePadding + 163, 159)
            };
            _portableDestinationLabel = CreateFieldLabel(new Point(DefaultPagePadding, 201));
            _portableDestinationTextBox = new TextBox
            {
                Location = new Point(DefaultPagePadding, 226),
                Size = new Size(PageWorkWidth - DefaultSmallButtonSize.Width - DefaultElementMargin, 27)
            };
            _portableDestinationBrowseButton = new Button
            {
                Location = new Point(this.Size.Width - DefaultPagePadding - DefaultSmallButtonSize.Width, 224),
                Size = DefaultSmallButtonSize,
                UseVisualStyleBackColor = true
            };
            _portableDestinationBrowseButton.Click += PortableDestinationBrowseButton_Click;
            _installStatusLabel = CreateDescriptionLabel(new Point(DefaultPagePadding, 340), new Size(PageWorkWidth, 32));
            _installProgressBar = new ProgressBar
            {
                Location = new Point(DefaultPagePadding, 376),
                Size = new Size(PageWorkWidth, 18),
                Visible = false
            };
            page.Controls.Add(_installTitleLabel);
            page.Controls.Add(_installDescriptionLabel);
            page.Controls.Add(_releaseSourceLabel);
            page.Controls.Add(_releaseSourceComboBox);
            page.Controls.Add(_installModeLabel);
            page.Controls.Add(_installModeValueLabel);
            page.Controls.Add(_portableDestinationLabel);
            page.Controls.Add(_portableDestinationTextBox);
            page.Controls.Add(_portableDestinationBrowseButton);
            page.Controls.Add(_installStatusLabel);
            page.Controls.Add(_installProgressBar);
            return page;
        }

        private static Label CreateFieldLabel(Point location)
        {
            return new Label
            {
                AutoSize = true,
                Font = new Font("Segoe UI Semibold", 10F),
                Location = location
            };
        }

        private Panel CreateResultPage()
        {
            Panel page = new Panel { BackColor = Color.White };
            _resultTitleLabel = CreateTitleLabel();
            _resultDescriptionLabel = CreateDescriptionLabel();
            _progressStatusLabel = new Label
            {
                AutoSize = false,
                ForeColor = Color.FromArgb(76, 87, 101),
                Location = new Point(DefaultPagePadding, 121),
                Size = new Size(PageWorkWidth, 24),
                AutoEllipsis = true
            };
            _progressBar = new ProgressBar
            {
                Location = new Point(DefaultPagePadding, 150),
                Size = new Size(PageWorkWidth, 18),
                Style = ProgressBarStyle.Marquee,
                MarqueeAnimationSpeed = 24
            };
            _removeLegacyCheckBox = new CheckBox
            {
                AutoSize = true,
                Checked = true,
                Font = new Font("Segoe UI", 10F),
                Location = new Point(DefaultPagePadding, 182),
                UseVisualStyleBackColor = true,
                Visible = false
            };
            _createRecoveryBackupCheckBox = new CheckBox
            {
                AutoSize = true,
                Checked = false,
                Font = new Font("Segoe UI", 10F),
                Location = new Point(DefaultPagePadding, 209),
                UseVisualStyleBackColor = true,
                Visible = false
            };
            _resultTextBox = new TextBox
            {
                Location = new Point(DefaultPagePadding, 242),
                Size = new Size(PageWorkWidth, 150),
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = Color.White
            };

            page.Controls.Add(_resultTitleLabel);
            page.Controls.Add(_resultDescriptionLabel);
            page.Controls.Add(_progressStatusLabel);
            page.Controls.Add(_progressBar);
            page.Controls.Add(_removeLegacyCheckBox);
            page.Controls.Add(_createRecoveryBackupCheckBox);
            page.Controls.Add(_resultTextBox);
            return page;
        }
    }
}
