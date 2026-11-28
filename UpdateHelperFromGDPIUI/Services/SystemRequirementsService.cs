using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using UpdateHelperFromGDPIUI.Models;

namespace UpdateHelperFromGDPIUI.Services
{
    internal sealed class SystemRequirementsService
    {
        public const int MinimumWindowsBuild = 17763;
        public const int MinimumDotNetFrameworkRelease = 461808;
        public const long MinimumFreeDiskSpaceBytes = 1024L * 1024L * 1024L;

        public SystemRequirementsReport Check()
        {
            Version windowsVersion = GetWindowsVersion();
            string runtimeIdentifier = GetRuntimeIdentifier();
            int frameworkRelease = GetDotNetFrameworkRelease();
            List<Version> desktopVersions = GetInstalledDesktopRuntimeVersions(runtimeIdentifier);
            Version installedEight = desktopVersions.Where(version => version.Major == 8).OrderByDescending(version => version).FirstOrDefault();

            bool windowsSupported = windowsVersion != null
                && windowsVersion.Major >= 10
                && windowsVersion.Build >= MinimumWindowsBuild;
            bool frameworkSupported = frameworkRelease >= MinimumDotNetFrameworkRelease;
            bool architectureSupported = runtimeIdentifier == "win-x64" || runtimeIdentifier == "win-arm64" || runtimeIdentifier == "win-x86";

            SystemRequirementsReport report = new SystemRequirementsReport
            {
                RuntimeIdentifier = runtimeIdentifier,
                OperatingSystem = new RequirementCheck
                {
                    State = windowsSupported && architectureSupported ? RequirementState.Ready : RequirementState.Unsupported,
                    DetectedVersion = windowsVersion == null ? null : windowsVersion.ToString(),
                    RequiredVersion = "10.0." + MinimumWindowsBuild + ".0",
                    Details = architectureSupported ? runtimeIdentifier : "unsupported-architecture"
                },
                DotNetFramework = new RequirementCheck
                {
                    State = frameworkSupported ? RequirementState.Ready : RequirementState.Missing,
                    DetectedVersion = frameworkRelease <= 0 ? null : GetFrameworkVersionName(frameworkRelease),
                    RequiredVersion = "4.7.2",
                    Details = frameworkRelease <= 0 ? null : frameworkRelease.ToString()
                },
                DotNetDesktopRuntime = new RequirementCheck
                {
                    State = installedEight == null ? RequirementState.Missing : RequirementState.Ready,
                    DetectedVersion = installedEight == null ? null : installedEight.ToString(),
                    RequiredVersion = "8.0",
                    Details = runtimeIdentifier
                },
                DiskSpace = GetDiskSpaceRequirement(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData))
            };

            report.InstalledDesktopRuntimeVersions.AddRange(desktopVersions.Select(version => version.ToString()));
            return report;
        }

        internal static void EnsureMinimumDiskSpace(string path)
        {
            RequirementCheck check = GetDiskSpaceRequirement(path);
            if (check.State != RequirementState.Ready)
            {
                throw new IOException(
                    "At least " + check.RequiredVersion
                    + " of free disk space is required on "
                    + (check.Details ?? path) + ".");
            }
        }

        private static RequirementCheck GetDiskSpaceRequirement(string path)
        {
            try
            {
                string fullPath = Path.GetFullPath(path);
                string root = Path.GetPathRoot(fullPath);
                if (string.IsNullOrWhiteSpace(root))
                {
                    throw new IOException("The LOCALAPPDATA volume could not be resolved.");
                }

                DriveInfo drive = new DriveInfo(root);
                long available = drive.AvailableFreeSpace;
                return new RequirementCheck
                {
                    State = available >= MinimumFreeDiskSpaceBytes
                        ? RequirementState.Ready
                        : RequirementState.Insufficient,
                    DetectedVersion = FormatDiskSpace(available),
                    RequiredVersion = FormatDiskSpace(MinimumFreeDiskSpaceBytes),
                    Details = drive.Name
                };
            }
            catch (Exception exception) when (
                exception is ArgumentException
                || exception is IOException
                || exception is UnauthorizedAccessException)
            {
                return new RequirementCheck
                {
                    State = RequirementState.Unknown,
                    DetectedVersion = null,
                    RequiredVersion = FormatDiskSpace(MinimumFreeDiskSpaceBytes),
                    Details = path
                };
            }
        }

        private static string FormatDiskSpace(long bytes)
        {
            double gibibytes = Math.Max(0, bytes) / (1024d * 1024d * 1024d);
            return gibibytes.ToString("0.##", CultureInfo.InvariantCulture) + " GB";
        }

        private static Version GetWindowsVersion()
        {
            OSVERSIONINFOEX versionInfo = new OSVERSIONINFOEX
            {
                Size = Marshal.SizeOf(typeof(OSVERSIONINFOEX))
            };
            try
            {
                if (RtlGetVersion(ref versionInfo) == 0)
                {
                    return new Version(versionInfo.MajorVersion, versionInfo.MinorVersion, versionInfo.BuildNumber, 0);
                }
            }
            catch (DllNotFoundException)
            {
            }
            catch (EntryPointNotFoundException)
            {
            }

            return Environment.OSVersion.Version;
        }

