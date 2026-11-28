using System;
using System.Collections.Generic;

namespace UpdateHelperFromGDPIUI.Models
{
    internal enum RequirementState
    {
        Ready,
        Missing,
        Insufficient,
        Unsupported,
        Unknown
    }

    internal sealed class RequirementCheck
    {
        public RequirementState State { get; set; }
        public string DetectedVersion { get; set; }
        public string RequiredVersion { get; set; }
        public string Details { get; set; }
    }

    internal sealed class SystemRequirementsReport
    {
        public SystemRequirementsReport()
        {
            InstalledDesktopRuntimeVersions = new List<string>();
        }

        public RequirementCheck OperatingSystem { get; set; }
        public RequirementCheck DotNetFramework { get; set; }
        public RequirementCheck DotNetDesktopRuntime { get; set; }
        public RequirementCheck DiskSpace { get; set; }
        public string RuntimeIdentifier { get; set; }
        public List<string> InstalledDesktopRuntimeVersions { get; private set; }

        public bool CanInstallPrerequisites
        {
            get
            {
                return OperatingSystem != null
                    && OperatingSystem.State == RequirementState.Ready
                    && DotNetFramework != null
                    && (DotNetFramework.State == RequirementState.Ready
                        || DotNetFramework.State == RequirementState.Missing)
                    && DiskSpace != null
                    && DiskSpace.State == RequirementState.Ready
                    && DotNetDesktopRuntime != null
                    && (DotNetDesktopRuntime.State == RequirementState.Ready
                        || DotNetDesktopRuntime.State == RequirementState.Missing);
            }
        }

        public bool IsReady
        {
            get
            {
                return CanInstallPrerequisites
                    && DotNetFramework.State == RequirementState.Ready
                    && DotNetDesktopRuntime != null
                    && DotNetDesktopRuntime.State == RequirementState.Ready;
            }
        }

        public bool HasInstallablePrerequisites
        {
            get
            {
                return CanInstallPrerequisites
                    && (DotNetFramework.State == RequirementState.Missing
                        || DotNetDesktopRuntime.State == RequirementState.Missing);
            }
        }

        public bool HasBlockingIssues
        {
            get { return !IsReady && !HasInstallablePrerequisites; }
        }
    }

    internal sealed class RuntimeInstallerAsset
    {
        public string ReleaseVersion { get; set; }
        public string RuntimeIdentifier { get; set; }
        public string FileName { get; set; }
        public Uri DownloadUri { get; set; }
        public string Sha512 { get; set; }
    }

    internal sealed class PrerequisiteProgress
    {
        public string Stage { get; set; }
        public string Details { get; set; }
        public long BytesReceived { get; set; }
        public long? TotalBytes { get; set; }
    }

    internal sealed class PrerequisiteInstallationResult
    {
        public bool Success { get; set; }
        public bool RestartRequired { get; set; }
        public int ExitCode { get; set; }
        public string InstalledVersion { get; set; }
    }
}
