using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;

namespace GloryHoleRefreshElevations
{
    [Autodesk.Revit.Attributes.Transaction(Autodesk.Revit.Attributes.TransactionMode.Manual)]
    class GloryHoleRefreshElevationsCommand : IExternalCommand
    {
        private static readonly Guid heightOfBaseLevelGuid = new Guid("9f5f7e49-616e-436f-9acc-5305f34b6933");
        private static readonly Guid levelOffsetGuid = new Guid("515dc061-93ce-40e4-859a-e29224d80a10");
        private static readonly Guid intersectionPointWidthGuid = new Guid("8f2e4f93-9472-4941-a65d-0ac468fd6a5d");
        private static readonly Guid intersectionPointHeightGuid = new Guid("da753fe3-ecfa-465b-9a2c-02f55d0c2ff1");

        private static readonly Guid gh_FamilyCode = new Guid("40bbbf16-4b6a-45e8-9896-620bb448db96");

        // Список допустимых значений параметра типа
        private static readonly HashSet<string> validCodes = new HashSet<string>
        {
            "111", "113", "115", // Пересечение_Стена_Прямоугольное
            "112", "114", "116", // Пересечение_Стена_Круглое
            "121", "123",        // Пересечение_Плита_Прямоугольное
            "122", "124",        // Пересечение_Плита_Круглое
            "126",               // Отверстие_Стена_Круглое
            "221", "223",        // Отверстие_Плита_Прямоугольное
            "222", "224"         // Отверстие_Плита_Круглое
        };

        // Список допустимых семейств
        private static readonly HashSet<string> validFamilies = new HashSet<string>
        {
            "Пересечение_Стена_Прямоугольное",
            "Пересечение_Стена_Круглое",
            "Пересечение_Плита_Прямоугольное",
            "Пересечение_Плита_Круглое",
            "Отверстие_Стена_Прямоугольное",
            "Отверстие_Стена_Круглое",
            "Отверстие_Плита_Прямоугольное",
            "Отверстие_Плита_Круглое",
            "Гильза_Стена",
            "Гильза_Плита"
        };

