namespace FloodEngine.Core;

/// <summary>
/// A simple, documented rainfall event. All inputs are scenario assumptions, not measurements.
/// </summary>
/// <param name="RainfallMm">Total rainfall depth over the event (mm).</param>
/// <param name="DurationHours">Event duration (h). Rainfall is assumed uniform in time and space.</param>
/// <param name="RunoffCoefficient">Fraction of rain that becomes surface runoff, 0 to 1.</param>
/// <param name="DrainageCapacityMmPerHour">
/// Depth per hour removed by drains, infiltration and other losses before surface routing (mm/h).
/// One lumped value for the whole domain; there is no network model behind it.
/// </param>
/// <param name="MinPondDepthM">
/// Depressions whose deepest cell is shallower than this are treated as DEM noise and hold no water (m).
/// </param>
public sealed record RainfallScenario(
    double RainfallMm,
    double DurationHours = 1,
    double RunoffCoefficient = 0.8,
    double DrainageCapacityMmPerHour = 0,
    double MinPondDepthM = 0)
{
    /// <summary>Surface runoff depth after losses (mm), never negative.</summary>
    public double RunoffDepthMm => Math.Max(0, RainfallMm * RunoffCoefficient - DrainageCapacityMmPerHour * DurationHours);

    public void Validate()
    {
        if (!double.IsFinite(RainfallMm) || RainfallMm < 0)
            throw new ArgumentOutOfRangeException(nameof(RainfallMm), "Rainfall must be zero or more.");
        if (!double.IsFinite(DurationHours) || DurationHours <= 0)
            throw new ArgumentOutOfRangeException(nameof(DurationHours), "Duration must be above zero.");
        if (!double.IsFinite(RunoffCoefficient) || RunoffCoefficient is < 0 or > 1)
            throw new ArgumentOutOfRangeException(nameof(RunoffCoefficient), "Runoff coefficient must be 0 to 1.");
        if (!double.IsFinite(DrainageCapacityMmPerHour) || DrainageCapacityMmPerHour < 0)
            throw new ArgumentOutOfRangeException(nameof(DrainageCapacityMmPerHour), "Drainage capacity must be zero or more.");
        if (!double.IsFinite(MinPondDepthM) || MinPondDepthM < 0)
            throw new ArgumentOutOfRangeException(nameof(MinPondDepthM), "Minimum pond depth must be zero or more.");
    }
}

/// <summary>A filled depression: a connected group of cells raised to one spill level.</summary>
public sealed record Pond(
    int Id,
    int CellCount,
    double SpillLevelM,
    double CapacityM3,
    double InflowM3,
    double StoredM3,
    double OverflowM3,
    double FillFraction,
    double MaxDepthM,
    int DeepestCellIndex);

/// <summary>Row-major outputs. Null marks NoData.</summary>
public sealed record ScenarioResult(
    double RunoffDepthMm,
    IReadOnlyList<double?> RoutedVolumeM3,
    IReadOnlyList<double?> MeanDischargeM3PerS,
    IReadOnlyList<double?> DepressionDepthM,
    IReadOnlyList<double?> PondedDepthM,
    IReadOnlyList<Pond> Ponds,
    double TotalRunoffM3,
    double TotalStoredM3,
    double TotalLeavingDomainM3);

/// <summary>Scenario numbers for the valid cells inside one reporting sector.</summary>
/// <remarks>
/// Ponds that cross the sector boundary are counted only for the cells inside it, and runoff
/// from outside the sector still reaches it, as with the sector flow counts.
/// </remarks>
public sealed record SectorScenarioSummary(
    string SectorId,
    int ValidCells,
    double RunoffGeneratedM3,
    double PondedVolumeM3,
    double PondedAreaM2,
    int CellsAbove10Cm,
    double MaxPondedDepthM);
