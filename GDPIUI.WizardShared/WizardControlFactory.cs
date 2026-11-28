using System;
using System.Drawing;
using System.Windows.Forms;

namespace GDPIUI.WizardShared
{
    public static class WizardControlFactory
    {
        public const int ClientWidth = 620;
        public const int ClientHeight = 480;
        public const int ContentPadding = 24;
        public const int PagePadding = 40;
        public const int FooterHeight = 58;
        public const int ElementMargin = 6;
        public const int HeaderIconSize = 58;

        public static readonly Size SmallButtonSize = new Size(82, 27);
        public static readonly Size NavigationButtonSize = new Size(100, 27);

        public static void ConfigureFixedInstallerWindow(Form form)
        {
            if (form == null)
            {
                throw new ArgumentNullException(nameof(form));
            }

            form.AutoScaleDimensions = new SizeF(96F, 96F);
            form.AutoScaleMode = AutoScaleMode.Dpi;
            form.BackColor = Color.White;
            form.ClientSize = new Size(ClientWidth, ClientHeight);
            form.Font = new Font("Segoe UI", 9F);
            form.FormBorderStyle = FormBorderStyle.FixedSingle;
            form.MaximizeBox = false;
            form.MinimizeBox = true;
            form.MinimumSize = new Size(636, 519);
            form.MaximumSize = new Size(636, 519);
            form.StartPosition = FormStartPosition.CenterScreen;
            form.PerformAutoScale();
            form.ClientSize = new Size(ClientWidth, ClientHeight);
            form.MinimumSize = new Size(636, 519);
            form.MaximumSize = new Size(636, 519);
        }

        public static int GetPageWorkWidth(Form form)
        {
            if (form == null)
            {
                throw new ArgumentNullException(nameof(form));
            }
            return form.Size.Width - (PagePadding * 2);
        }

        public static Panel CreateFooterPanel()
        {
            Panel footer = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = FooterHeight,
                BackColor = Color.FromArgb(243, 243, 243)
            };
            footer.Paint += delegate(object sender, PaintEventArgs args)
            {
                using (Pen pen = new Pen(Color.FromArgb(190, 190, 190)))
                {
                    args.Graphics.DrawLine(pen, 0, 0, footer.Width, 0);
                }
            };
            return footer;
        }

        public static Panel CreateContentPanel()
        {
            return new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = Color.White
            };
        }

        public static Panel CreatePage()
        {
            return new Panel { BackColor = Color.White };
        }

        public static Button CreateNavigationButton(Point location)
        {
            return new Button
            {
                Location = location,
                Size = NavigationButtonSize,
                UseVisualStyleBackColor = true
            };
        }

        public static Button CreateSmallButton(Point location)
        {
            return new Button
            {
                Location = location,
                Size = SmallButtonSize,
                UseVisualStyleBackColor = true
            };
        }

        public static Label CreateTitleLabel(Point? location = null)
        {
            return new Label
            {
                AutoSize = true,
                Font = new Font("Segoe UI Semibold", 10F),
                ForeColor = Color.Black,
                Location = location ?? new Point(ContentPadding, ContentPadding)
            };
        }

        public static Label CreateDescriptionLabel(int pageTitleWidth, Point? location = null, Size? size = null)
        {
            return new Label
            {
                AutoSize = false,
                Font = new Font("Segoe UI", 9F),
                ForeColor = Color.FromArgb(32, 32, 32),
                Location = location ?? new Point(PagePadding, 57),
                Size = size ?? new Size(pageTitleWidth, 52)
            };
        }

        public static Label CreateFieldLabel(Point location)
        {
            return new Label
            {
                AutoSize = true,
                Font = new Font("Segoe UI", 9F),
                Location = location
            };
        }

        public static Label CreateSmallGlyph(string glyph, Point location)
        {
            Label label = new Label
            {
                AutoSize = false,
                Font = new Font("Segoe MDL2 Assets", 14F),
                ForeColor = WizardVisuals.GetWindowsAccentColor(),
                Location = location,
                Size = new Size(24, 24),
                Text = glyph,
                TextAlign = ContentAlignment.MiddleCenter
            };
            label.Font = new Font(WizardVisuals.GlyphFontFamily, label.Font.SizeInPoints);
            return label;
        }

        public static int ShowPage(Panel[] pages, int requestedPage, Control headerIcon)
        {
            if (pages == null || pages.Length == 0)
            {
                throw new ArgumentException("At least one wizard page is required.", nameof(pages));
            }

            int pageIndex = Math.Max(0, Math.Min(pages.Length - 1, requestedPage));
            for (int index = 0; index < pages.Length; index++)
            {
                pages[index].Visible = index == pageIndex;
            }
            pages[pageIndex].BringToFront();
            headerIcon?.BringToFront();
            return pageIndex;
        }
    }
}