        private static string GetRuntimeIdentifier()
        {
            try
            {
                SYSTEM_INFO systemInfo;
                GetNativeSystemInfo(out systemInfo);
                if (systemInfo.ProcessorArchitecture == 12)
                {
                    return "win-arm64";
                }
                if (systemInfo.ProcessorArchitecture == 9)
                {
                    return "win-x64";
                }
                if (systemInfo.ProcessorArchitecture == 0)
                {
                    return "win-x86";
                }
            }
            catch (DllNotFoundException)
            {
            }
            catch (EntryPointNotFoundException)
            {
            }

            return Environment.Is64BitOperatingSystem ? "win-x64" : "win-x86";
        }

        private static int GetDotNetFrameworkRelease()
        {
            int highestRelease = 0;
            foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using (RegistryKey localMachine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                    using (RegistryKey full = localMachine.OpenSubKey(@"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full"))
                    {
                        object value = full == null ? null : full.GetValue("Release");
                        int release;
                        if (value != null && int.TryParse(value.ToString(), out release))
                        {
                            highestRelease = Math.Max(highestRelease, release);
                        }
                    }
                }
                catch (UnauthorizedAccessException)
                {
                }
                catch (IOException)
                {
                }
            }

            return highestRelease;
        }

        private static List<Version> GetInstalledDesktopRuntimeVersions(string runtimeIdentifier)
        {
            HashSet<string> installLocations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string architecture = runtimeIdentifier.StartsWith("win-", StringComparison.Ordinal)
                ? runtimeIdentifier.Substring(4)
                : runtimeIdentifier;

            AddRegisteredDotNetLocations(installLocations, architecture);
            AddStandardDotNetLocation(installLocations, Environment.GetEnvironmentVariable("ProgramW6432"));
            AddStandardDotNetLocation(installLocations, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
            if (runtimeIdentifier == "win-x86")
            {
                AddStandardDotNetLocation(
                    installLocations, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
            }
            return FindDesktopRuntimeVersions(installLocations);
        }

        private static void AddRegisteredDotNetLocations(ISet<string> locations, string architecture)
        {
            AddRegisteredDotNetLocation(locations, architecture, RegistryView.Registry64);
            AddRegisteredDotNetLocation(locations, architecture, RegistryView.Registry32);
        }

        private static void AddRegisteredDotNetLocation(ISet<string> locations, string architecture, RegistryView view)
        {
            try
            {
                using (RegistryKey root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                using (RegistryKey key = root.OpenSubKey(Path.Combine(
                    @"SOFTWARE\dotnet\Setup\InstalledVersions", architecture)))
                {
                    string location = key == null ? null : key.GetValue("InstallLocation") as string;
                    if (!string.IsNullOrWhiteSpace(location))
                    {
                        locations.Add(Path.GetFullPath(location));
                    }
                }
            }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
            catch (ArgumentException) { }
        }

        private static void AddStandardDotNetLocation(ISet<string> locations, string programFiles)
        {
            if (string.IsNullOrWhiteSpace(programFiles))
            {
                return;
            }

            try
            {
                locations.Add(Path.GetFullPath(Path.Combine(programFiles, "dotnet")));
            }
            catch (ArgumentException)
            {
            }
        }

        private static List<Version> FindDesktopRuntimeVersions(IEnumerable<string> locations)
        {
            List<Version> versions = new List<Version>();
            foreach (string location in locations)
            {
                string sharedPath = Path.Combine(location, "shared", "Microsoft.WindowsDesktop.App");
                if (Directory.Exists(sharedPath))
                {
                    AddDesktopRuntimeVersions(versions, sharedPath);
                }
            }

            return versions.Distinct().OrderByDescending(version => version).ToList();
        }

        private static void AddDesktopRuntimeVersions(ICollection<Version> versions, string sharedPath)
        {
            try
            {
                foreach (string versionPath in Directory.EnumerateDirectories(sharedPath))
                {
                    Version version;
                    if (Version.TryParse(Path.GetFileName(versionPath), out version)
                        && File.Exists(Path.Combine(versionPath, "Microsoft.WindowsDesktop.App.deps.json")))
                    {
                        versions.Add(version);
                    }
                }
            }
            catch (UnauthorizedAccessException)
            {
            }
            catch (IOException)
            {
            }
        }

        private static string GetFrameworkVersionName(int release)
        {
            if (release >= 533320) return "4.8.1 or later";
            if (release >= 528040) return "4.8";
            if (release >= 461808) return "4.7.2";
            if (release >= 461308) return "4.7.1";
            if (release >= 460798) return "4.7";
            return "Release " + release;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct OSVERSIONINFOEX
        {
            public int Size;
            public int MajorVersion;
            public int MinorVersion;
            public int BuildNumber;
            public int PlatformId;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string CsdVersion;
            public ushort ServicePackMajor;
            public ushort ServicePackMinor;
            public ushort SuiteMask;
            public byte ProductType;
            public byte Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SYSTEM_INFO
        {
            public ushort ProcessorArchitecture;
            public ushort Reserved;
            public uint PageSize;
            public IntPtr MinimumApplicationAddress;
            public IntPtr MaximumApplicationAddress;
            public IntPtr ActiveProcessorMask;
            public uint NumberOfProcessors;
            public uint ProcessorType;
            public uint AllocationGranularity;
            public ushort ProcessorLevel;
            public ushort ProcessorRevision;
        }

        [DllImport("ntdll.dll", CharSet = CharSet.Unicode)]
        private static extern int RtlGetVersion(ref OSVERSIONINFOEX versionInfo);

        [DllImport("kernel32.dll")]
        private static extern void GetNativeSystemInfo(out SYSTEM_INFO systemInfo);
    }
}
