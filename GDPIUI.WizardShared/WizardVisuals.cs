using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace GDPIUI.WizardShared
{
    public static class WizardVisuals
    {
        public static string GlyphFontFamily
        {
            get { return IsOsSupportedNewGlyph() ? "Segoe Fluent Icons" : "Segoe MDL2 Assets"; }
        }

        public static bool IsOsSupportedNewGlyph()
        {
            return CompareSystemVersion("10.0.22000.194");
        }

        public static Icon GetIconFromResource(Assembly assembly, string resourceKey)
        {
            if (assembly == null)
            {
                throw new ArgumentNullException(nameof(assembly));
            }
            using (Stream resource = assembly.GetManifestResourceStream(resourceKey))
            {
                if (resource == null)
                {
                    return null;
                }
                using (Icon icon = new Icon(resource))
                {
                    return (Icon)icon.Clone();
                }
            }
        }

        public static Bitmap GetBitmapFromResource(Assembly assembly, string resourceKey)
        {
            using (Icon icon = GetIconFromResource(assembly, resourceKey))
            {
                return icon == null ? null : icon.ToBitmap();
            }
        }

        public static PictureBox CreateHeaderIcon(Assembly assembly, string resourceKey)
        {
            return new PictureBox
            {
                Image = GetBitmapFromResource(assembly, resourceKey),
                Location = new Point(533, 25),
                Size = new Size(WizardControlFactory.HeaderIconSize, WizardControlFactory.HeaderIconSize),
                SizeMode = PictureBoxSizeMode.Zoom
            };
        }

        public static Color GetWindowsAccentColor()
        {
            try
            {
                if (CompareSystemVersion("10.0.0.0"))
                {
                    DwmColorizationColors colors = new DwmColorizationColors();
                    DwmGetColorizationParameters(ref colors);
                    return Color.FromArgb(
                        255,
                        (byte)((colors.ColorizationColor >> 16) & 0xff),
                        (byte)((colors.ColorizationColor >> 8) & 0xff),
                        (byte)(colors.ColorizationColor & 0xff));
                }
            }
            catch (DllNotFoundException)
            {
            }
            catch (EntryPointNotFoundException)
            {
            }
            catch (ExternalException)
            {
            }

            return Color.FromArgb(0, 120, 215);
        }

        private static bool CompareSystemVersion(string version)
        {
            Version current = Environment.OSVersion.Version;
            Debug.WriteLine(current);
            return current >= new Version(version);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DwmColorizationColors
        {
            public uint ColorizationColor;
            public uint ColorizationAfterglow;
            public uint ColorizationColorBalance;
            public uint ColorizationAfterglowBalance;
            public uint ColorizationBlurBalance;
            public uint ColorizationGlassReflectionIntensity;
            public uint ColorizationOpaqueBlend;
        }

        [DllImport("dwmapi.dll", EntryPoint = "#127")]
        private static extern void DwmGetColorizationParameters(ref DwmColorizationColors colors);
    }
}
