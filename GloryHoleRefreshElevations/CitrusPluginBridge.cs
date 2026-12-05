#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace GloryHoleRefreshElevations
{
    public static class CitrusPluginBridge
    {
        public static string GetManifestJson() => AssistantRefreshContract.BuildManifestJson(TargetVersion());

        private static string TargetVersion()
        {
            var api = typeof(CitrusPluginBridge).Assembly.GetReferencedAssemblies().SingleOrDefault(a => a.Name == "RevitAPI");
            int major = api?.Version?.Major ?? 0;
            return major >= 19 && major <= 27 ? "R" + (2000 + major) : "unsupported";
        }

        public static string ExecuteCommand(UIApplication uiapp, string commandName, string argsJson)
        {
            JObject Fail(string code, string message) => new JObject
            {
                ["success"] = false,
                ["pluginId"] = AssistantRefreshContract.PluginId,
                ["command"] = commandName ?? string.Empty,
                ["errorCode"] = code,
                ["error"] = message,
                ["message"] = message
            };

            try
            {
                Document? doc = uiapp?.ActiveUIDocument?.Document;
                if (doc == null || !doc.IsValidObject || doc.IsFamilyDocument || doc.IsLinked)
                    return Fail("PROJECT_REQUIRED", "Откройте целевой проект Revit.").ToString(Formatting.None);

                AssistantRefreshRequest req = AssistantRefreshRequest.Parse(commandName, argsJson);
                JObject result;
                switch (commandName)
                {
                    case AssistantRefreshContract.Inspect:
                        result = Inspect(doc, req);
                        break;
                    case AssistantRefreshContract.Preview:
                        if (doc.IsReadOnly)
                            return Fail("PROJECT_READONLY", "Откройте модель проекта, доступную для изменения.").ToString(Formatting.None);
                        result = Preview(doc, req);
                        break;
                    case AssistantRefreshContract.Apply:
                        if (doc.IsReadOnly)
                            return Fail("PROJECT_READONLY", "Откройте модель проекта, доступную для изменения.").ToString(Formatting.None);
                        result = Apply(doc, req, out string? driftError);
                        if (driftError != null)
                            return Fail("PLAN_DRIFT", driftError).ToString(Formatting.None);
                        break;
                    default:
                        return Fail("UNSUPPORTED_COMMAND", "Неизвестная команда модуля обновления отметок и привязки к уровням.").ToString(Formatting.None);
                }

                result["success"] = true;
                result["pluginId"] = AssistantRefreshContract.PluginId;
                result["command"] = commandName;
                result["documentTitle"] = doc.Title;
                return result.ToString(Formatting.None);
            }
            catch (JsonException)
            {
                return Fail("INVALID_ARGUMENT", "Параметры должны быть объектом JSON с уникальными именами полей.").ToString(Formatting.None);
            }
            catch (ArgumentException ex)
            {
                return Fail("INVALID_ARGUMENT", ex.Message).ToString(Formatting.None);
            }
            catch (InvalidOperationException ex)
            {
                return Fail("OPENINGS_REFRESH_FAILED", ex.Message).ToString(Formatting.None);
            }
            catch (Exception ex)
            {
                return Fail("OPENINGS_REFRESH_FAILED", "Не удалось обновить отметки отверстий: " + ex.Message).ToString(Formatting.None);
            }
        }

        private static List<FamilyInstance> ResolveTargets(Document doc, AssistantRefreshRequest req, out int taskCount, out int openingCount)
        {
            List<FamilyInstance> items;
            if (req.SelectedOnly)
            {
                items = new List<FamilyInstance>(req.ElementUniqueIds!.Length);
                foreach (string uid in req.ElementUniqueIds!)
                {
                    if (!(doc.GetElement(uid) is FamilyInstance fi) || !fi.IsValidObject)
                        throw new ArgumentException("Элемент не найден или не является экземпляром семейства: " + uid);
                    if (!GloryHoleRefreshElevationsCommand.IsEligibleElement(fi))
                        throw new ArgumentException($"Элемент '{uid}' ({fi.Symbol?.Family?.Name ?? string.Empty}) не относится к поддерживаемым заданиям/отверстиям.");
                    items.Add(fi);
                }
            }
            else
            {
                var (genericItems, windowOpenings) = GloryHoleRefreshElevationsCommand.CollectAllEligibleElements(doc);
                items = genericItems.Concat(windowOpenings).ToList();
            }

            taskCount = 0;
            openingCount = 0;
            foreach (FamilyInstance fi in items)
            {
                if (LevelRebindingService.IsFinishedOpening(fi))
                    openingCount++;
                else
                    taskCount++;
            }
            return items;
        }

        private static string ComputeFingerprint(Document doc, AssistantRefreshRequest req, IReadOnlyList<FamilyInstance> targets)
        {
            var lines = new List<string>
            {
                FormattableString.Invariant(
                    $"settings={req.Scope}|{req.RoundElevation}|{req.ElevationStepMm:G17}|{req.RoundLocation}|{req.LocationStepMm:G17}|{req.RebindToLevels}|{req.RebindToSelectedLevel}|{req.TargetLevelUniqueId}")
            };

            foreach (FamilyInstance fi in targets.OrderBy(t => t.UniqueId, StringComparer.Ordinal))
            {
                XYZ pt = (fi.Location as LocationPoint)?.Point ?? XYZ.Zero;
                lines.Add(FormattableString.Invariant(
                    $"{fi.UniqueId}|{ElementIdValue(fi.LevelId)}|{pt.X:G17}|{pt.Y:G17}|{pt.Z:G17}|{fi.Pinned}"));
            }

            string docKey = string.IsNullOrWhiteSpace(doc.PathName) ? doc.Title : doc.PathName;
            return AssistantRefreshContract.ComputePlanFingerprint(docKey, lines);
        }

        private static long ElementIdValue(ElementId? id)
        {
            if (id == null)
                return -1L;
#if REVIT_2024 || REVIT_2025 || REVIT_2026 || REVIT_2027
            return id.Value;
#else
            return id.IntegerValue;
#endif
        }

        private static JObject Inspect(Document doc, AssistantRefreshRequest req)
        {
            IReadOnlyList<RebindLevel> levels = LevelRebindingService.CollectLevels(doc);
            List<FamilyInstance> targets = ResolveTargets(doc, req, out int taskCount, out int openingCount);
            List<FamilyInstance> ordered = targets
                .OrderBy(fi => fi.Symbol?.Family?.Name ?? string.Empty, StringComparer.Ordinal)
                .ThenBy(fi => fi.UniqueId, StringComparer.Ordinal)
                .ToList();

            var levelArray = new JArray(levels.Select(l => new JObject
            {
                ["uniqueId"] = l.UniqueId,
                ["name"] = l.Name,
                ["projectElevationMm"] = Math.Round(l.ProjectElevation * 304.8, 1),
                ["elevationMm"] = Math.Round(l.DisplayElevation * 304.8, 1)
            }));

            var itemArray = new JArray(ordered.Skip(req.Offset).Take(req.Limit).Select(fi =>
            {
                bool finishedOpening = LevelRebindingService.IsFinishedOpening(fi);
                string levelName = (doc.GetElement(fi.LevelId) as Level)?.Name ?? string.Empty;
                return new JObject
                {
                    ["uniqueId"] = fi.UniqueId,
                    ["familyName"] = fi.Symbol?.Family?.Name ?? string.Empty,
                    ["typeName"] = fi.Symbol?.Name ?? string.Empty,
                    ["kind"] = finishedOpening ? "opening" : "task",
                    ["levelName"] = levelName,
                    ["pinned"] = fi.Pinned,
                    ["inGroup"] = !fi.GroupId.Equals(ElementId.InvalidElementId)
                };
            }));

            return new JObject
            {
                ["scope"] = req.Scope,
                ["levelCount"] = levels.Count,
                ["levels"] = levelArray,
                ["taskCount"] = taskCount,
                ["finishedOpeningCount"] = openingCount,
                ["totalCount"] = ordered.Count,
                ["offset"] = req.Offset,
                ["limit"] = req.Limit,
                ["items"] = itemArray
            };
        }

        private static void ValidateTargetLevel(Document doc, AssistantRefreshRequest req)
        {
            if (req.RebindToSelectedLevel && !(doc.GetElement(req.TargetLevelUniqueId) is Level))
                throw new ArgumentException("Целевой уровень не найден: " + req.TargetLevelUniqueId);
        }

        private static JObject Preview(Document doc, AssistantRefreshRequest req)
        {
            ValidateTargetLevel(doc, req);
            List<FamilyInstance> targets = ResolveTargets(doc, req, out int taskCount, out int openingCount);
            if (targets.Count == 0)
                throw new InvalidOperationException("В указанной области не найдены задания или отверстия.");

            string fingerprint = ComputeFingerprint(doc, req, targets);
            var runner = new GloryHoleRefreshElevationsCommand();
            RebindReport report = runner.ExecuteHeadless(
                doc,
                targets,
                req.RebindToLevels,
                req.SelectedOnly,
                req.RebindToSelectedLevel,
                req.TargetLevelUniqueId,
                req.RoundElevation,
                req.ElevationStepMm,
                req.RoundLocation,
                req.LocationStepMm,
                dryRun: true);

            if (!string.IsNullOrEmpty(report.Failure))
                throw new InvalidOperationException(report.Failure);

            int plannedCount = req.RebindToLevels ? (report.Changed + report.Unchanged) : report.Refreshed;
            bool readyToApply = report.RollbackVerified && plannedCount > 0;

            var confirmationRows = new JArray
            {
                new JObject { ["label"] = "Область", ["detail"] = req.SelectedOnly ? $"Выбранные элементы ({targets.Count} шт.)" : $"Весь проект (заданий: {taskCount}, отверстий: {openingCount})" },
                new JObject { ["label"] = "Округление отметок / XY", ["detail"] = $"{(req.RoundElevation ? req.ElevationStepMm.ToString(CultureInfo.InvariantCulture) + " мм" : "выкл")} / {(req.RoundLocation ? req.LocationStepMm.ToString(CultureInfo.InvariantCulture) + " мм" : "выкл")}" },
                new JObject { ["label"] = "Перепривязка к уровням", ["detail"] = !req.RebindToLevels ? "отключена" : req.RebindToSelectedLevel ? "к выбранному уровню (вкл. пересоздание вырезанных при необходимости)" : "к ближайшему уровню для заданий" },
                new JObject { ["label"] = "К обновлению / пропуску", ["detail"] = $"{plannedCount} / {report.SkippedIds.Count}" }
            };
            if (req.RebindToLevels)
            {
                confirmationRows.Add(new JObject
                {
                    ["label"] = "Перепривязано / пересоздано / без изменений",
                    ["detail"] = $"{report.Changed} / {report.Recreated} / {report.Unchanged}"
                });
            }

            return new JObject
            {
                ["readyToApply"] = readyToApply,
                ["rollbackVerified"] = report.RollbackVerified,
                ["plannedCount"] = plannedCount,
                ["changed"] = report.Changed,
                ["recreated"] = report.Recreated,
                ["restored"] = report.Restored,
                ["unchanged"] = report.Unchanged,
                ["refreshed"] = report.Refreshed,
                ["skippedCount"] = report.SkippedIds.Count,
                ["reasons"] = JObject.FromObject(report.Reasons),
                ["details"] = new JArray(report.Details.Take(50)),
                ["updaterRestoreFailure"] = report.UpdaterRestoreFailure ?? string.Empty,
                ["planFingerprint"] = readyToApply ? fingerprint : string.Empty,
                ["confirmationRows"] = confirmationRows,
                ["warnings"] = new JArray(report.Reasons.Select(kv => $"{kv.Value} — {kv.Key}")),
                ["message"] = $"Пробное обновление отметок: обработано {plannedCount}, пропущено {report.SkippedIds.Count} (откачено без сохранения)."
            };
        }

        private static JObject Apply(Document doc, AssistantRefreshRequest req, out string? driftError)
        {
            driftError = null;
            ValidateTargetLevel(doc, req);
            List<FamilyInstance> targets = ResolveTargets(doc, req, out _, out _);
            string fingerprint = ComputeFingerprint(doc, req, targets);
            if (!string.Equals(fingerprint, req.ExpectedFingerprint, StringComparison.Ordinal))
            {
                driftError = "Состав элементов, их уровни, положение или параметры обновления изменились после предпросмотра. Повторите preview.";
                return new JObject();
            }

            var runner = new GloryHoleRefreshElevationsCommand();
            RebindReport report = runner.ExecuteHeadless(
                doc,
                targets,
                req.RebindToLevels,
                req.SelectedOnly,
                req.RebindToSelectedLevel,
                req.TargetLevelUniqueId,
                req.RoundElevation,
                req.ElevationStepMm,
                req.RoundLocation,
                req.LocationStepMm,
                dryRun: false);

            if (!string.IsNullOrEmpty(report.Failure))
                throw new InvalidOperationException(report.Failure);

            int appliedCount = req.RebindToLevels ? (report.Changed + report.Unchanged) : report.Refreshed;
            return new JObject
            {
                ["appliedCount"] = appliedCount,
                ["changed"] = report.Changed,
                ["recreated"] = report.Recreated,
                ["restored"] = report.Restored,
                ["unchanged"] = report.Unchanged,
                ["refreshed"] = report.Refreshed,
                ["skippedCount"] = report.SkippedIds.Count,
                ["reasons"] = JObject.FromObject(report.Reasons),
                ["details"] = new JArray(report.Details.Take(50)),
                ["updaterRestoreFailure"] = report.UpdaterRestoreFailure ?? string.Empty,
                ["planFingerprint"] = fingerprint,
                ["warnings"] = new JArray(report.Reasons.Select(kv => $"{kv.Value} — {kv.Key}")),
                ["message"] = $"Обновление отметок завершено: обработано {appliedCount}, пропущено {report.SkippedIds.Count}."
            };
        }
    }
}
