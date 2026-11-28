using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace UpdateHelperFromGDPIUI.Services
{
    internal static class MsiPackageInspector
    {
        private const uint ErrorSuccess = 0;
        private const uint ErrorMoreData = 234;
        private const string ExpectedUpgradeCode = "{AB14590E-0D10-416F-9A0E-07E63074B603}";

        public static void Validate(string msiPath, string releaseVersion)
        {
            ValidateCompoundFileHeader(msiPath);
            IntPtr database;
            uint result = MsiOpenDatabase(msiPath, IntPtr.Zero, out database);
            if (result != ErrorSuccess)
            {
                throw new InvalidDataException("The CDPIUI MSI database could not be opened. Error " + result + ".");
            }
            try
            {
#if DEBUG == false
                string productName = ReadProperty(database, "ProductName");
                string manufacturer = ReadProperty(database, "Manufacturer");
                string packageVersion = ReadProperty(database, "ProductVersion");
                string upgradeCode = ReadProperty(database, "UpgradeCode");
                if (productName != "CDPI UI"
                    || manufacturer != "Storik4"
                    || !string.Equals(upgradeCode, ExpectedUpgradeCode, StringComparison.OrdinalIgnoreCase)
                    || !VersionsMatch(packageVersion, releaseVersion))
                {
                    throw new InvalidDataException("The MSI package identity does not match the CDPIUI release.");
                }
#endif
            }
            finally
            {
                MsiCloseHandle(database);
            }
        }

        public static string FindInstalledDirectory()
        {
            for (uint index = 0; ; index++)
            {
                StringBuilder productCode = new StringBuilder(39);
                uint result = MsiEnumRelatedProducts(ExpectedUpgradeCode, 0, index, productCode);
                if (result == 259)
                {
                    break;
                }
                if (result != ErrorSuccess)
                {
                    continue;
                }
                string location = GetProductInfo(productCode.ToString(), "InstallLocation");
                if (!string.IsNullOrWhiteSpace(location)
                    && File.Exists(Path.Combine(location, "CDPIUI.exe")))
                {
                    return Path.GetFullPath(location);
                }
            }

            string defaultLocation = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "Storik4", "CDPI UI");
            return File.Exists(Path.Combine(defaultLocation, "CDPIUI.exe")) ? defaultLocation : null;
        }

        private static string GetProductInfo(string productCode, string propertyName)
        {
            uint capacity = 1024;
            StringBuilder value = new StringBuilder((int)capacity);
            uint result = MsiGetProductInfo(productCode, propertyName, value, ref capacity);
            return result == ErrorSuccess ? value.ToString() : null;
        }

        private static void ValidateCompoundFileHeader(string msiPath)
        {
            byte[] expected = { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 };
            using (FileStream stream = new FileStream(msiPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                for (int index = 0; index < expected.Length; index++)
                {
                    if (stream.ReadByte() != expected[index])
                    {
                        throw new InvalidDataException("The downloaded Setup.msi is not a Windows Installer database.");
                    }
                }
            }
        }

        private static bool VersionsMatch(string packageValue, string releaseValue)
        {
            Version packageVersion;
            Version releaseVersion;
            return Version.TryParse(packageValue, out packageVersion)
                && Version.TryParse(releaseValue, out releaseVersion)
                && packageVersion.Major == releaseVersion.Major
                && packageVersion.Minor == releaseVersion.Minor
                && packageVersion.Build == releaseVersion.Build;
        }

        private static string ReadProperty(IntPtr database, string propertyName)
        {
            string query = "SELECT `Value` FROM `Property` WHERE `Property`='" + propertyName + "'";
            IntPtr view;
            uint result = MsiDatabaseOpenView(database, query, out view);
            if (result != ErrorSuccess)
            {
                throw new InvalidDataException("The MSI Property table could not be read. Error " + result + ".");
            }
            try
            {
                return ExecutePropertyQuery(view, propertyName);
            }
            finally
            {
                MsiCloseHandle(view);
            }
        }

        private static string ExecutePropertyQuery(IntPtr view, string propertyName)
        {
            uint result = MsiViewExecute(view, IntPtr.Zero);
            if (result != ErrorSuccess)
            {
                throw new InvalidDataException("The MSI Property query failed. Error " + result + ".");
            }
            IntPtr record;
            result = MsiViewFetch(view, out record);
            if (result != ErrorSuccess)
            {
                throw new InvalidDataException("The MSI property is missing: " + propertyName);
            }
            try
            {
                uint capacity = 256;
                StringBuilder value = new StringBuilder((int)capacity);
                result = MsiRecordGetString(record, 1, value, ref capacity);
                if (result == ErrorMoreData)
                {
                    capacity++;
                    value = new StringBuilder((int)capacity);
                    result = MsiRecordGetString(record, 1, value, ref capacity);
                }
                if (result != ErrorSuccess)
                {
                    throw new InvalidDataException("The MSI property value could not be read. Error " + result + ".");
                }
                return value.ToString();
            }
            finally
            {
                MsiCloseHandle(record);
            }
        }

        [DllImport("msi.dll", CharSet = CharSet.Unicode)]
        private static extern uint MsiOpenDatabase(string databasePath, IntPtr persist, out IntPtr database);

        [DllImport("msi.dll", CharSet = CharSet.Unicode)]
        private static extern uint MsiDatabaseOpenView(IntPtr database, string query, out IntPtr view);

        [DllImport("msi.dll")]
        private static extern uint MsiViewExecute(IntPtr view, IntPtr record);

        [DllImport("msi.dll")]
        private static extern uint MsiViewFetch(IntPtr view, out IntPtr record);

        [DllImport("msi.dll", CharSet = CharSet.Unicode)]
        private static extern uint MsiRecordGetString(
            IntPtr record, uint field, StringBuilder value, ref uint valueLength);

        [DllImport("msi.dll")]
        private static extern uint MsiCloseHandle(IntPtr handle);

        [DllImport("msi.dll", CharSet = CharSet.Unicode)]
        private static extern uint MsiEnumRelatedProducts(
            string upgradeCode,
            uint reserved,
            uint index,
            StringBuilder productCode);

        [DllImport("msi.dll", CharSet = CharSet.Unicode)]
        private static extern uint MsiGetProductInfo(
            string productCode,
            string propertyName,
            StringBuilder value,
            ref uint valueLength);
    }
}
