using System;
using System.Collections.Generic;
using System.IO;

namespace UpdateHelperFromGDPIUI.Services
{
    internal static class SourceLocator
    {
        public static string FindInitialSource(string[] arguments)
        {
            string goodbyeDpiSource;
            if (TryGetGoodbyeDpiPath(arguments, out goodbyeDpiSource))
            {
                return NormalizeExplicitSource(goodbyeDpiSource);
            }

            string commandLineSource = ReadSourceArgument(arguments);
            if (GoodbyeDpiScanner.LooksLikeSource(commandLineSource))
            {
                return Path.GetFullPath(commandLineSource);
            }

            List<string> candidates = new List<string>();
            AddCandidate(candidates, AppDomain.CurrentDomain.BaseDirectory);
            AddCandidate(candidates, Environment.CurrentDirectory);

            string baseParent = TryGetParent(AppDomain.CurrentDomain.BaseDirectory);
            AddCandidate(candidates, baseParent);
            AddCandidate(candidates, TryGetParent(baseParent));

            foreach (string candidate in candidates)
            {
                if (GoodbyeDpiScanner.LooksLikeSource(candidate))
                {
                    return Path.GetFullPath(candidate);
                }
            }

            return string.Empty;
        }

        public static bool TryGetGoodbyeDpiPath(string[] arguments, out string path)
        {
            path = null;
            if (arguments == null)
            {
                return false;
            }

            for (int index = 0; index < arguments.Length; index++)
            {
                string argument = arguments[index];
                if (string.Equals(
                    argument,
                    "--goodbyedpi-path",
                    StringComparison.OrdinalIgnoreCase))
                {
                    path = index + 1 < arguments.Length &&
                        !string.IsNullOrWhiteSpace(arguments[index + 1]) &&
                        !arguments[index + 1].StartsWith("--", StringComparison.Ordinal)
                        ? arguments[index + 1]
                        : string.Empty;
                    return true;
                }

                const string prefix = "--goodbyedpi-path=";
                if (argument != null &&
                    argument.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    path = argument.Substring(prefix.Length).Trim('"');
                    return true;
                }
            }

            return false;
        }

        private static string NormalizeExplicitSource(string path)
        {
            string candidate = (path ?? string.Empty).Trim().Trim('"');
            try
            {
                if (File.Exists(candidate))
                {
                    return Path.GetDirectoryName(Path.GetFullPath(candidate)) ?? string.Empty;
                }
                return string.IsNullOrWhiteSpace(candidate)
                    ? string.Empty
                    : Path.GetFullPath(candidate);
            }
            catch
            {
                return candidate;
            }
        }

        private static string ReadSourceArgument(string[] arguments)
        {
            if (arguments == null)
            {
                return null;
            }

            for (int index = 0; index < arguments.Length; index++)
            {
                string argument = arguments[index];
                if (string.Equals(argument, "--source", StringComparison.OrdinalIgnoreCase) && index + 1 < arguments.Length)
                {
                    return arguments[index + 1];
                }

                const string prefix = "--source=";
                if (argument != null && argument.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    return argument.Substring(prefix.Length).Trim('"');
                }
            }

            return null;
        }

        private static string TryGetParent(string path)
        {
            try
            {
                DirectoryInfo directory = string.IsNullOrWhiteSpace(path) ? null : Directory.GetParent(Path.GetFullPath(path));
                return directory == null ? null : directory.FullName;
            }
            catch
            {
                return null;
            }
        }

        private static void AddCandidate(ICollection<string> candidates, string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            foreach (string candidate in candidates)
            {
                if (string.Equals(candidate, path, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }

            candidates.Add(path);
        }
    }
}
