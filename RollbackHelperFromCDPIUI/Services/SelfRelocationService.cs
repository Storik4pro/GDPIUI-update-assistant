using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace RollbackHelperFromCDPIUI.Services
{
    internal static class SelfRelocationService
    {
        private const string RelocatedArgument = "--relocated-runner";
        private const int MoveFileDelayUntilReboot = 0x00000004;

        internal static bool TryRelocate(string[] arguments)
        {
            if (HasArgument(arguments, RelocatedArgument))
            {
                return false;
            }

            string backup = SourceLocator.FindInitialBackup(arguments);
            string executable = Path.GetFullPath(
                Process.GetCurrentProcess().MainModule.FileName);
            if (string.IsNullOrWhiteSpace(backup)
                || !IsSameOrDescendant(executable, backup))
            {
                return false;
            }

            string runnerRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "GDPIUI-Rollback",
                "Runner");
            EnsureSafeRoot(runnerRoot);
            CleanupOldRunners(runnerRoot);

            string runnerDirectory = Path.Combine(
                runnerRoot,
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(runnerDirectory);
            ProtectDirectory(runnerDirectory);

            string relocatedExecutable = Path.Combine(
                runnerDirectory,
                "GDPIUI-Rollback.exe");
            File.Copy(executable, relocatedExecutable, false);
            string sourceConfig = executable + ".config";
            if (File.Exists(sourceConfig))
            {
                File.Copy(
                    sourceConfig,
                    relocatedExecutable + ".config",
                    false);
            }

            List<string> forwardedArguments = new List<string>
            {
                RelocatedArgument,
                "--backup-path",
                Path.GetFullPath(backup)
            };
            if (arguments != null)
            {
                for (int index = 1; index < arguments.Length; index++)
                {
                    string argument = arguments[index];
                    if (!string.Equals(
                        argument,
                        RelocatedArgument,
                        StringComparison.OrdinalIgnoreCase))
                    {
                        forwardedArguments.Add(argument);
                    }
                }
            }

            Process process = Process.Start(new ProcessStartInfo
            {
                FileName = relocatedExecutable,
                Arguments = JoinArguments(forwardedArguments),
                WorkingDirectory = runnerDirectory,
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Normal
            });
            if (process == null)
            {
                throw new InvalidOperationException(
                    "The rollback assistant could not be restarted outside the backup directory.");
            }
            process.Dispose();
            FileLogService.Info(
                "Self relocation",
                "Restarted from a protected runner directory. Backup=" + backup
                + "; Runner=" + relocatedExecutable);
            return true;
        }

        internal static void ScheduleCurrentRunnerCleanup(string[] arguments)
        {
            if (!HasArgument(arguments, RelocatedArgument))
            {
                return;
            }
            try
            {
                string executable = Path.GetFullPath(
                    Process.GetCurrentProcess().MainModule.FileName);
                string directory = Path.GetDirectoryName(executable);
                string config = executable + ".config";
                if (File.Exists(config))
                {
                    File.SetAttributes(config, FileAttributes.Normal);
                    File.Delete(config);
                }
                MoveFileEx(executable, null, MoveFileDelayUntilReboot);
                MoveFileEx(directory, null, MoveFileDelayUntilReboot);
            }
            catch (Exception exception)
            {
                FileLogService.Warning(
                    "Self relocation",
                    "Could not schedule runner cleanup: " + exception.Message);
            }
        }

        private static void EnsureSafeRoot(string runnerRoot)
        {
            string parent = Path.GetDirectoryName(runnerRoot);
            Directory.CreateDirectory(parent);
            if ((File.GetAttributes(parent) & FileAttributes.ReparsePoint) != 0
                || (Directory.Exists(runnerRoot)
                    && (File.GetAttributes(runnerRoot) & FileAttributes.ReparsePoint) != 0))
            {
                throw new InvalidOperationException(
                    "The rollback runner path must not contain a reparse point.");
            }
            Directory.CreateDirectory(runnerRoot);
        }

        private static void ProtectDirectory(string directory)
        {
            SecurityIdentifier user = WindowsIdentity.GetCurrent().User;
            if (user == null)
            {
                throw new InvalidOperationException(
                    "The current Windows identity is unavailable.");
            }
            DirectorySecurity security = new DirectorySecurity();
            security.SetAccessRuleProtection(true, false);
            security.AddAccessRule(new FileSystemAccessRule(
                user,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            Directory.SetAccessControl(directory, security);
        }

        private static void CleanupOldRunners(string runnerRoot)
        {
            foreach (string directory in Directory.EnumerateDirectories(
                runnerRoot,
                "*",
                SearchOption.TopDirectoryOnly))
            {
                try
                {
                    if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) == 0)
                    {
                        DeleteDirectoryTree(directory);
                    }
                }
                catch
                {
                }
            }
        }

        private static void DeleteDirectoryTree(string root)
        {
            Stack<DirectoryTraversalEntry> pending = new Stack<DirectoryTraversalEntry>();
            pending.Push(new DirectoryTraversalEntry(root, false));
            while (pending.Count > 0)
            {
                DirectoryTraversalEntry current = pending.Pop();
                if (current.Visited)
                {
                    Directory.Delete(current.Path, false);
                    continue;
                }

                FileAttributes directoryAttributes = File.GetAttributes(current.Path);
                if ((directoryAttributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw new InvalidDataException(
                        "Refusing to remove a reparse-point runner directory.");
                }
                pending.Push(new DirectoryTraversalEntry(current.Path, true));
                foreach (string entry in Directory.EnumerateFileSystemEntries(current.Path))
                {
                    FileAttributes attributes = File.GetAttributes(entry);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        throw new InvalidDataException(
                            "Refusing to remove a reparse point from the runner directory.");
                    }
                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        pending.Push(new DirectoryTraversalEntry(entry, false));
                        continue;
                    }
                    File.SetAttributes(entry, FileAttributes.Normal);
                    File.Delete(entry);
                }
            }
        }

        private static bool HasArgument(string[] arguments, string name)
        {
            if (arguments == null)
            {
                return false;
            }
            foreach (string argument in arguments)
            {
                if (string.Equals(argument, name, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsSameOrDescendant(string candidate, string parent)
        {
            string normalizedCandidate = Path.GetFullPath(candidate);
            string normalizedParent = Path.GetFullPath(parent).TrimEnd(
                Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar);
            if (string.Equals(
                normalizedCandidate,
                normalizedParent,
                StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            return normalizedCandidate.StartsWith(
                normalizedParent + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase);
        }

        private static string JoinArguments(IEnumerable<string> arguments)
        {
            StringBuilder builder = new StringBuilder();
            foreach (string argument in arguments)
            {
                if (builder.Length > 0)
                {
                    builder.Append(' ');
                }
                builder.Append(QuoteArgument(argument ?? string.Empty));
            }
            return builder.ToString();
        }

        private static string QuoteArgument(string value)
        {
            StringBuilder builder = new StringBuilder();
            builder.Append('"');
            int backslashes = 0;
            foreach (char character in value)
            {
                if (character == '\\')
                {
                    backslashes++;
                    continue;
                }
                if (character == '"')
                {
                    builder.Append('\\', backslashes * 2 + 1);
                    builder.Append('"');
                    backslashes = 0;
                    continue;
                }
                builder.Append('\\', backslashes);
                backslashes = 0;
                builder.Append(character);
            }
            builder.Append('\\', backslashes * 2);
            builder.Append('"');
            return builder.ToString();
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool MoveFileEx(
            string existingFileName,
            string newFileName,
            int flags);

        private sealed class DirectoryTraversalEntry
        {
            public DirectoryTraversalEntry(string path, bool visited)
            {
                Path = path;
                Visited = visited;
            }

            public string Path { get; private set; }
            public bool Visited { get; private set; }
        }
    }
}
