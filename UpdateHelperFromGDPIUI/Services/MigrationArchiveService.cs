using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using UpdateHelperFromGDPIUI.Models;

namespace UpdateHelperFromGDPIUI.Services
{
    internal sealed class MigrationArchiveService
    {
        private const string ManifestEntryName = "manifest.json";
        private const string MigrationDataEntryName = "migration-data.json";
        private const int CopyBufferSize = 81920;

        public ArchiveCreationResult CreateArchives(
            ScanResult scanResult,
            MigrationSelection selection,
            string destinationDirectory,
            IProgress<string> progress,
            CancellationToken cancellationToken)
        {
            if (scanResult == null)
            {
                throw new ArgumentNullException("scanResult");
            }

            if (selection == null)
            {
                throw new ArgumentNullException("selection");
            }

            if (string.IsNullOrWhiteSpace(destinationDirectory) || !Directory.Exists(destinationDirectory))
            {
                throw new DirectoryNotFoundException("The archive destination does not exist.");
            }

            ArchiveCreationResult result = new ArchiveCreationResult
            {
                MigrationId = Guid.NewGuid()
            };

            List<MigrationItem> migrationItems = selection.SelectItems(scanResult, false).ToList();
            string timestamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            string migrationPath = GetAvailablePath(
                destinationDirectory,
                "GDPIUI-Migration-" + timestamp + ".zip");
            CreateArchive(
                scanResult,
                selection,
                migrationItems,
                migrationPath,
                "migration",
                result.MigrationId,
                progress,
                cancellationToken,
                result.Diagnostics);
            result.MigrationArchivePath = migrationPath;
            result.MigrationArchiveSha256 = ComputeFileSha256(migrationPath);
            result.CreatedFiles.Add(migrationPath);

            if (selection.CreateRecoveryBackup)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string recoveryPath = GetAvailablePath(
                    destinationDirectory,
                    "GoodbyeDPI-UI-Backup-" + timestamp + ".zip");
                CreateArchive(
                    scanResult,
                    selection,
                    selection.SelectItems(scanResult, true).ToList(),
                    recoveryPath,
                    "recovery",
                    result.MigrationId,
                    progress,
                    cancellationToken,
                    result.Diagnostics);
                result.CreatedFiles.Add(recoveryPath);
            }

            return result;
        }

