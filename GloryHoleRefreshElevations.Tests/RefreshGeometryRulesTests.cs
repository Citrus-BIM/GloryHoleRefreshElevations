using System;
using System.IO;
using Autodesk.Revit.DB;
using Xunit;

namespace GloryHoleRefreshElevations.Tests;

public sealed class RefreshGeometryRulesTests
{
    [Fact]
    public void VerticalFacingOrientationOnSlabFallsBackOrthogonalToHandXY()
    {
        var axes = RefreshGeometryRules.ResolveHorizontalSlabAxes(1, 0, 0, 0);
        Assert.Equal((1.0, 0.0), axes.HandXY);
        Assert.Equal((0.0, 1.0), axes.FacingXY);

        var rotated = RefreshGeometryRules.ResolveHorizontalSlabAxes(0.6, 0.8, 0, 0);
        double dot = rotated.HandXY.X * rotated.FacingXY.X + rotated.HandXY.Y * rotated.FacingXY.Y;
        Assert.Equal(0.0, dot, precision: 6);
    }

    [Fact]
    public void ParallelOrSameGridIdsPreventDoubleSlabMove()
    {
        Assert.True(RefreshGeometryRules.AreGridDirectionsParallelOrSame(10, 1, 0, 10, 0, 1));
        Assert.True(RefreshGeometryRules.AreGridDirectionsParallelOrSame(10, 1, 0, 11, -1, 0));
        Assert.False(RefreshGeometryRules.AreGridDirectionsParallelOrSame(10, 1, 0, 11, 0, 1));
    }

    [Fact]
    public void TinyOrInvalidIncrementNeverProducesNaNOrInfinity()
    {
        Assert.False(RefreshGeometryRules.TryRoundToIncrementMm(1.0, 1e-305, out _));
        Assert.False(RefreshGeometryRules.TryRoundToIncrementMm(1.0, 0.0001, out _));
        Assert.True(RefreshGeometryRules.TryRoundToIncrementMm(1.0, 5.0, out double rounded));
        Assert.False(double.IsNaN(rounded));
        Assert.False(double.IsInfinity(rounded));
    }

    [Fact]
    public void SettingsLoadRecoversNullOnCorruptXmlAndSavesAtomically()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "GloryHoleRefreshTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string xmlPath = Path.Combine(tempDir, "GloryHoleRefreshElevationsSettings.xml");
            File.WriteAllText(xmlPath, "<broken");
            Assert.Null(GloryHoleRefreshElevationsSettings.GetSettings(xmlPath));

            var settings = new GloryHoleRefreshElevationsSettings
            {
                RefreshElevationsOptionButtonName = "rbt_SelectedItems",
                RoundHolePositionIncrementValue = "10",
                UpdaterOn = false
            };
            settings.SaveSettings(xmlPath);

            var reloaded = GloryHoleRefreshElevationsSettings.GetSettings(xmlPath);
            Assert.NotNull(reloaded);
            Assert.Equal("rbt_SelectedItems", reloaded!.RefreshElevationsOptionButtonName);
            Assert.Equal("10", reloaded.RoundHolePositionIncrementValue);
            Assert.False(reloaded.UpdaterOn);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void PinnedWallOpeningAtExactIncrementStillRefreshesReports()
    {
        var doc = new Document();
        var level = doc.Add(new Level { Id = new ElementId(1), ProjectElevation = 0.0, Elevation = 3.0 });
        var family = new Family { Id = new ElementId(2), Name = "Отверстие_Стена_Прямоугольное" };
        var symbol = new FamilySymbol { Id = new ElementId(3), Family = family };
        var wall = doc.Add(new Wall { Id = new ElementId(4) });
        double exactOffset = 500.0 / 304.8;
        var opening = doc.Add(new FamilyInstance
        {
            Id = new ElementId(5),
            LevelId = level.Id,
            Host = wall,
            Symbol = symbol,
            Pinned = true,
            Category = new Category { Id = new ElementId(BuiltInCategory.OST_GenericModel) },
            Location = new LocationPoint { Point = new XYZ(0, 0, exactOffset) }
        });

        opening.Put(BuiltInParameter.INSTANCE_ELEVATION_PARAM, new Parameter(StorageType.Double, exactOffset) { IsReadOnly = true });
        opening.Put(new Guid("9f5f7e49-616e-436f-9acc-5305f34b6933"), new Parameter(StorageType.Double, 0.0));
        opening.Put(new Guid("515dc061-93ce-40e4-859a-e29224d80a10"), new Parameter(StorageType.Double, 0.0));

        OpeningElevationService.Refresh(opening, roundHeight: true, mmIncrement: 5.0);

        Assert.Equal(3.0, opening.get_Parameter(new Guid("9f5f7e49-616e-436f-9acc-5305f34b6933")).AsDouble(), precision: 6);
        Assert.Equal(exactOffset, opening.get_Parameter(new Guid("515dc061-93ce-40e4-859a-e29224d80a10")).AsDouble(), precision: 6);
    }
}
