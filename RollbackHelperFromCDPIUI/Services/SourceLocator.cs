using System;
using System.IO;

namespace RollbackHelperFromCDPIUI.Services
{
    internal static class SourceLocator
    {
        internal static string FindInitialBackup(string[] arguments)
        {
            string value;
            if (TryReadArgument(arguments, "--backup-path", out value))
            {
                return NormalizeBackupSelection(value);
            }
            if (TryReadArgument(arguments, "--cdpiui-path", out value))
            {
                return string.IsNullOrWhiteSpace(value)
                    ? string.Empty
                    : NormalizeBackupSelection(Path.Combine(value, ".old"));
            }

            string applicationDirectory = Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (IsBackupDirectory(applicationDirectory))
            {
                return applicationDirectory;
            }
            string applicationBackup = Path.Combine(applicationDirectory, ".old");
            if (Directory.Exists(applicationBackup))
            {
                return Path.GetFullPath(applicationBackup);
            }
            string currentDirectory = Path.GetFullPath(Environment.CurrentDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (IsBackupDirectory(currentDirectory))
            {
                return currentDirectory;
            }
            string currentBackup = Path.Combine(currentDirectory, ".old");
            return Directory.Exists(currentBackup) ? Path.GetFullPath(currentBackup) : string.Empty;
        }

        private static bool IsBackupDirectory(string path)
        {
            return Directory.Exists(path)
                && string.Equals(
                    Path.GetFileName(path),
                    ".old",
                    StringComparison.OrdinalIgnoreCase);
        }

        internal static string NormalizeBackupSelection(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return string.Empty;
            }
            string fullPath = Path.GetFullPath(path.Trim());
            if (string.Equals(Path.GetFileName(fullPath), ".old", StringComparison.OrdinalIgnoreCase))
            {
                return fullPath;
            }
            string child = Path.Combine(fullPath, ".old");
            return Directory.Exists(child) ? child : fullPath;
        }

        private static bool TryReadArgument(string[] arguments, string name, out string value)
        {
            value = null;
            if (arguments == null)
            {
                return false;
            }
            for (int index = 0; index < arguments.Length; index++)
            {
                string argument = arguments[index];
                if (string.Equals(argument, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = index + 1 < arguments.Length ? arguments[index + 1] : string.Empty;
                    return true;
                }
                string prefix = name + "=";
                if (argument != null && argument.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    value = argument.Substring(prefix.Length);
                    return true;
                }
            }
            return false;
        }
    }
}
