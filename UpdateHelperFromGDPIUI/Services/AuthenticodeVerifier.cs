using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace UpdateHelperFromGDPIUI.Services
{
    internal static class AuthenticodeVerifier
    {
        private static readonly Guid GenericVerifyV2 = new Guid(
            "00AAC56B-CD44-11D0-8CC2-00C04FC295EE");

        public static string VerifyMicrosoftSignedFile(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                throw new FileNotFoundException("The installer could not be verified.", filePath);
            }

            int status = VerifyEmbeddedSignature(filePath);
            if (status != 0)
            {
                throw new InvalidDataException(
                    "Authenticode verification failed with status 0x" + status.ToString("X8") + ".");
            }

            using (X509Certificate2 certificate = new X509Certificate2(
                X509Certificate.CreateFromSignedFile(filePath)))
            {
                string signer = certificate.GetNameInfo(X509NameType.SimpleName, false);
                if (!IsMicrosoftPublisher(certificate))
                {
                    throw new InvalidDataException("The installer is not signed by Microsoft.");
                }
                return signer;
            }
        }

        private static bool IsMicrosoftPublisher(X509Certificate2 certificate)
        {
            string decodedSubject = certificate.SubjectName.Decode(
                X500DistinguishedNameFlags.UseNewLines);
            string[] attributes = decodedSubject.Split(
                new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string attribute in attributes)
            {
                if (string.Equals(
                    attribute.Trim(), "O=Microsoft Corporation", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        private static int VerifyEmbeddedSignature(string filePath)
        {
            IntPtr pathPointer = IntPtr.Zero;
            IntPtr fileInfoPointer = IntPtr.Zero;
            try
            {
                pathPointer = Marshal.StringToCoTaskMemUni(filePath);
                WINTRUST_FILE_INFO fileInfo = new WINTRUST_FILE_INFO
                {
                    StructSize = (uint)Marshal.SizeOf(typeof(WINTRUST_FILE_INFO)),
                    FilePath = pathPointer
                };
                fileInfoPointer = Marshal.AllocCoTaskMem(Marshal.SizeOf(typeof(WINTRUST_FILE_INFO)));
                Marshal.StructureToPtr(fileInfo, fileInfoPointer, false);

                WINTRUST_DATA trustData = new WINTRUST_DATA
                {
                    StructSize = (uint)Marshal.SizeOf(typeof(WINTRUST_DATA)),
                    UiChoice = 2,
                    RevocationChecks = 1,
                    UnionChoice = 1,
                    FileInfo = fileInfoPointer,
                    StateAction = 0,
                    ProviderFlags = 0x00000080,
                    UiContext = 0
                };
                Guid policy = GenericVerifyV2;
                return WinVerifyTrust(new IntPtr(-1), ref policy, ref trustData);
            }
            finally
            {
                if (fileInfoPointer != IntPtr.Zero)
                {
                    Marshal.FreeCoTaskMem(fileInfoPointer);
                }
                if (pathPointer != IntPtr.Zero)
                {
                    Marshal.FreeCoTaskMem(pathPointer);
                }
            }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WINTRUST_FILE_INFO
        {
            public uint StructSize;
            public IntPtr FilePath;
            public IntPtr FileHandle;
            public IntPtr KnownSubject;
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
            public IntPtr FileInfo;
            public uint StateAction;
            public IntPtr StateData;
            public IntPtr UrlReference;
            public uint ProviderFlags;
            public uint UiContext;
        }

        [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern int WinVerifyTrust(
            IntPtr windowHandle,
            ref Guid actionId,
            ref WINTRUST_DATA trustData);
    }
}
