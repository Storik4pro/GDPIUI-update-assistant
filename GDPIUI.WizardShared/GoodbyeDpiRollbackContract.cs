using System;
using System.IO;
using System.Security;
using System.Text;

namespace GDPIUI.WizardShared
{
    public enum GoodbyeDpiRestoreMode
    {
        Msi,
        Portable
    }

    public sealed class GoodbyeDpiRollbackContract
    {
        public GoodbyeDpiRestoreMode Mode { get; set; }
        public string DestinationPath { get; set; }
    }

    public static class GoodbyeDpiRollbackContractFile
    {
        public const string FileName = "GDPIUI-Rollback.dat";
        private const string Header = "GDPIUI-ROLLBACK/1";
        private const int MaximumContractBytes = 4096;
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        public static string Serialize(GoodbyeDpiRestoreMode mode, string destinationPath)
        {
            if (string.IsNullOrWhiteSpace(destinationPath))
            {
                throw new ArgumentException("A rollback destination is required.", nameof(destinationPath));
            }
            if (mode != GoodbyeDpiRestoreMode.Msi
                && mode != GoodbyeDpiRestoreMode.Portable)
            {
                throw new ArgumentOutOfRangeException(nameof(mode));
            }

            string normalizedDestination = NormalizeDestinationPath(destinationPath);
            string encodedDestination = Convert.ToBase64String(
                StrictUtf8.GetBytes(normalizedDestination));
            return Header + "\n"
                + "Mode=" + (mode == GoodbyeDpiRestoreMode.Msi ? "MSI" : "Portable") + "\n"
                + "Destination=" + encodedDestination + "\n";
        }

        public static bool TryReadFromBackup(
            string backupDirectory,
            out GoodbyeDpiRollbackContract contract)
        {
            contract = null;
            if (string.IsNullOrWhiteSpace(backupDirectory))
            {
                return false;
            }

            string backup = Path.GetFullPath(backupDirectory);
            string contractPath = Path.Combine(backup, FileName);
            if (!File.Exists(contractPath))
            {
                return false;
            }
            if ((File.GetAttributes(contractPath) & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException("The rollback contract must not be a reparse point.");
            }

            byte[] bytes;
            using (FileStream stream = new FileStream(
                contractPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                4096,
                FileOptions.SequentialScan))
            {
                if (stream.Length <= 0 || stream.Length > MaximumContractBytes)
                {
                    throw new InvalidDataException("The rollback contract has an invalid size.");
                }
                bytes = new byte[(int)stream.Length];
                int offset = 0;
                while (offset < bytes.Length)
                {
                    int read = stream.Read(bytes, offset, bytes.Length - offset);
                    if (read <= 0)
                    {
                        throw new EndOfStreamException("The rollback contract is incomplete.");
                    }
                    offset += read;
                }
            }

            string[] lines = StrictUtf8.GetString(bytes)
                .Replace("\r\n", "\n")
                .Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length != 3 || !string.Equals(lines[0], Header, StringComparison.Ordinal))
            {
                throw new InvalidDataException("The rollback contract format is not supported.");
            }

            const string modePrefix = "Mode=";
            const string destinationPrefix = "Destination=";
            if (!lines[1].StartsWith(modePrefix, StringComparison.Ordinal)
                || !lines[2].StartsWith(destinationPrefix, StringComparison.Ordinal))
            {
                throw new InvalidDataException("The rollback contract fields are invalid.");
            }

            GoodbyeDpiRestoreMode mode;
            string modeValue = lines[1].Substring(modePrefix.Length);
            if (string.Equals(modeValue, "MSI", StringComparison.Ordinal))
            {
                mode = GoodbyeDpiRestoreMode.Msi;
            }
            else if (string.Equals(modeValue, "Portable", StringComparison.Ordinal))
            {
                mode = GoodbyeDpiRestoreMode.Portable;
            }
            else
            {
                throw new InvalidDataException("The rollback mode is invalid.");
            }

            string destination;
            try
            {
                byte[] destinationBytes = Convert.FromBase64String(
                    lines[2].Substring(destinationPrefix.Length));
                destination = StrictUtf8.GetString(destinationBytes);
            }
            catch (Exception exception) when (
                exception is FormatException
                || exception is DecoderFallbackException)
            {
                throw new InvalidDataException("The rollback destination is invalid.", exception);
            }
            if (string.IsNullOrWhiteSpace(destination)
                || destination.IndexOf('\0') >= 0)
            {
                throw new InvalidDataException("The rollback destination is empty.");
            }

            contract = new GoodbyeDpiRollbackContract
            {
                Mode = mode,
                DestinationPath = NormalizeDestinationPath(destination)
            };
            return true;
        }

        private static string NormalizeDestinationPath(string path)
        {
            string suppliedRoot = string.IsNullOrWhiteSpace(path)
                ? null
                : Path.GetPathRoot(path);
            if (string.IsNullOrWhiteSpace(path)
                || !Path.IsPathRooted(path)
                || string.IsNullOrWhiteSpace(suppliedRoot)
                || suppliedRoot.EndsWith(":", StringComparison.Ordinal)
                || suppliedRoot.Length == 1)
            {
                throw new InvalidDataException("The rollback destination must be an absolute path.");
            }
            try
            {
                string fullPath = Path.GetFullPath(path);
                string root = Path.GetPathRoot(fullPath);
                return string.Equals(fullPath, root, StringComparison.OrdinalIgnoreCase)
                    ? fullPath
                    : fullPath.TrimEnd(
                        Path.DirectorySeparatorChar,
                        Path.AltDirectorySeparatorChar);
            }
            catch (Exception exception) when (
                exception is ArgumentException
                || exception is NotSupportedException
                || exception is PathTooLongException
                || exception is SecurityException)
            {
                throw new InvalidDataException("The rollback destination path is invalid.", exception);
            }
        }
    }
}