        private static void CreateArchive(
            ScanResult scanResult,
            MigrationSelection selection,
            IList<MigrationItem> items,
            string finalPath,
            string packageKind,
            Guid migrationId,
            IProgress<string> progress,
            CancellationToken cancellationToken,
            IList<MigrationDiagnostic> operationDiagnostics)
        {
            string temporaryPath = finalPath + ".part";
            ArchiveManifest manifest = CreateManifest(scanResult, selection, packageKind, migrationId);
            HashSet<string> archivePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                using (FileStream output = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                using (ZipArchive archive = new ZipArchive(output, ZipArchiveMode.Create, true, Encoding.UTF8))
                {
                    foreach (MigrationItem item in items)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (progress != null)
                        {
                            progress.Report(item.RelativePath);
                        }

                        TryAddFile(archive, scanResult.SourceRoot, item, archivePaths, manifest, operationDiagnostics);
                    }

                    MigrationDataDocument migrationData = new MigrationDataBuilder().Build(
                        scanResult,
                        selection,
                        items,
                        manifest,
                        packageKind,
                        migrationId);
                    SynchronizeDataDiagnostics(migrationData, manifest, operationDiagnostics);
                    WriteMigrationData(archive, migrationData, manifest);
                    WriteManifest(archive, manifest);
                }

                cancellationToken.ThrowIfCancellationRequested();
                VerifyArchive(temporaryPath, manifest, cancellationToken);
                File.Move(temporaryPath, finalPath);
            }
            catch
            {
                TryDelete(temporaryPath);
                throw;
            }
        }

        private static ArchiveManifest CreateManifest(
            ScanResult scanResult,
            MigrationSelection selection,
            string packageKind,
            Guid migrationId)
        {
            ArchiveManifest manifest = new ArchiveManifest
            {
                SchemaVersion = 1,
                PackageKind = packageKind,
                MigrationId = migrationId.ToString("D"),
                CreatedUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                SourceProduct = "GoodbyeDPI-UI",
                TargetProduct = "CDPIUI",
                SourceRoot = Path.GetFileName(scanResult.SourceRoot),
                PresetCollectionNameRu = "Перенесенные из GoodbyeDPI-UI",
                PresetCollectionNameEn = "Migrated from GoodbyeDPI-UI",
                Selection = new ArchiveManifestSelection
                {
                    IncludePresets = selection.IncludePresets,
                    IncludeApplicationSettings = selection.IncludeApplicationSettings,
                    IncludeSiteLists = selection.IncludeSiteLists
                }
            };

            foreach (MigrationDiagnostic diagnostic in scanResult.Diagnostics)
            {
                manifest.Diagnostics.Add(new ArchiveManifestDiagnostic
                {
                    Severity = diagnostic.Severity.ToString(),
                    Code = diagnostic.Code,
                    Message = diagnostic.Message,
                    RelatedPath = SanitizeDiagnosticPath(scanResult.SourceRoot, diagnostic.RelatedPath)
                });
            }

            return manifest;
        }

        private static void TryAddFile(
            ZipArchive archive,
            string sourceRoot,
            MigrationItem item,
            ISet<string> archivePaths,
            ArchiveManifest manifest,
            IList<MigrationDiagnostic> operationDiagnostics)
        {
            if (!File.Exists(item.SourcePath))
            {
                AddArchiveDiagnostic(manifest, operationDiagnostics, "SOURCE_FILE_MISSING", "A file disappeared after scanning.", item.RelativePath);
                return;
            }

            FileAttributes attributes = File.GetAttributes(item.SourcePath);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                AddArchiveDiagnostic(manifest, operationDiagnostics, "REPARSE_POINT_SKIPPED", "A reparse point was not archived.", item.RelativePath);
                return;
            }

            string archivePath = "payload/" + NormalizeArchiveRelativePath(item.RelativePath);
            if (!archivePaths.Add(archivePath))
            {
                AddArchiveDiagnostic(manifest, operationDiagnostics, "ARCHIVE_PATH_COLLISION", "Two files resolve to the same archive path.", item.RelativePath);
                return;
            }

            ZipArchiveEntry entry = archive.CreateEntry(archivePath, CompressionLevel.Optimal);
            DateTimeOffset lastWriteTime = new DateTimeOffset(File.GetLastWriteTimeUtc(item.SourcePath), TimeSpan.Zero);
            if (lastWriteTime.Year >= 1980 && lastWriteTime.Year <= 2107)
            {
                entry.LastWriteTime = lastWriteTime;
            }

            long bytesWritten = 0;
            string sha256;
            using (FileStream source = new FileStream(item.SourcePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (Stream destination = entry.Open())
            using (SHA256 hash = SHA256.Create())
            {
                byte[] buffer = new byte[CopyBufferSize];
                int read;
                while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
                {
                    destination.Write(buffer, 0, read);
                    hash.TransformBlock(buffer, 0, read, buffer, 0);
                    bytesWritten += read;
                }

                hash.TransformFinalBlock(new byte[0], 0, 0);
                sha256 = ToHex(hash.Hash);
            }

            manifest.Items.Add(new ArchiveManifestItem
            {
                Kind = item.Kind.ToString(),
                Component = item.Component,
                OriginalRelativePath = NormalizeArchiveRelativePath(item.RelativePath),
                ArchivePath = archivePath,
                Size = bytesWritten,
                Sha256 = sha256,
                IsPresetDependency = item.IsPresetDependency,
                ReferencedBy = item.ReferencedBy
                    .Select(NormalizeArchiveRelativePath)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                    .ToArray()
            });
        }

        private static void WriteManifest(ZipArchive archive, ArchiveManifest manifest)
        {
            JavaScriptSerializer serializer = new JavaScriptSerializer
            {
                MaxJsonLength = int.MaxValue,
                RecursionLimit = 128
            };
            string json = serializer.Serialize(manifest);
            ZipArchiveEntry manifestEntry = archive.CreateEntry(ManifestEntryName, CompressionLevel.Optimal);
            using (Stream stream = manifestEntry.Open())
            using (StreamWriter writer = new StreamWriter(stream, new UTF8Encoding(false)))
            {
                writer.Write(json);
            }
        }

        private static void WriteMigrationData(
            ZipArchive archive,
            MigrationDataDocument migrationData,
            ArchiveManifest manifest)
        {
            JavaScriptSerializer serializer = new JavaScriptSerializer
            {
                MaxJsonLength = int.MaxValue,
                RecursionLimit = 128
            };
            byte[] bytes = new UTF8Encoding(false).GetBytes(serializer.Serialize(migrationData));
            string sha256;
            using (SHA256 hash = SHA256.Create())
            {
                sha256 = ToHex(hash.ComputeHash(bytes));
            }

            ZipArchiveEntry entry = archive.CreateEntry(MigrationDataEntryName, CompressionLevel.Optimal);
            using (Stream stream = entry.Open())
            {
                stream.Write(bytes, 0, bytes.Length);
            }

            manifest.MigrationDataPath = MigrationDataEntryName;
            manifest.MigrationDataSchemaVersion = MigrationDataBuilder.SchemaVersion;
            manifest.MigrationDataSize = bytes.LongLength;
            manifest.MigrationDataSha256 = sha256;
        }

        private static void SynchronizeDataDiagnostics(
            MigrationDataDocument migrationData,
            ArchiveManifest manifest,
            IList<MigrationDiagnostic> operationDiagnostics)
        {
            foreach (MigrationDataDiagnostic item in migrationData.Diagnostics)
            {
                bool existsInManifest = manifest.Diagnostics.Any(existing =>
                    string.Equals(existing.Code, item.Code, StringComparison.Ordinal)
                    && string.Equals(existing.RelatedPath, item.RelatedPath, StringComparison.OrdinalIgnoreCase));
                if (!existsInManifest)
                {
                    manifest.Diagnostics.Add(new ArchiveManifestDiagnostic
                    {
                        Severity = item.Severity,
                        Code = item.Code,
                        Message = item.Message,
                        RelatedPath = item.RelatedPath
                    });
                }

                bool existsInOperation = operationDiagnostics.Any(existing =>
                    string.Equals(existing.Code, item.Code, StringComparison.Ordinal)
                    && string.Equals(existing.RelatedPath, item.RelatedPath, StringComparison.OrdinalIgnoreCase));
                if (!existsInOperation && !existsInManifest)
                {
                    DiagnosticSeverity severity;
                    if (!Enum.TryParse(item.Severity, true, out severity))
                    {
                        severity = DiagnosticSeverity.Warning;
                    }
                    operationDiagnostics.Add(new MigrationDiagnostic
                    {
                        Severity = severity,
                        Code = item.Code,
                        Message = item.Message,
                        RelatedPath = item.RelatedPath
                    });
                }
            }
        }

        private static void VerifyArchive(
            string archivePath,
            ArchiveManifest expectedManifest,
            CancellationToken cancellationToken)
        {
            using (FileStream stream = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (ZipArchive archive = new ZipArchive(stream, ZipArchiveMode.Read, false, Encoding.UTF8))
            {
                ZipArchiveEntry manifestEntry = archive.GetEntry(ManifestEntryName);
                if (manifestEntry == null || manifestEntry.Length == 0)
                {
                    throw new InvalidDataException("The generated archive does not contain a manifest.");
                }

                Dictionary<string, ZipArchiveEntry> entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    if (entries.ContainsKey(entry.FullName))
                    {
                        throw new InvalidDataException("The generated archive contains duplicate paths.");
                    }
                    entries.Add(entry.FullName, entry);
                }

                VerifyMetadataDocuments(manifestEntry, entries, expectedManifest);

                foreach (ArchiveManifestItem item in expectedManifest.Items)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    EnsureCanonicalArchiveRelativePath(item.OriginalRelativePath);
                    EnsureCanonicalArchiveRelativePath(item.ArchivePath);
                    foreach (string reference in item.ReferencedBy)
                    {
                        EnsureCanonicalArchiveRelativePath(reference);
                    }

                    ZipArchiveEntry entry;
                    if (!entries.TryGetValue(item.ArchivePath, out entry))
                    {
                        throw new InvalidDataException("A generated archive entry is missing: " + item.ArchivePath);
                    }

                    if (entry.Length != item.Size)
                    {
                        throw new InvalidDataException("A generated archive entry has an unexpected size: " + item.ArchivePath);
                    }

                    string actualHash;
                    using (Stream entryStream = entry.Open())
                    using (SHA256 hash = SHA256.Create())
                    {
                        actualHash = ToHex(hash.ComputeHash(entryStream));
                    }

                    if (!string.Equals(actualHash, item.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException("A generated archive entry failed SHA-256 verification: " + item.ArchivePath);
                    }
                }

                if (entries.Count != expectedManifest.Items.Count + 2)
                {
                    throw new InvalidDataException("The generated archive contains unexpected entries.");
                }
            }
        }

        private static void VerifyMetadataDocuments(
            ZipArchiveEntry manifestEntry,
            IDictionary<string, ZipArchiveEntry> entries,
            ArchiveManifest expectedManifest)
        {
            ZipArchiveEntry migrationDataEntry;
            if (string.IsNullOrWhiteSpace(expectedManifest.MigrationDataPath)
                || !entries.TryGetValue(expectedManifest.MigrationDataPath, out migrationDataEntry))
            {
                throw new InvalidDataException("The generated archive does not contain migration-data.json.");
            }

            if (migrationDataEntry.Length != expectedManifest.MigrationDataSize)
            {
                throw new InvalidDataException("migration-data.json has an unexpected size.");
            }

            byte[] migrationBytes = ReadEntryBytes(migrationDataEntry, 128L * 1024L * 1024L);
            string migrationHash;
            using (SHA256 hash = SHA256.Create())
            {
                migrationHash = ToHex(hash.ComputeHash(migrationBytes));
            }
            if (!string.Equals(migrationHash, expectedManifest.MigrationDataSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("migration-data.json failed SHA-256 verification.");
            }

            JavaScriptSerializer serializer = new JavaScriptSerializer
            {
                MaxJsonLength = int.MaxValue,
                RecursionLimit = 128
            };
            IDictionary<string, object> migrationObject = serializer.DeserializeObject(Encoding.UTF8.GetString(migrationBytes)) as IDictionary<string, object>;
            if (migrationObject == null
                || !string.Equals(Convert.ToString(migrationObject["SchemaId"], CultureInfo.InvariantCulture), MigrationDataBuilder.SchemaId, StringComparison.Ordinal)
                || Convert.ToInt32(migrationObject["SchemaVersion"], CultureInfo.InvariantCulture) != MigrationDataBuilder.SchemaVersion
                || !string.Equals(Convert.ToString(migrationObject["MigrationId"], CultureInfo.InvariantCulture), expectedManifest.MigrationId, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("migration-data.json failed schema validation after writing.");
            }

            byte[] manifestBytes = ReadEntryBytes(manifestEntry, 32L * 1024L * 1024L);
            IDictionary<string, object> manifestObject = serializer.DeserializeObject(Encoding.UTF8.GetString(manifestBytes)) as IDictionary<string, object>;
            if (manifestObject == null
                || !string.Equals(Convert.ToString(manifestObject["MigrationId"], CultureInfo.InvariantCulture), expectedManifest.MigrationId, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Convert.ToString(manifestObject["MigrationDataSha256"], CultureInfo.InvariantCulture), expectedManifest.MigrationDataSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("manifest.json failed validation after writing.");
            }
        }

        private static byte[] ReadEntryBytes(ZipArchiveEntry entry, long maximumSize)
        {
            if (entry.Length < 0 || entry.Length > maximumSize || entry.Length > int.MaxValue)
            {
                throw new InvalidDataException("A metadata entry exceeds the allowed size.");
            }

            using (Stream input = entry.Open())
            using (MemoryStream output = new MemoryStream((int)entry.Length))
            {
                input.CopyTo(output);
                return output.ToArray();
            }
        }

        private static string NormalizeArchiveRelativePath(string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath) || relativePath.IndexOf(':') >= 0)
            {
                throw new InvalidDataException("An unsafe relative path was rejected.");
            }

            string[] parts = relativePath.Replace('\\', '/').Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0 || parts.Any(part => part == "." || part == ".."))
            {
                throw new InvalidDataException("An unsafe relative path was rejected.");
            }

            return string.Join("/", parts);
        }

        private static void EnsureCanonicalArchiveRelativePath(string relativePath)
        {
            string normalized = NormalizeArchiveRelativePath(relativePath);
            if (!string.Equals(relativePath, normalized, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    "The generated archive metadata contains a non-canonical path.");
            }
        }

        private static string GetAvailablePath(string directory, string fileName)
        {
            string candidate = Path.Combine(directory, fileName);
            if (!File.Exists(candidate) && !Directory.Exists(candidate))
            {
                return candidate;
            }

            string baseName = Path.GetFileNameWithoutExtension(fileName);
            string extension = Path.GetExtension(fileName);
            for (int index = 2; index < 10000; index++)
            {
                candidate = Path.Combine(directory, baseName + "-" + index.ToString(CultureInfo.InvariantCulture) + extension);
                if (!File.Exists(candidate) && !Directory.Exists(candidate))
                {
                    return candidate;
                }
            }

            return Path.Combine(directory, baseName + "-" + Guid.NewGuid().ToString("N") + extension);
        }

        private static string ToHex(byte[] bytes)
        {
            StringBuilder builder = new StringBuilder(bytes.Length * 2);
            foreach (byte value in bytes)
            {
                builder.Append(value.ToString("x2", CultureInfo.InvariantCulture));
            }
            return builder.ToString();
        }

        private static string ComputeFileSha256(string path)
        {
            using (FileStream stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (SHA256 hash = SHA256.Create())
            {
                return ToHex(hash.ComputeHash(stream));
            }
        }

        private static string SanitizeDiagnosticPath(string sourceRoot, string relatedPath)
        {
            if (string.IsNullOrWhiteSpace(relatedPath))
            {
                return relatedPath;
            }

            string normalizedRoot = sourceRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (relatedPath.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return relatedPath.Substring(normalizedRoot.Length + 1);
            }

            return relatedPath.Replace(normalizedRoot, ".");
        }

        private static void AddArchiveDiagnostic(
            ArchiveManifest manifest,
            IList<MigrationDiagnostic> operationDiagnostics,
            string code,
            string message,
            string relatedPath)
        {
            MigrationDiagnostic diagnostic = new MigrationDiagnostic
            {
                Severity = DiagnosticSeverity.Warning,
                Code = code,
                Message = message,
                RelatedPath = relatedPath
            };
            operationDiagnostics.Add(diagnostic);
            manifest.Diagnostics.Add(new ArchiveManifestDiagnostic
            {
                Severity = diagnostic.Severity.ToString(),
                Code = code,
                Message = message,
                RelatedPath = relatedPath
            });
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
                // Best effort cleanup; the original exception is more useful to the caller.
            }
        }
    }
}
