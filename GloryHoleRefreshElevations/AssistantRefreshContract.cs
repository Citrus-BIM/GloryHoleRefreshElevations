#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace GloryHoleRefreshElevations
{
    internal static class AssistantRefreshContract
    {
        internal const string PluginId = "GloryHoleRefreshElevations";
        internal const string Inspect = "inspect_openings_refresh";
        internal const string Preview = "preview_openings_refresh";
        internal const string Apply = "apply_openings_refresh";

        internal static readonly string[] OptionalInspectFields =
        {
            "scope",
            "elementUniqueIds",
            "offset",
            "limit"
        };

        internal static readonly string[] OptionalPreviewFields =
        {
            "scope",
            "elementUniqueIds",
            "roundElevation",
            "elevationStepMm",
            "roundLocation",
            "locationStepMm",
            "rebindToLevels",
            "rebindToSelectedLevel",
            "targetLevelUniqueId"
        };

        internal static readonly string[] RequiredApplyFields =
        {
            "expectedFingerprint"
        };

        internal static string BuildManifestJson(string supportedRevitVersion) => JsonConvert.SerializeObject(new
        {
            pluginId = PluginId,
            displayName = "Обновление отметок, привязки к уровням и округление XY отверстий",
            contractVersion = "1.0",
            libraryPolicy = "existing_only",
            supportedRevitVersions = new[] { supportedRevitVersion },
            capabilities = new
            {
                headlessPipeline = true,
                supportsLinkedModels = false,
                transactionalPreview = true
            },
            commands = new[]
            {
                new
                {
                    name = Inspect,
                    description = "List project levels and eligible opening blanks and finished openings for elevation refresh or level rebinding.",
                    readOnly = true,
                    requiresConfirmation = false,
                    requiredParameters = Array.Empty<string>(),
                    optionalParameters = OptionalInspectFields
                },
                new
                {
                    name = Preview,
                    description = "Run elevation refresh / level rebinding / XY rounding in a rolled-back transaction group and return plan summary and fingerprint.",
                    readOnly = true,
                    requiresConfirmation = false,
                    requiredParameters = Array.Empty<string>(),
                    optionalParameters = OptionalPreviewFields
                },
                new
                {
                    name = Apply,
                    description = "Apply the exact previewed elevation refresh and level rebinding plan after native confirmation.",
                    readOnly = false,
                    requiresConfirmation = true,
                    requiredParameters = RequiredApplyFields,
                    optionalParameters = OptionalPreviewFields
                }
            }
        });

        internal static string ComputePlanFingerprint(string docKey, IEnumerable<string> canonicalLines)
        {
            var sb = new StringBuilder();
            sb.Append("doc=").AppendLine(docKey ?? string.Empty);
            foreach (string line in canonicalLines ?? Array.Empty<string>())
                sb.AppendLine(line ?? string.Empty);

            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString()));
                var hex = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash)
                    hex.Append(b.ToString("x2", CultureInfo.InvariantCulture));
                return hex.ToString();
            }
        }
    }

    internal sealed class AssistantRefreshRequest
    {
        private static readonly HashSet<string> InspectAllowed =
            new HashSet<string>(AssistantRefreshContract.OptionalInspectFields, StringComparer.Ordinal);

        private static readonly HashSet<string> PreviewAllowed =
            new HashSet<string>(AssistantRefreshContract.OptionalPreviewFields, StringComparer.Ordinal);

        private static readonly HashSet<string> ApplyAllowed = new HashSet<string>(
            AssistantRefreshContract.RequiredApplyFields
                .Concat(AssistantRefreshContract.OptionalPreviewFields),
            StringComparer.Ordinal);

        internal string CommandName { get; private set; } = string.Empty;
        internal string Scope { get; private set; } = "all_project";
        internal bool SelectedOnly => Scope == "selected";
        internal string[]? ElementUniqueIds { get; private set; }
        internal int Offset { get; private set; }
        internal int Limit { get; private set; } = 200;
        internal bool RoundElevation { get; private set; } = true;
        internal double ElevationStepMm { get; private set; } = 5d;
        internal bool RoundLocation { get; private set; }
        internal double LocationStepMm { get; private set; } = 5d;
        internal bool RebindToLevels { get; private set; }
        internal bool RebindToSelectedLevel { get; private set; }
        internal string TargetLevelUniqueId { get; private set; } = string.Empty;
        internal string ExpectedFingerprint { get; private set; } = string.Empty;

        internal static AssistantRefreshRequest Parse(string commandName, string? argsJson)
        {
            HashSet<string> allowed;
            if (commandName == AssistantRefreshContract.Inspect)
                allowed = InspectAllowed;
            else if (commandName == AssistantRefreshContract.Preview)
                allowed = PreviewAllowed;
            else if (commandName == AssistantRefreshContract.Apply)
                allowed = ApplyAllowed;
            else
                throw new ArgumentException("Неизвестная команда: " + (commandName ?? "<null>"));

            JObject obj = ParseObjectStrict(string.IsNullOrWhiteSpace(argsJson) ? "{}" : argsJson!);
            foreach (JProperty prop in obj.Properties())
            {
                if (!allowed.Contains(prop.Name))
                    throw new ArgumentException("Неизвестный параметр '" + prop.Name + "'.");
            }

            string scope = ReadEnum(obj, "scope", "all_project", "all_project", "selected");
            string[]? elementIds = ReadOptionalStringArray(obj, "elementUniqueIds", 1, 2000);
            if (scope == "all_project" && elementIds != null)
                throw new ArgumentException("Параметр 'elementUniqueIds' допустим только при 'scope = \"selected\"'.");

            if (commandName == AssistantRefreshContract.Inspect)
            {
                if (scope == "selected" && elementIds == null)
                    throw new ArgumentException("При 'scope = \"selected\"' укажите непустой массив 'elementUniqueIds'.");

                return new AssistantRefreshRequest
                {
                    CommandName = commandName,
                    Scope = scope,
                    ElementUniqueIds = elementIds,
                    Offset = ReadIntRange(obj, "offset", 0, 0, int.MaxValue),
                    Limit = ReadIntRange(obj, "limit", 200, 1, 500)
                };
            }

            if (scope == "selected" && elementIds == null)
                throw new ArgumentException("При 'scope = \"selected\"' укажите непустой массив 'elementUniqueIds'.");

            bool roundElevation = ReadBool(obj, "roundElevation", true);
            double elevationStepMm = roundElevation
                ? ReadDoubleRange(obj, "elevationStepMm", 5d, 1d, 1000d)
                : ReadDoubleRange(obj, "elevationStepMm", 5d, 0d, 1000d);

            bool roundLocation = ReadBool(obj, "roundLocation", false);
            double locationStepMm = roundLocation
                ? ReadDoubleRange(obj, "locationStepMm", 5d, 1d, 1000d)
                : ReadDoubleRange(obj, "locationStepMm", 5d, 0d, 1000d);

            bool rebind = ReadBool(obj, "rebindToLevels", false);
            bool manual = ReadBool(obj, "rebindToSelectedLevel", false);
            string? targetLevelUniqueId = ReadOptionalTrimmedString(obj, "targetLevelUniqueId");

            if (manual)
            {
                if (!rebind || scope != "selected")
                    throw new ArgumentException("Выбор целевого уровня ('rebindToSelectedLevel = true') доступен только при 'rebindToLevels = true' и 'scope = \"selected\"'.");
                if (string.IsNullOrEmpty(targetLevelUniqueId))
                    throw new ArgumentException("При 'rebindToSelectedLevel = true' укажите 'targetLevelUniqueId'.");
            }
            else if (targetLevelUniqueId != null)
            {
                throw new ArgumentException("Параметр 'targetLevelUniqueId' допустим только при 'rebindToSelectedLevel = true'.");
            }

            var req = new AssistantRefreshRequest
            {
                CommandName = commandName,
                Scope = scope,
                ElementUniqueIds = elementIds,
                RoundElevation = roundElevation,
                ElevationStepMm = elevationStepMm,
                RoundLocation = roundLocation,
                LocationStepMm = locationStepMm,
                RebindToLevels = rebind,
                RebindToSelectedLevel = manual,
                TargetLevelUniqueId = targetLevelUniqueId ?? string.Empty
            };

            if (commandName == AssistantRefreshContract.Apply)
            {
                string fp = ReadOptionalTrimmedString(obj, "expectedFingerprint") ?? string.Empty;
                if (string.IsNullOrEmpty(fp))
                    throw new ArgumentException("Обязательный параметр 'expectedFingerprint' не заполнен.");
                req.ExpectedFingerprint = fp;
            }

            return req;
        }

        private static JObject ParseObjectStrict(string json)
        {
            using (var sr = new StringReader(json))
            using (var reader = new JsonTextReader(sr))
            {
                reader.DateParseHandling = DateParseHandling.None;
                var settings = new JsonLoadSettings
                {
                    DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error,
                    CommentHandling = CommentHandling.Ignore
                };
                JToken token = JToken.Load(reader, settings);
                while (reader.Read())
                {
                    if (reader.TokenType != JsonToken.Comment)
                        throw new JsonReaderException("Unexpected trailing JSON content.");
                }

                if (!(token is JObject obj))
                    throw new JsonException("JSON root must be an object.");
                return obj;
            }
        }

        private static string ReadEnum(JObject obj, string propName, string defaultValue, params string[] allowed)
        {
            if (!obj.TryGetValue(propName, StringComparison.Ordinal, out JToken? token) || token.Type == JTokenType.Null)
                return defaultValue;
            if (token.Type != JTokenType.String)
                throw new ArgumentException($"Параметр '{propName}' должен быть строкой.");
            string value = (token.Value<string>() ?? string.Empty).Trim().ToLowerInvariant();
            if (!allowed.Contains(value, StringComparer.Ordinal))
                throw new ArgumentException($"Параметр '{propName}' должен принимать одно из значений: {string.Join(", ", allowed)}.");
            return value;
        }

        private static string? ReadOptionalTrimmedString(JObject obj, string propName)
        {
            if (!obj.TryGetValue(propName, StringComparison.Ordinal, out JToken? token) || token.Type == JTokenType.Null)
                return null;
            if (token.Type != JTokenType.String)
                throw new ArgumentException($"Параметр '{propName}' должен быть строкой.");
            string value = (token.Value<string>() ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(value) || value.Length > 256)
                throw new ArgumentException($"Параметр '{propName}' должен быть непустой строкой (<= 256 символов).");
            return value;
        }

        private static string[]? ReadOptionalStringArray(JObject obj, string propName, int minCount, int maxCount)
        {
            if (!obj.TryGetValue(propName, StringComparison.Ordinal, out JToken? token) || token.Type == JTokenType.Null)
                return null;
            if (!(token is JArray arr))
                throw new ArgumentException($"Параметр '{propName}' должен быть массивом строк.");
            if (arr.Count < minCount || arr.Count > maxCount)
                throw new ArgumentException($"Массив '{propName}' должен содержать от {minCount} до {maxCount} элементов.");

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var list = new List<string>(arr.Count);
            foreach (JToken item in arr)
            {
                if (item.Type != JTokenType.String)
                    throw new ArgumentException($"Все элементы '{propName}' должны быть строками.");
                string s = (item.Value<string>() ?? string.Empty).Trim();
                if (string.IsNullOrEmpty(s) || s.Length > 256)
                    throw new ArgumentException($"Элемент '{propName}' должен быть непустой строкой (<= 256 символов).");
                if (!seen.Add(s))
                    throw new ArgumentException($"Массив '{propName}' не должен содержать повторяющиеся значения ('{s}').");
                list.Add(s);
            }
            return list.ToArray();
        }

        private static bool ReadBool(JObject obj, string propName, bool defaultValue)
        {
            if (!obj.TryGetValue(propName, StringComparison.Ordinal, out JToken? token) || token.Type == JTokenType.Null)
                return defaultValue;
            if (token.Type != JTokenType.Boolean)
                throw new ArgumentException($"Параметр '{propName}' должен быть логическим (true/false).");
            return token.Value<bool>();
        }

        private static int ReadIntRange(JObject obj, string propName, int defaultValue, int min, int max)
        {
            if (!obj.TryGetValue(propName, StringComparison.Ordinal, out JToken? token) || token.Type == JTokenType.Null)
                return defaultValue;
            if (token.Type != JTokenType.Integer)
                throw new ArgumentException($"Параметр '{propName}' должен быть целым числом.");
            long value = token.Value<long>();
            if (value < min || value > max)
                throw new ArgumentException($"Параметр '{propName}' должен быть в диапазоне [{min}, {max}].");
            return (int)value;
        }

        private static double ReadDoubleRange(JObject obj, string propName, double defaultValue, double min, double max)
        {
            if (!obj.TryGetValue(propName, StringComparison.Ordinal, out JToken? token) || token.Type == JTokenType.Null)
                return defaultValue;
            if (token.Type != JTokenType.Integer && token.Type != JTokenType.Float)
                throw new ArgumentException($"Параметр '{propName}' должен быть числом.");
            double value = token.Value<double>();
            if (double.IsNaN(value) || double.IsInfinity(value) || value < min || value > max)
                throw new ArgumentException($"Параметр '{propName}' должен быть в диапазоне [{min}, {max}].");
            return value;
        }
    }
}