        private const double MM_PER_FOOT = 304.8;
        private const double PERP_TOL = 1e-3;
        private const double PREFER_HOST_MAX_DISTANCE_MM = 2000; 

        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try { return ExecuteCore(commandData); }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException) { return Result.Cancelled; }
            catch (Exception ex)
            {
                var dialog = new TaskDialog("Обновить отметки")
                {
                    MainInstruction = "Не удалось выполнить обновление.",
                    MainContent = ex is NullReferenceException
                        ? "Не удалось прочитать данные элементов или настроек. Подробности доступны ниже."
                        : ex.Message,
                    ExpandedContent = ex.ToString(),
                    MainIcon = TaskDialogIcon.TaskDialogIconWarning,
                    CommonButtons = TaskDialogCommonButtons.Close
                };
                dialog.Show();
                return Result.Cancelled;
            }
        }

        private Result ExecuteCore(ExternalCommandData commandData)
        {
            try { _ = GetPluginStartInfoAsync(); } catch { }

            UIDocument? uidoc = commandData?.Application?.ActiveUIDocument;
            Document? doc = uidoc?.Document;
            if (doc == null || doc.IsReadOnly || doc.IsFamilyDocument)
            {
                TaskDialog.Show("Обновить отметки", "Откройте модель проекта, доступную для изменения.");
                return Result.Cancelled;
            }
            Selection sel = uidoc!.Selection;

            GloryHoleRefreshElevationsWPF gloryHoleRefreshElevationsWPF = new GloryHoleRefreshElevationsWPF(LevelRebindingService.CollectLevels(doc));
            new WindowInteropHelper(gloryHoleRefreshElevationsWPF).Owner = commandData!.Application.MainWindowHandle;
            gloryHoleRefreshElevationsWPF.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            gloryHoleRefreshElevationsWPF.ShowDialog();
            if (gloryHoleRefreshElevationsWPF.DialogResult != true)
                return Result.Cancelled;

            string refreshElevationsOptionButtonName = gloryHoleRefreshElevationsWPF.RefreshElevationsOptionButtonName;
            string roundHolesPositionButtonName = gloryHoleRefreshElevationsWPF.RoundHolesPositionButtonName;
            double roundHolePositionIncrement = gloryHoleRefreshElevationsWPF.RoundHolePositionIncrement;

            string roundHolesLocationButtonName = gloryHoleRefreshElevationsWPF.RoundHolesLocationButtonName;
            double roundHoleLocationIncrement = gloryHoleRefreshElevationsWPF.RoundHoleLocationIncrement;
            bool rebind = gloryHoleRefreshElevationsWPF.RebindToLevels;
            bool selectedOnly = refreshElevationsOptionButtonName == "rbt_SelectedItems";
            bool manual = gloryHoleRefreshElevationsWPF.RebindToSelectedLevel;
            string targetLevelId = gloryHoleRefreshElevationsWPF.SelectedRebindLevelUniqueId;

            double preferHostMaxDistFt = MmToFt(PREFER_HOST_MAX_DISTANCE_MM);
            List<GridLine2D> gridLines = roundHolesLocationButtonName == "radioButton_RoundHolesLocationYes"
                ? CollectAllGridLinesInHostXY(doc)
                : new List<GridLine2D>();

            List<FamilyInstance> intersectionPointFamilyInstanceList = null;
            List<FamilyInstance> intersectionPointWeandrevitList = null;

            if (refreshElevationsOptionButtonName == "rbt_AllProject")
            {
                (intersectionPointFamilyInstanceList, intersectionPointWeandrevitList) = CollectAllEligibleElements(doc);
            }
            else
            {
                HolesSelectionFilter holesSelectionFilter = new HolesSelectionFilter();
                var preselected = sel.GetElementIds().Select(id => doc.GetElement(id)).ToList();
                var selectedInstances = preselected.Where(element => element != null && holesSelectionFilter.AllowElement(element))
                    .OfType<FamilyInstance>().ToList();
                if (!OpeningRecreationUiPolicy.CanUsePreselection(preselected.Count, selectedInstances.Count))
                {
                    try
                    {
                        selectedInstances = sel.PickObjects(ObjectType.Element, holesSelectionFilter, "Выберите задания и отверстия.")
                            .Select(reference => doc.GetElement(reference)).OfType<FamilyInstance>().ToList();
                    }
                    catch (Autodesk.Revit.Exceptions.OperationCanceledException)
                    {
                        return Result.Cancelled;
                    }
                }

                intersectionPointFamilyInstanceList = new List<FamilyInstance>();
                intersectionPointWeandrevitList = new List<FamilyInstance>();

                foreach (FamilyInstance fi in selectedInstances)
                {
                    if (IsCategory(fi, BuiltInCategory.OST_GenericModel))
                        intersectionPointFamilyInstanceList.Add(fi);
                    else if (IsCategory(fi, BuiltInCategory.OST_Windows))
                        intersectionPointWeandrevitList.Add(fi);
                }
            }

            var report = RunRefreshPipeline(
                doc,
                intersectionPointFamilyInstanceList.Concat(intersectionPointWeandrevitList),
                gridLines,
                preferHostMaxDistFt,
                rebind,
                selectedOnly,
                manual,
                targetLevelId,
                roundHolesPositionButtonName == "radioButton_RoundHolesPositionYes",
                roundHolePositionIncrement,
                roundHolesLocationButtonName == "radioButton_RoundHolesLocationYes",
                roundHoleLocationIncrement,
                dryRun: false);
            ShowReport(report, sel, rebind);
            return report.Failure == null ? Result.Succeeded : Result.Cancelled;
        }

        internal static bool IsEligibleGenericTaskOrHole(FamilyInstance ip)
        {
            string? familyName = ip?.Symbol?.Family?.Name;
            if (string.IsNullOrWhiteSpace(familyName))
                return false;
            if (validFamilies.Contains(familyName!))
                return true;
            string? familyCode = ip!.Symbol!.get_Parameter(gh_FamilyCode)?.AsString()?.Trim();
            return !string.IsNullOrWhiteSpace(familyCode) && validCodes.Contains(familyCode!);
        }

        internal static bool IsEligibleWindowOpening(FamilyInstance ip) =>
            ip != null && IsCategory(ip, BuiltInCategory.OST_Windows)
            && OpeningRebindingRules.IsWindowFamily(ip.Symbol?.Family?.Name);

        internal static bool IsEligibleElement(FamilyInstance ip)
        {
            if (ip == null || !ip.IsValidObject)
                return false;
            if (IsCategory(ip, BuiltInCategory.OST_GenericModel))
                return IsEligibleGenericTaskOrHole(ip);
            return IsEligibleWindowOpening(ip);
        }

        internal static (List<FamilyInstance> GenericItems, List<FamilyInstance> WindowOpenings) CollectAllEligibleElements(Document doc)
        {
            List<FamilyInstance> generic = new FilteredElementCollector(doc)
                .OfCategory(BuiltInCategory.OST_GenericModel)
                .OfClass(typeof(FamilyInstance))
                .WhereElementIsNotElementType()
                .Cast<FamilyInstance>()
                .Where(IsEligibleGenericTaskOrHole)
                .ToList();

            List<FamilyInstance> windows = new FilteredElementCollector(doc)
                .OfCategory(BuiltInCategory.OST_Windows)
                .OfClass(typeof(FamilyInstance))
                .WhereElementIsNotElementType()
                .Cast<FamilyInstance>()
                .Where(ip => OpeningRebindingRules.IsWindowFamily(ip.Symbol?.Family?.Name))
                .ToList();

            return (generic, windows);
        }

        internal RebindReport ExecuteHeadless(
            Document doc,
            IEnumerable<FamilyInstance> instances,
            bool rebind,
            bool selectedScope,
            bool manual,
            string targetLevelUniqueId,
            bool roundElevation,
            double elevationStepMm,
            bool roundLocation,
            double locationStepMm,
            bool dryRun)
        {
            double preferHostMaxDistFt = MmToFt(PREFER_HOST_MAX_DISTANCE_MM);
            List<GridLine2D> gridLines = roundLocation
                ? CollectAllGridLinesInHostXY(doc)
                : new List<GridLine2D>();

            return RunRefreshPipeline(
                doc,
                instances,
                gridLines,
                preferHostMaxDistFt,
                rebind,
                selectedScope,
                manual,
                targetLevelUniqueId,
                roundElevation,
                elevationStepMm,
                roundLocation,
                locationStepMm,
                dryRun);
        }

        private RebindReport RunRefreshPipeline(
            Document doc,
            IEnumerable<FamilyInstance> instances,
            List<GridLine2D> gridLines,
            double preferHostMaxDistFt,
            bool rebind,
            bool selectedOnly,
            bool manual,
            string targetLevelId,
            bool roundHeight,
            double elevationStepMm,
            bool roundLocation,
            double locationStepMm,
            bool dryRun)
        {
            string heightOption = roundHeight ? "radioButton_RoundHolesPositionYes" : "radioButton_RoundHolesPositionNo";
            string locationOption = roundLocation ? "radioButton_RoundHolesLocationYes" : "radioButton_RoundHolesLocationNo";
            Action<FamilyInstance> refresh = instance =>
            {
                bool opening = LevelRebindingService.IsFinishedOpening(instance);
                if (opening && rebind && !OpeningRecreationUiPolicy.CanRecreate(rebind, selectedOnly, manual, targetLevelId))
                    throw new InvalidOperationException("Для перепривязки готовых отверстий выберите элементы и целевой уровень.");
                string heightMode = OpeningRecreationUiPolicy.ShouldRound(heightOption == "radioButton_RoundHolesPositionYes", opening, rebind)
                    ? "radioButton_RoundHolesPositionYes" : "radioButton_RoundHolesPositionNo";
                string locationMode = OpeningRecreationUiPolicy.ShouldRound(locationOption == "radioButton_RoundHolesLocationYes", opening, rebind)
                    ? "radioButton_RoundHolesLocationYes" : "radioButton_RoundHolesLocationNo";
                if (IsCategory(instance, BuiltInCategory.OST_Windows))
                    RefreshWeandrevit(instance, heightMode, elevationStepMm);
                else
                    RefreshIntersection(doc, instance, gridLines, preferHostMaxDistFt,
                        heightMode, elevationStepMm, locationMode, locationStepMm);
            };
            return LevelRebindingService.Execute(
                doc,
                instances,
                rebind,
                selectedOnly,
                manual,
                targetLevelId,
                refresh,
                roundHeight,
                roundLocation,
                dryRun: dryRun);
        }

        private void RefreshIntersection(Document doc, FamilyInstance intersectionPoint,
            List<GridLine2D> gridLines, double preferHostMaxDistFt,
            string roundHolesPositionButtonName, double roundHolePositionIncrement,
            string roundHolesLocationButtonName, double roundHoleLocationIncrement)
        {
            if (intersectionPoint?.Symbol?.Family == null)
                throw new InvalidOperationException("Отсутствуют данные семейства элемента.");

            bool finished = LevelRebindingService.IsFinishedOpening(intersectionPoint);
            var profile = finished ? OpeningElevationService.GetProfile(intersectionPoint)
                : RebindLevelRules.GetProfile(intersectionPoint.Symbol.get_Parameter(gh_FamilyCode)?.AsString(),
                    intersectionPoint.Symbol.Family.Name);
            if (profile == RebindTaskProfile.Unsupported)
                throw new InvalidOperationException("Неподдерживаемое или противоречивое семейство элемента.");
            bool slab = RebindLevelRules.IsSlab(profile);
            bool roundHeight = roundHolesPositionButtonName == "radioButton_RoundHolesPositionYes";

            if (roundHolesLocationButtonName == "radioButton_RoundHolesLocationYes"
                && !intersectionPoint.Pinned
                && intersectionPoint.Location is LocationPoint location)
            {
                bool alignByEdges = profile == RebindTaskProfile.WallRectangular || profile == RebindTaskProfile.SlabRectangular;
                if (slab)
                    RoundHolesPositionInSlabs(doc, gridLines, preferHostMaxDistFt, roundHoleLocationIncrement,
                        location.Point, intersectionPoint, alignByEdges);
                else
                    RoundHolesPositionInWalls(doc, gridLines, preferHostMaxDistFt, roundHoleLocationIncrement,
                        location.Point, intersectionPoint, alignByEdges);
            }

            if (finished)
            {
                OpeningElevationService.Refresh(intersectionPoint, roundHeight, roundHolePositionIncrement);
            }
            else
            {
                var baseLevel = doc.GetElement(intersectionPoint.LevelId) as Level;
                if (baseLevel == null)
                    throw new InvalidOperationException("Не задан уровень. Включите «Перепривязать к уровням».");
                var reportOffset = RequiredParameter(intersectionPoint.get_Parameter(levelOffsetGuid),
                    "ADSK_Размер_Смещение от уровня");
                var baseHeight = RequiredParameter(intersectionPoint.get_Parameter(heightOfBaseLevelGuid),
                    "Рзм.ВысотаБазовогоУровня");
                if (!baseHeight.IsReadOnly)
                    baseHeight.Set(baseLevel.Elevation);

                if (slab)
                {
                    double slabOffset = NativeOffset(intersectionPoint, BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM) - 50 / 304.8;
                    if (!reportOffset.IsReadOnly)
                        reportOffset.Set(slabOffset);
                }
                else
                {
                    Parameter nativeParam = RequiredParameter(
                        intersectionPoint.get_Parameter(BuiltInParameter.INSTANCE_ELEVATION_PARAM),
                        "Смещение от уровня");
                    double offset = nativeParam.AsDouble();
                    if (roundHeight && !intersectionPoint.Pinned && !nativeParam.IsReadOnly)
                    {
                        double rounded = RoundToIncrement(offset, roundHolePositionIncrement);
                        if (Math.Abs(rounded - offset) > RebindLevelRules.Tolerance && nativeParam.Set(rounded))
                        {
                            doc.Regenerate();
                            offset = nativeParam.AsDouble();
                        }
                    }
                    if (!reportOffset.IsReadOnly)
                        reportOffset.Set(offset);
                }
            }
        }

        private void RefreshWeandrevit(FamilyInstance intersectionPoint,
            string roundHolesPositionButtonName, double roundHolePositionIncrement)
        {
            OpeningElevationService.Refresh(intersectionPoint,
                roundHolesPositionButtonName == "radioButton_RoundHolesPositionYes", roundHolePositionIncrement);
        }
        private static Parameter RequiredParameter(Parameter? parameter, string name)
        {
            if (parameter == null)
                throw new InvalidOperationException("Отсутствует параметр «" + name + "». Проверьте семейство элемента.");
            if (parameter.StorageType != StorageType.Double)
                throw new InvalidOperationException("Неверный тип параметра «" + name + "».");
            return parameter;
        }

        private static double NativeOffset(FamilyInstance instance, BuiltInParameter parameter)
        {
            return RequiredParameter(instance.get_Parameter(parameter), "Смещение от уровня").AsDouble();
        }

        private static void ShowReport(RebindReport report, Selection selection, bool rebind)
        {
            if (!rebind && report.Failure == null && report.UpdaterRestoreFailure == null && report.SkippedIds.Count == 0)
                return;

            string? content = report.Failure;
            if (content == null)
            {
                content = rebind
                    ? "Перепривязано: " + report.Changed + " (из них пересоздано: " + report.Recreated
                        + "; без исходного уровня: " + report.Restored + ").\n"
                        + "Уровень уже подходил: " + report.Unchanged + ".\n"
                    : "Обновлено: " + report.Refreshed + ".\n";
                content += "Пропущено: " + report.SkippedIds.Count + ".";
                if (report.Reasons.Count > 0)
                    content += "\n\n" + string.Join("\n", report.Reasons.Take(6).Select(p => p.Value + " — " + p.Key));
                if (report.Reasons.Count > 6) content += "\nОстальные причины — в подробностях.";
            }
            if (report.UpdaterRestoreFailure != null)
                content += "\n\nНе удалось восстановить автоматическое обновление: "
                    + report.UpdaterRestoreFailure + "\nПерезапустите Revit перед дальнейшей работой.";

            var dialog = new TaskDialog("Обновить отметки")
            {
                MainInstruction = report.Failure == null ? "Обновление завершено" : "Обновление отменено",
                MainContent = content,
                ExpandedContent = string.Join("\n", report.Details),
                CommonButtons = TaskDialogCommonButtons.Close
            };
            if (report.Failure == null && report.SkippedIds.Count > 0)
                dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Выделить пропущенные элементы");
            if (dialog.Show() == TaskDialogResult.CommandLink1)
            {
                // Model changes are already committed; a view/selection error must not undo them.
                try { selection.SetElementIds(report.SkippedIds); }
                catch (Exception ex) { TaskDialog.Show("Обновить отметки", "Не удалось выделить элементы: " + ex.Message); }
            }
        }

        private double RoundToIncrement(double value, double increment)
        {
            return RefreshGeometryRules.TryRoundToIncrementMm(value, increment, out double rounded)
                ? rounded
                : value;
        }

        private static bool IsCategory(Element element, BuiltInCategory builtInCategory)
        {
            ElementId? categoryId = element?.Category?.Id;
            return categoryId != null && categoryId.Equals(new ElementId(builtInCategory));
        }

        private static double MmToFt(double mm) => mm / MM_PER_FOOT;

        // ====== Grid helpers (Host + Links) ======

        private sealed class GridLine2D
        {
            public Line Line2D { get; }
            public bool IsHost { get; }
            public ElementId SourceGridId { get; }

            public GridLine2D(Line line2D, bool isHost, ElementId sourceGridId)
            {
                Line2D = line2D;
                IsHost = isHost;
                SourceGridId = sourceGridId;
            }
        }

        private static XYZ ToXY(XYZ p) => new XYZ(p.X, p.Y, 0);

        private static XYZ SafeNormalize2D(XYZ v, XYZ fallback)
        {
            var v2 = new XYZ(v.X, v.Y, 0);
            return v2.GetLength() < 1e-9 ? fallback : v2.Normalize();
        }

        private static XYZ ProjectPointToUnboundLine2D(XYZ p2d, XYZ lineOrigin2d, XYZ dir2dUnit)
        {
            double t = (p2d - lineOrigin2d).DotProduct(dir2dUnit);
            return lineOrigin2d + dir2dUnit * t;
        }

        private static double DistancePointToUnboundLine2D(XYZ p2d, XYZ lineOrigin2d, XYZ dir2dUnit)
        {
            var proj = ProjectPointToUnboundLine2D(p2d, lineOrigin2d, dir2dUnit);
            return (proj - p2d).GetLength();
        }

        private static GridLine2D ToUnbound2D(Line boundLine, bool isHost, ElementId gridId)
        {
            var p0 = ToXY(boundLine.GetEndPoint(0));
            var p1 = ToXY(boundLine.GetEndPoint(1));
            var dir = (p1 - p0);
            if (dir.GetLength() < 1e-9) return null;

            var unbound = Line.CreateUnbound(p0, dir.Normalize());
            return new GridLine2D(unbound, isHost, gridId);
        }

        private static List<GridLine2D> CollectAllGridLinesInHostXY(Document hostDoc)
        {
            var res = new List<GridLine2D>();

            // Host grids
            var hostGrids = new FilteredElementCollector(hostDoc)
                .OfCategory(BuiltInCategory.OST_Grids)
                .OfClass(typeof(Grid))
                .Cast<Grid>();

            foreach (var g in hostGrids)
            {
                if (g.Curve is not Line l) continue;
                var gl = ToUnbound2D(l, isHost: true, g.Id);
                if (gl != null) res.Add(gl);
            }

            // Link grids
            var links = new FilteredElementCollector(hostDoc)
                .OfClass(typeof(RevitLinkInstance))
                .Cast<RevitLinkInstance>();

            foreach (var link in links)
            {
                var linkDoc = link.GetLinkDocument();
                if (linkDoc == null) continue;

                Transform tr = link.GetTotalTransform();

                var linkGrids = new FilteredElementCollector(linkDoc)
                    .OfCategory(BuiltInCategory.OST_Grids)
                    .OfClass(typeof(Grid))
                    .Cast<Grid>();

                foreach (var g in linkGrids)
                {
                    if (g.Curve is not Line l) continue;

                    XYZ p0 = tr.OfPoint(l.GetEndPoint(0));
                    XYZ p1 = tr.OfPoint(l.GetEndPoint(1));

                    var p0xy = ToXY(p0);
                    var p1xy = ToXY(p1);
                    var dir = (p1xy - p0xy);
                    if (dir.GetLength() < 1e-9) continue;

                    var unbound2d = Line.CreateUnbound(p0xy, dir.Normalize());
                    res.Add(new GridLine2D(unbound2d, isHost: false, g.Id));
                }
            }

            return res;
        }

        private static GridLine2D GetClosestPerpendicularGridLinePreferHost(
            List<GridLine2D> allLines,
            XYZ pointWorld,
            XYZ orientationWorld,
            double preferHostMaxDistanceFt)
        {
            if (allLines == null || allLines.Count == 0) return null;

            XYZ p = ToXY(pointWorld);
            XYZ o = SafeNormalize2D(orientationWorld, XYZ.BasisX);

            GridLine2D bestHost = null;
            double bestHostDist = double.MaxValue;

            GridLine2D bestAny = null;
            double bestAnyDist = double.MaxValue;

            foreach (var gl in allLines)
            {
                if (gl?.Line2D == null) continue;

                XYZ dir = SafeNormalize2D(gl.Line2D.Direction, XYZ.BasisY);

                double dot = Math.Abs(dir.DotProduct(o));
                if (dot > PERP_TOL) continue;

                XYZ lineOrigin = ToXY(gl.Line2D.Origin);
                double dist = DistancePointToUnboundLine2D(p, lineOrigin, dir);

                if (dist < bestAnyDist)
                {
                    bestAnyDist = dist;
                    bestAny = gl;
                }

                if (gl.IsHost && dist < bestHostDist)
                {
                    bestHostDist = dist;
                    bestHost = gl;
                }
            }

            if (bestHost != null && bestHostDist <= preferHostMaxDistanceFt)
                return bestHost;

            return bestAny ?? bestHost;
        }

        // ====== Alignment ======

        private void RoundHolesPositionInWalls(
            Document doc,
            List<GridLine2D> gridLines,
            double preferHostMaxDistFt,
            double roundHolePosition,
            XYZ originIntersectionCurve,
            FamilyInstance intersectionPoint,
            bool alignByEdges)
        {
            doc.Regenerate();

            var closest = GetClosestPerpendicularGridLinePreferHost(
                gridLines, originIntersectionCurve, intersectionPoint.HandOrientation, preferHostMaxDistFt);

            if (closest?.Line2D == null)
                return;

            XYZ originXY = ToXY(originIntersectionCurve);
            XYZ handXY = SafeNormalize2D(intersectionPoint.HandOrientation, XYZ.BasisX);

            XYZ lineOrigin = ToXY(closest.Line2D.Origin);
            XYZ lineDir = SafeNormalize2D(closest.Line2D.Direction, XYZ.BasisY);

            XYZ pointToProject = originXY;

            if (alignByEdges)
            {
                double width = intersectionPoint.get_Parameter(intersectionPointWidthGuid)?.AsDouble() ?? 0;
                if (width > 1e-9)
                {
                    XYZ leftEdgeXY = originXY - handXY * (width / 2);
                    XYZ rightEdgeXY = originXY + handXY * (width / 2);

                    XYZ leftProj = ProjectPointToUnboundLine2D(leftEdgeXY, lineOrigin, lineDir);
                    XYZ rightProj = ProjectPointToUnboundLine2D(rightEdgeXY, lineOrigin, lineDir);

                    double leftDist = (leftProj - leftEdgeXY).GetLength();
                    double rightDist = (rightProj - rightEdgeXY).GetLength();

                    pointToProject = leftDist <= rightDist ? leftEdgeXY : rightEdgeXY;
                }
            }

            XYZ proj = ProjectPointToUnboundLine2D(pointToProject, lineOrigin, lineDir);
            double currentDistance = (proj - pointToProject).GetLength();

            double targetDistance = RoundToIncrement(currentDistance, roundHolePosition);
            double delta = targetDistance - currentDistance;

            if (Math.Abs(delta) < 1e-9)
                return;

            XYZ moveDir = proj - pointToProject;
            if (moveDir.GetLength() < 1e-9)
                return;

            XYZ finalMoveXY = moveDir.Normalize() * delta;

            ElementTransformUtils.MoveElement(doc, intersectionPoint.Id, -finalMoveXY);
        }

        private void RoundHolesPositionInSlabs(
            Document doc,
            List<GridLine2D> gridLines,
            double preferHostMaxDistFt,
            double roundHolePosition,
            XYZ originIntersectionCurve,
            FamilyInstance intersectionPoint,
            bool alignByEdges)
        {
            doc.Regenerate();

            XYZ originXY = ToXY(originIntersectionCurve);

            var axes = RefreshGeometryRules.ResolveHorizontalSlabAxes(
                intersectionPoint.HandOrientation.X, intersectionPoint.HandOrientation.Y,
                intersectionPoint.FacingOrientation.X, intersectionPoint.FacingOrientation.Y);
            XYZ handXY = new XYZ(axes.HandXY.X, axes.HandXY.Y, 0);
            XYZ facingXY = new XYZ(axes.FacingXY.X, axes.FacingXY.Y, 0);

            var gridHand = GetClosestPerpendicularGridLinePreferHost(
                gridLines, originIntersectionCurve, handXY, preferHostMaxDistFt);

            var gridFacing = GetClosestPerpendicularGridLinePreferHost(
                gridLines, originIntersectionCurve, facingXY, preferHostMaxDistFt);

            if (gridHand?.Line2D != null && gridFacing?.Line2D != null)
            {
                long? handGridId = GetGridIdValue(gridHand.SourceGridId);
                long? facingGridId = GetGridIdValue(gridFacing.SourceGridId);
                if (RefreshGeometryRules.AreGridDirectionsParallelOrSame(
                    handGridId, gridHand.Line2D.Direction.X, gridHand.Line2D.Direction.Y,
                    facingGridId, gridFacing.Line2D.Direction.X, gridFacing.Line2D.Direction.Y))
                {
                    gridFacing = null;
                }
            }

            if (gridHand?.Line2D == null && gridFacing?.Line2D == null)
                return;

            XYZ finalMoveXY = XYZ.Zero;

            void AccumulateMove(GridLine2D gl, Func<XYZ> pickEdgePoint)
            {
                if (gl?.Line2D == null) return;

                XYZ lineOrigin = ToXY(gl.Line2D.Origin);
                XYZ lineDir = SafeNormalize2D(gl.Line2D.Direction, XYZ.BasisY);

                XYZ pointToProject = alignByEdges ? pickEdgePoint() : originXY;

                XYZ proj = ProjectPointToUnboundLine2D(pointToProject, lineOrigin, lineDir);
                double currentDistance = (proj - pointToProject).GetLength();

                double targetDistance = RoundToIncrement(currentDistance, roundHolePosition);
                double delta = targetDistance - currentDistance;

                if (Math.Abs(delta) < 1e-9) return;

                XYZ moveDir = proj - pointToProject;
                if (moveDir.GetLength() < 1e-9) return;

                finalMoveXY += moveDir.Normalize() * delta;
            }

            // Hand (ширина)
            AccumulateMove(
                gridHand,
                () =>
                {
                    double width = intersectionPoint.get_Parameter(intersectionPointWidthGuid)?.AsDouble() ?? 0;
                    if (width < 1e-9 || gridHand?.Line2D == null) return originXY;

                    XYZ left = originXY - handXY * (width / 2);
                    XYZ right = originXY + handXY * (width / 2);

                    XYZ lineOrigin = ToXY(gridHand.Line2D.Origin);
                    XYZ lineDir = SafeNormalize2D(gridHand.Line2D.Direction, XYZ.BasisY);

                    XYZ leftProj = ProjectPointToUnboundLine2D(left, lineOrigin, lineDir);
                    XYZ rightProj = ProjectPointToUnboundLine2D(right, lineOrigin, lineDir);

                    double leftDist = (leftProj - left).GetLength();
                    double rightDist = (rightProj - right).GetLength();

                    return leftDist <= rightDist ? left : right;
                });

            // Facing (высота)
            AccumulateMove(
                gridFacing,
                () =>
                {
                    double height = intersectionPoint.get_Parameter(intersectionPointHeightGuid)?.AsDouble() ?? 0;
                    if (height < 1e-9 || gridFacing?.Line2D == null) return originXY;

                    XYZ front = originXY + facingXY * (height / 2);
                    XYZ back = originXY - facingXY * (height / 2);

                    XYZ lineOrigin = ToXY(gridFacing.Line2D.Origin);
                    XYZ lineDir = SafeNormalize2D(gridFacing.Line2D.Direction, XYZ.BasisY);

                    XYZ frontProj = ProjectPointToUnboundLine2D(front, lineOrigin, lineDir);
                    XYZ backProj = ProjectPointToUnboundLine2D(back, lineOrigin, lineDir);

                    double frontDist = (frontProj - front).GetLength();
                    double backDist = (backProj - back).GetLength();

                    return frontDist <= backDist ? front : back;
                });

            if (finalMoveXY.GetLength() > 1e-9)
                ElementTransformUtils.MoveElement(doc, intersectionPoint.Id, -finalMoveXY);
        }

        private static long? GetGridIdValue(ElementId? id)
        {
            if (id == null || id.Equals(ElementId.InvalidElementId))
                return null;
#if R2019 || R2020 || R2021 || R2022 || R2023
            return id.IntegerValue;
#else
            return id.Value;
#endif
        }

        private static async Task GetPluginStartInfoAsync()
        {
            try
            {
                string assemblyLocation = Assembly.GetExecutingAssembly().Location;
                string? assemblyFolderPath = string.IsNullOrWhiteSpace(assemblyLocation)
                    ? null
                    : Path.GetDirectoryName(assemblyLocation);
                string? parentFolder = string.IsNullOrWhiteSpace(assemblyFolderPath)
                    ? null
                    : Path.GetDirectoryName(assemblyFolderPath);
                if (string.IsNullOrWhiteSpace(parentFolder))
                    return;

                string dllPath = Path.Combine(parentFolder, "PluginInfoCollector", "PluginInfoCollector.dll");
                if (!File.Exists(dllPath))
                    return;

                Assembly assembly = Assembly.LoadFrom(dllPath);
                Type? type = assembly.GetType("PluginInfoCollector.InfoCollector");
                if (type == null)
                    return;

                object? instance = Activator.CreateInstance(type);
                var method = type.GetMethod("CollectPluginUsageAsync");
                if (instance == null || method == null)
                    return;

                if (method.Invoke(instance, new object[] { "GloryHoleRefreshElevations", "Обновить отметки" }) is Task task)
                    await task.ConfigureAwait(false);
            }
            catch
            {
                // Telemetry failure must never interrupt command execution.
            }
        }
    }
}
