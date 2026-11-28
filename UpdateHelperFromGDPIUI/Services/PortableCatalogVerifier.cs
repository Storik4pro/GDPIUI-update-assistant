using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;

namespace UpdateHelperFromGDPIUI.Services
{
    internal static class PortableCatalogVerifier
    {
        private const uint WinTrustUiNone = 2;
        private const uint WinTrustChoiceCatalog = 2;
        private const uint WinTrustCacheOnlyUrlRetrieval = 0x00001000;
        private static readonly Guid GenericVerifyV2 = new Guid(
            "00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
        private static readonly HashSet<string> TrustedCertificateThumbprints =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "03AB9EBCE1C2A66BE3974FD17AB90E0ECCDB2909"
            };

        public static async Task VerifyAsync(
            string directory,
            CancellationToken cancellationToken)
        {
            string catalogPath = Path.Combine(directory, "catalog.cat");
            if (!File.Exists(catalogPath)
                || !File.Exists(Path.Combine(directory, "CDPIUI.exe"))
                || !File.Exists(Path.Combine(directory, "CDPIUI_TrayIcon.exe")))
            {
                throw new InvalidDataException(
                    "The portable CDPIUI package is incomplete.");
            }

            using (X509Certificate2 certificate = new X509Certificate2(
                X509Certificate.CreateFromSignedFile(catalogPath)))
            {
                if (!TrustedCertificateThumbprints.Contains(certificate.Thumbprint))
                {
                    throw new InvalidDataException(
                        "The portable catalog certificate is not trusted by GDPIUI-Updater.");
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            await Task.Run(
                () => VerifyCatalogContents(catalogPath, directory, cancellationToken),
                cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
        }

        private static void VerifyCatalogContents(
            string catalogPath,
            string directory,
            CancellationToken cancellationToken)
        {
            IntPtr catalogAdmin;
            if (!CryptCATAdminAcquireContext2(
                out catalogAdmin,
                IntPtr.Zero,
                "SHA256",
                IntPtr.Zero,
                0))
            {
                throw CreateNativeFailure(
                    "The Windows catalog verification context could not be created.");
            }

            try
            {
                List<string> files = Directory.EnumerateFiles(
                    directory,
                    "*",
                    SearchOption.AllDirectories)
                    .Where(path => !string.Equals(
                        Path.GetFullPath(path),
                        Path.GetFullPath(catalogPath),
                        StringComparison.OrdinalIgnoreCase))
                    .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (files.Count == 0)
                {
                    throw new InvalidDataException(
                        "The portable CDPIUI package contains no catalog members.");
                }

                foreach (string file in files)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                    {
                        throw new InvalidDataException(
                            "A reparse point cannot be verified as a catalog member: " + file);
                    }
                    VerifyCatalogMember(catalogAdmin, catalogPath, file);
                }
            }
            finally
            {
                CryptCATAdminReleaseContext(catalogAdmin, 0);
            }
        }

        private static void VerifyCatalogMember(
            IntPtr catalogAdmin,
            string catalogPath,
            string memberPath)
        {
            using (FileStream memberStream = new FileStream(
                memberPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read))
            {
                uint hashLength = 0;
                if (!CryptCATAdminCalcHashFromFileHandle2(
                    catalogAdmin,
                    memberStream.SafeFileHandle.DangerousGetHandle(),
                    ref hashLength,
                    null,
                    0)
                    || hashLength == 0
                    || hashLength > 1024)
                {
                    throw CreateNativeFailure(
                        "The catalog hash could not be calculated for " + memberPath + ".");
                }

                byte[] hash = new byte[hashLength];
                if (!CryptCATAdminCalcHashFromFileHandle2(
                    catalogAdmin,
                    memberStream.SafeFileHandle.DangerousGetHandle(),
                    ref hashLength,
                    hash,
                    0))
                {
                    throw CreateNativeFailure(
                        "The catalog hash could not be calculated for " + memberPath + ".");
                }

                string memberTag = string.Concat(
                    hash.Take((int)hashLength)
                        .Select(value => value.ToString("X2")));
                IntPtr catalogPathPointer = IntPtr.Zero;
                IntPtr memberTagPointer = IntPtr.Zero;
                IntPtr memberPathPointer = IntPtr.Zero;
                IntPtr catalogInfoPointer = IntPtr.Zero;
                GCHandle hashHandle = default(GCHandle);
                try
                {
                    catalogPathPointer = Marshal.StringToCoTaskMemUni(catalogPath);
                    memberTagPointer = Marshal.StringToCoTaskMemUni(memberTag);
                    memberPathPointer = Marshal.StringToCoTaskMemUni(memberPath);
                    hashHandle = GCHandle.Alloc(hash, GCHandleType.Pinned);

                    WINTRUST_CATALOG_INFO catalogInfo = new WINTRUST_CATALOG_INFO
                    {
                        StructSize = (uint)Marshal.SizeOf(typeof(WINTRUST_CATALOG_INFO)),
                        CatalogFilePath = catalogPathPointer,
                        MemberTag = memberTagPointer,
                        MemberFilePath = memberPathPointer,
                        MemberFileHandle = memberStream.SafeFileHandle.DangerousGetHandle(),
                        CalculatedFileHash = hashHandle.AddrOfPinnedObject(),
                        CalculatedFileHashSize = hashLength,
                        CatalogAdmin = catalogAdmin
                    };
                    catalogInfoPointer = Marshal.AllocCoTaskMem(
                        Marshal.SizeOf(typeof(WINTRUST_CATALOG_INFO)));
                    Marshal.StructureToPtr(catalogInfo, catalogInfoPointer, false);

                    WINTRUST_DATA trustData = new WINTRUST_DATA
                    {
                        StructSize = (uint)Marshal.SizeOf(typeof(WINTRUST_DATA)),
                        UiChoice = WinTrustUiNone,
                        RevocationChecks = 0,
                        UnionChoice = WinTrustChoiceCatalog,
                        CatalogInfo = catalogInfoPointer,
                        StateAction = 0,
                        ProviderFlags = WinTrustCacheOnlyUrlRetrieval,
                        UiContext = 0
                    };
                    Guid policy = GenericVerifyV2;
                    int status = WinVerifyTrust(
                        new IntPtr(-1),
                        ref policy,
                        ref trustData);
                    if (status != 0)
                    {
                        throw new InvalidDataException(
                            "The portable catalog does not contain a valid entry for "
                            + memberPath + ". WinTrust status: 0x"
                            + status.ToString("X8") + ".");
                    }
                }
                finally
                {
                    if (catalogInfoPointer != IntPtr.Zero)
                    {
                        Marshal.FreeCoTaskMem(catalogInfoPointer);
                    }
                    if (hashHandle.IsAllocated)
                    {
                        hashHandle.Free();
                    }
                    if (memberPathPointer != IntPtr.Zero)
                    {
                        Marshal.FreeCoTaskMem(memberPathPointer);
                    }
                    if (memberTagPointer != IntPtr.Zero)
                    {
                        Marshal.FreeCoTaskMem(memberTagPointer);
                    }
                    if (catalogPathPointer != IntPtr.Zero)
                    {
                        Marshal.FreeCoTaskMem(catalogPathPointer);
                    }
                }
            }
        }

        private static Exception CreateNativeFailure(string message)
        {
            return new InvalidOperationException(
                message + " Windows error: " + Marshal.GetLastWin32Error() + ".");
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WINTRUST_CATALOG_INFO
        {
            public uint StructSize;
            public uint CatalogVersion;
            public IntPtr CatalogFilePath;
            public IntPtr MemberTag;
            public IntPtr MemberFilePath;
            public IntPtr MemberFileHandle;
            public IntPtr CalculatedFileHash;
            public uint CalculatedFileHashSize;
            public IntPtr CatalogContext;
            public IntPtr CatalogAdmin;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WINTRUST_DATA
        {
            public uint StructSize;
            public IntPtr PolicyCallbackData;
            public IntPtr SipClientData;
            public uint UiChoice;
            public uint RevocationChecks;
            public uint UnionChoice;
            public IntPtr CatalogInfo;
            public uint StateAction;
            public IntPtr StateData;
            public IntPtr UrlReference;
            public uint ProviderFlags;
            public uint UiContext;
        }

        [DllImport("wintrust.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CryptCATAdminAcquireContext2(
            out IntPtr catalogAdmin,
            IntPtr subsystem,
            string hashAlgorithm,
            IntPtr strongHashPolicy,
            uint flags);

        [DllImport("wintrust.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CryptCATAdminCalcHashFromFileHandle2(
            IntPtr catalogAdmin,
            IntPtr fileHandle,
            ref uint hashLength,
            byte[] hash,
            uint flags);

        [DllImport("wintrust.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CryptCATAdminReleaseContext(
            IntPtr catalogAdmin,
            uint flags);

        [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = true)]
        private static extern int WinVerifyTrust(
            IntPtr windowHandle,
            ref Guid actionId,
            ref WINTRUST_DATA trustData);
    }
}
