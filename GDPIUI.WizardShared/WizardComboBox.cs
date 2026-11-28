using System.ComponentModel;
using System.Drawing;
using System.Windows.Forms;

namespace GDPIUI.WizardShared
{
    public sealed class WizardComboBox : ComboBox
    {
        private StringAlignment _textAlign = StringAlignment.Near;
        private int _textYOffset;

        public WizardComboBox()
        {
            Font = new Font("Segoe UI", 9F);
            DrawMode = DrawMode.OwnerDrawFixed;
            DropDownStyle = ComboBoxStyle.DropDownList;
            DrawItem += ComboBox_DrawItem;
        }

        [Description("String alignment used to draw each item.")]
        [Category("Appearance")]
        [DefaultValue(typeof(StringAlignment), "Near")]
        public StringAlignment TextAlign
        {
            get { return _textAlign; }
            set { _textAlign = value; }
        }

        [Description("Vertical text offset in pixels.")]
        [Category("Appearance")]
        [DefaultValue(0)]
        public int TextYOffset
        {
            get { return _textYOffset; }
            set { _textYOffset = value; }
        }

        private void ComboBox_DrawItem(object sender, DrawItemEventArgs e)
        {
            e.DrawBackground();
            if (e.Index < 0 || e.Index >= Items.Count)
            {
                return;
            }

            Color textColor = (e.State & DrawItemState.Selected) == DrawItemState.Selected
                ? SystemColors.HighlightText
                : ForeColor;
            using (StringFormat format = new StringFormat
            {
                Alignment = _textAlign,
                LineAlignment = StringAlignment.Center
            })
            using (Brush brush = new SolidBrush(textColor))
            {
                RectangleF bounds = new RectangleF(
                    e.Bounds.X,
                    e.Bounds.Y + _textYOffset,
                    e.Bounds.Width,
                    e.Bounds.Height);
                e.Graphics.DrawString(Items[e.Index].ToString(), Font, brush, bounds, format);
            }

            e.DrawFocusRectangle();
        }
    }
}
