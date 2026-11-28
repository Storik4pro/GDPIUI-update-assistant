using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using UpdateHelperFromGDPIUI.Models;

namespace UpdateHelperFromGDPIUI.Services
{
    internal sealed class LegacySettingsParser
    {
        private const long MaximumSettingsFileSize = 8L * 1024L * 1024L;

        private static readonly Dictionary<string, string> SemanticKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "language", "ui.language" },
            { "locale", "ui.language" },
            { "theme", "ui.theme" },
            { "apptheme", "ui.theme" },
            { "updatesource", "updates.source" },
            { "updateprovider", "updates.source" },
            { "repositoryprovider", "updates.source" },
            { "autorun", "startup.autostart" },
            { "autostart", "startup.autostart" },
            { "runatstartup", "startup.autostart" },
            { "startminimized", "startup.start-minimized" },
            { "minimizetotray", "startup.minimize-to-tray" },
            { "currentcomponent", "runtime.active-component" },
            { "selectedcomponent", "runtime.active-component" },
            { "currentengine", "runtime.active-component" },
            { "selectedengine", "runtime.active-component" },
            { "currentpreset", "runtime.active-preset" },
            { "selectedpreset", "runtime.active-preset" }
        };

        private readonly JavaScriptSerializer _serializer = new JavaScriptSerializer
        {
            MaxJsonLength = 8 * 1024 * 1024,
            RecursionLimit = 128
        };

        public IList<MigrationSettingRecord> Parse(
            MigrationItem item,
            ArchiveManifestItem archiveItem,
            IList<MigrationDataDiagnostic> diagnostics)
        {
            List<MigrationSettingRecord> records = new List<MigrationSettingRecord>();
            string text;
            try
            {
                FileInfo fileInfo = new FileInfo(item.SourcePath);
                if (fileInfo.Length > MaximumSettingsFileSize)
                {
                    AddDiagnostic(diagnostics, "SETTINGS_FILE_TOO_LARGE", "The settings file is too large to canonicalize.", item.RelativePath);
                    return records;
                }
                text = ReadText(item.SourcePath);
            }
            catch (Exception exception)
            {
                AddDiagnostic(diagnostics, "SETTINGS_READ_FAILED", exception.Message, item.RelativePath);
                return records;
            }

            if (string.Equals(Path.GetExtension(item.SourcePath), ".ini", StringComparison.OrdinalIgnoreCase))
            {
                ParseIni(text, item, archiveItem, records);
            }
            else
            {
                ParseJson(text, item, archiveItem, records, diagnostics);
            }
            return records;
        }

        private static void ParseIni(
            string text,
            MigrationItem item,
            ArchiveManifestItem archiveItem,
            IList<MigrationSettingRecord> records)
        {
            string section = string.Empty;
            MigrationSettingRecord previous = null;
            string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (int lineIndex = 0; lineIndex < lines.Length; lineIndex++)
            {
                string rawLine = lines[lineIndex];
                string line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith(";", StringComparison.Ordinal) || line.StartsWith("#", StringComparison.Ordinal))
                {
                    continue;
                }

                if (line.StartsWith("[", StringComparison.Ordinal) && line.EndsWith("]", StringComparison.Ordinal) && line.Length > 2)
                {
                    section = line.Substring(1, line.Length - 2).Trim();
                    previous = null;
                    continue;
                }

                if (char.IsWhiteSpace(rawLine[0]) && previous != null)
                {
                    previous.Value = previous.Value + "\n" + line;
                    continue;
                }

                int equals = line.IndexOf('=');
                int colon = line.IndexOf(':');
                int separator = equals < 0 ? colon : colon < 0 ? equals : Math.Min(equals, colon);
                if (separator <= 0)
                {
                    previous = null;
                    continue;
                }

                string key = line.Substring(0, separator).Trim();
                string value = line.Substring(separator + 1).Trim();
                previous = CreateRecord(item, archiveItem, records.Count, "ini", section, key, null, value, "string");
                records.Add(previous);
            }
        }

        private void ParseJson(
            string text,
            MigrationItem item,
            ArchiveManifestItem archiveItem,
            IList<MigrationSettingRecord> records,
            IList<MigrationDataDiagnostic> diagnostics)
        {
            object root;
            try
            {
                root = _serializer.DeserializeObject(text);
            }
            catch (Exception exception)
            {
                AddDiagnostic(diagnostics, "SETTINGS_JSON_INVALID", exception.Message, item.RelativePath);
                return;
            }

            FlattenJson(root, string.Empty, item, archiveItem, records);
        }

        private static void FlattenJson(
            object value,
            string jsonPath,
            MigrationItem item,
            ArchiveManifestItem archiveItem,
            IList<MigrationSettingRecord> records)
        {
            IDictionary<string, object> dictionary = value as IDictionary<string, object>;
            if (dictionary != null)
            {
                foreach (KeyValuePair<string, object> pair in dictionary.OrderBy(entry => entry.Key, StringComparer.Ordinal))
                {
                    FlattenJson(pair.Value, jsonPath + "/" + EscapeJsonPointer(pair.Key), item, archiveItem, records);
                }
                return;
            }

            if (!(value is string))
            {
                IEnumerable enumerable = value as IEnumerable;
                if (enumerable != null)
                {
                    int index = 0;
                    foreach (object child in enumerable)
                    {
                        FlattenJson(child, jsonPath + "/" + index.ToString(CultureInfo.InvariantCulture), item, archiveItem, records);
                        index++;
                    }
                    return;
                }
            }

            string key = GetLastJsonPathPart(jsonPath);
            string valueType;
            string stringValue;
            if (value == null)
            {
                valueType = "null";
                stringValue = null;
            }
            else if (value is bool)
            {
                valueType = "boolean";
                stringValue = ((bool)value) ? "true" : "false";
            }
            else if (value is string)
            {
                valueType = "string";
                stringValue = (string)value;
            }
            else
            {
                valueType = "number";
                stringValue = Convert.ToString(value, CultureInfo.InvariantCulture);
            }

            records.Add(CreateRecord(item, archiveItem, records.Count, "json", null, key, string.IsNullOrEmpty(jsonPath) ? "/" : jsonPath, stringValue, valueType));
        }

        private static MigrationSettingRecord CreateRecord(
            MigrationItem item,
            ArchiveManifestItem archiveItem,
            int ordinal,
            string format,
            string section,
            string key,
            string jsonPath,
            string value,
            string valueType)
        {
            string semanticKey = ResolveSemanticKey(section, key);
            return new MigrationSettingRecord
            {
                SourceRelativePath = archiveItem.OriginalRelativePath,
                PayloadPath = archiveItem.ArchivePath,
                SourceFormat = format,
                Ordinal = ordinal,
                Section = section,
                Key = key,
                JsonPath = jsonPath,
                Value = value,
                ValueType = valueType,
                SemanticKey = semanticKey,
                ImportPolicy = semanticKey == null ? "preserve" : "candidate"
            };
        }

        private static string ResolveSemanticKey(string section, string key)
        {
            string value;
            string normalizedKey = NormalizeKey(key);
            if (SemanticKeys.TryGetValue(normalizedKey, out value))
            {
                return value;
            }

            string normalizedCombined = NormalizeKey((section ?? string.Empty) + key);
            return SemanticKeys.TryGetValue(normalizedCombined, out value) ? value : null;
        }

        private static string NormalizeKey(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            StringBuilder builder = new StringBuilder(value.Length);
            foreach (char character in value)
            {
                if (char.IsLetterOrDigit(character))
                {
                    builder.Append(char.ToLowerInvariant(character));
                }
            }
            return builder.ToString();
        }

        private static string ReadText(string path)
        {
            byte[] bytes = File.ReadAllBytes(path);
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                return new UTF8Encoding(false, true).GetString(bytes, 3, bytes.Length - 3);
            }
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
                return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
            }
            if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            {
                return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
            }

            try
            {
                return new UTF8Encoding(false, true).GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                return Encoding.GetEncoding(1251).GetString(bytes);
            }
        }

        private static string EscapeJsonPointer(string value)
        {
            return value.Replace("~", "~0").Replace("/", "~1");
        }

        private static string GetLastJsonPathPart(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return string.Empty;
            }

            int slash = path.LastIndexOf('/');
            string part = slash >= 0 ? path.Substring(slash + 1) : path;
            return part.Replace("~1", "/").Replace("~0", "~");
        }

        private static void AddDiagnostic(
            IList<MigrationDataDiagnostic> diagnostics,
            string code,
            string message,
            string relatedPath)
        {
            diagnostics.Add(new MigrationDataDiagnostic
            {
                Severity = DiagnosticSeverity.Warning.ToString(),
                Code = code,
                Message = message,
                RelatedPath = relatedPath
            });
        }
    }
}
