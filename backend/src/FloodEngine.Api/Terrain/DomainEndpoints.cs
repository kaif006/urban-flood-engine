using FloodEngine.Core;

namespace FloodEngine.Api.Terrain;

internal static class DomainEndpoints
{
    private const string SharedDomainId = "gulshan_jauhar";

    public static void MapDomainEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var domain = endpoints.MapGroup($"/api/v1/domains/{SharedDomainId}");
        domain.MapGet("/terrain", ReadTerrainAsync);
        domain.MapGet("/flow", ReadFlowAsync);
        domain.MapGet("/sectors", ReadSectorsAsync);
        domain.MapGet("/scenario", ReadScenarioAsync);
        domain.MapGet("/scenario/sensitivity", ReadSensitivityAsync);
    }

    private const int MaxReportedPonds = 100;

    private static readonly string[] ScenarioLimitations =
    [
        "Screening estimate from a 30 m surface DEM, not a hydrodynamic simulation.",
        "Rainfall is uniform in space and time; runoff coefficient and drainage loss are single scenario assumptions.",
        "Ponded depth is the level that stored volume reaches inside filled depressions; water does not spread beyond them.",
        "No flow velocity, no flood duration and no sewer or drain network are modelled.",
        "Roads and buildings do not change routing.",
        "Not validated against observed flooding."
    ];

    private static async Task<IResult> ReadScenarioAsync(
        RoutingCache cache,
        PostgisSectorReader sectorReader,
        double rainfallMm,
        CancellationToken cancellationToken,
        double durationHours = 1,
        double runoffCoefficient = 0.8,
        double drainageCapacityMmPerHour = 0,
        double minPondDepthM = DefaultMinPondDepthM,
        bool compact = false)
    {
        var scenario = new RainfallScenario(
            rainfallMm, durationHours, runoffCoefficient, drainageCapacityMmPerHour, minPondDepthM);
        var errors = ValidateScenario(scenario);
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        var cached = await cache.GetAsync(SharedDomainId, cancellationToken);
        var dem = cached.Dem;
        var grid = dem.Grid;
        var flow = cached.Flow;
        var result = RainfallRunoff.Run(grid.Rows, grid.Cols, grid.CellSizeM, dem.ElevationM, flow, scenario);
        var masks = await cached.GetSectorsAsync(sectorReader, cancellationToken);
        return BuildScenarioResponse(grid, result, masks, scenario, compact);
    }

    private const double DefaultMinPondDepthM = 0.1;

    private static Dictionary<string, string[]> ValidateScenario(RainfallScenario scenario)
    {
        double rainfallMm = scenario.RainfallMm, durationHours = scenario.DurationHours;
        double runoffCoefficient = scenario.RunoffCoefficient, drainageCapacityMmPerHour = scenario.DrainageCapacityMmPerHour;
        var errors = new Dictionary<string, string[]>();
        if (!double.IsFinite(rainfallMm) || rainfallMm is < 0 or > 1000)
            errors[nameof(rainfallMm)] = ["Use 0 to 1000 mm."];
        if (!double.IsFinite(durationHours) || durationHours is <= 0 or > 168)
            errors[nameof(durationHours)] = ["Use above 0 to 168 hours."];
        if (!double.IsFinite(runoffCoefficient) || runoffCoefficient is < 0 or > 1)
            errors[nameof(runoffCoefficient)] = ["Use 0 to 1."];
        if (!double.IsFinite(drainageCapacityMmPerHour) || drainageCapacityMmPerHour is < 0 or > 500)
            errors[nameof(drainageCapacityMmPerHour)] = ["Use 0 to 500 mm/h."];
        if (!double.IsFinite(scenario.MinPondDepthM) || scenario.MinPondDepthM is < 0 or > 5)
            errors[nameof(RainfallScenario.MinPondDepthM)] = ["Use 0 to 5 m."];
        return errors;
    }

    private static IResult BuildScenarioResponse(
        GridMetadata grid, ScenarioResult result, IReadOnlyList<SectorMask> masks,
        RainfallScenario scenario, bool compact)
    {
        double rainfallMm = scenario.RainfallMm, durationHours = scenario.DurationHours;
        double runoffCoefficient = scenario.RunoffCoefficient, drainageCapacityMmPerHour = scenario.DrainageCapacityMmPerHour;
        var sectors = masks
            .Select(mask => RainfallRunoff.SummarizeSector(mask.SectorId, mask.CellIndices, result, grid.CellSizeM))
            .Select(RoundSector)
            .ToArray();

        var ponds = result.Ponds
            .OrderByDescending(p => p.StoredM3)
            .Take(MaxReportedPonds)
            .ToArray();

        return Results.Ok(new ScenarioResponse(
            grid,
            new ScenarioInfo(rainfallMm, durationHours, runoffCoefficient, drainageCapacityMmPerHour,
                Round(result.RunoffDepthMm, 3), scenario.MinPondDepthM),
            new ScenarioSummary(
                Round(result.TotalRunoffM3, 1), Round(result.TotalStoredM3, 1),
                Round(result.TotalLeavingDomainM3, 1), result.Ponds.Count,
                result.Ponds.Count(p => p.FillFraction >= 1 - 1e-9)),
            sectors,
            ponds,
            compact ? null : RoundAll(result.RoutedVolumeM3, 1),
            compact ? null : RoundAll(result.MeanDischargeM3PerS, 4),
            compact ? null : RoundAll(result.DepressionDepthM, 3),
            RoundAll(result.PondedDepthM, 3),
            ScenarioLimitations));
    }

    private static async Task<IResult> ReadSensitivityAsync(
        RoutingCache cache,
        PostgisSectorReader sectorReader,
        double rainfallMm,
        CancellationToken cancellationToken,
        double durationHours = 1,
        double runoffCoefficient = 0.8,
        double drainageCapacityMmPerHour = 0,
        double minPondDepthM = DefaultMinPondDepthM,
        double sigmaM = 1,
        int runs = 10)
    {
        var scenario = new RainfallScenario(
            rainfallMm, durationHours, runoffCoefficient, drainageCapacityMmPerHour, minPondDepthM);
        var errors = ValidateScenario(scenario);
        if (!double.IsFinite(sigmaM) || sigmaM is < 0 or > 5)
            errors[nameof(sigmaM)] = ["Use 0 to 5 m."];
        if (runs is < 1 or > 30)
            errors[nameof(runs)] = ["Use 1 to 30 runs."];
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        var cached = await cache.GetAsync(SharedDomainId, cancellationToken);
        var grid = cached.Dem.Grid;
        var masks = await cached.GetSectorsAsync(sectorReader, cancellationToken);
        var sectors = masks.Select(mask => new SectorCells(mask.SectorId, mask.CellIndices)).ToArray();

        // CPU-bound; each run reroutes the whole grid.
        var sensitivity = await Task.Run(() => ScenarioSensitivity.Run(
            grid.Rows, grid.Cols, grid.CellSizeM, cached.Dem.ElevationM, scenario, sectors, sigmaM, runs),
            cancellationToken);

        return Results.Ok(new SensitivityResponse(
            grid, sensitivity,
            [
                "The noise is spatially smooth, zero-mean and Gaussian with the stated standard deviation. It is an assumption, not a model of SRTM error.",
                "Ranges are min, median and max over the runs. A wide range means the result depends on DEM error.",
                "Not validated against observed flooding."
            ]));
    }

    private sealed record SensitivityResponse(
        GridMetadata Grid, SensitivityResult Sensitivity, IReadOnlyList<string> Notes);

    private static SectorScenarioSummary RoundSector(SectorScenarioSummary s) => s with
    {
        RunoffGeneratedM3 = Round(s.RunoffGeneratedM3, 1),
        PondedVolumeM3 = Round(s.PondedVolumeM3, 1),
        PondedAreaM2 = Round(s.PondedAreaM2, 0),
        MaxPondedDepthM = Round(s.MaxPondedDepthM, 3)
    };

    private static double Round(double value, int digits) => Math.Round(value, digits);

    private static double?[] RoundAll(IReadOnlyList<double?> values, int digits)
    {
        var rounded = new double?[values.Count];
        for (int i = 0; i < rounded.Length; i++)
            rounded[i] = values[i] is double value ? Math.Round(value, digits) : null;
        return rounded;
    }

    private sealed record ScenarioInfo(
        double RainfallMm, double DurationHours, double RunoffCoefficient,
        double DrainageCapacityMmPerHour, double RunoffDepthMm, double MinPondDepthM);

    private sealed record ScenarioSummary(
        double TotalRunoffM3, double TotalStoredM3, double TotalLeavingDomainM3,
        int PondCount, int FullPondCount);

    private sealed record ScenarioResponse(
        GridMetadata Grid,
        ScenarioInfo Scenario,
        ScenarioSummary Summary,
        IReadOnlyList<SectorScenarioSummary> Sectors,
        IReadOnlyList<Pond> Ponds,
        double?[]? RoutedVolumeM3,
        double?[]? MeanDischargeM3PerS,
        double?[]? DepressionDepthM,
        double?[] PondedDepthM,
        IReadOnlyList<string> Limitations);

    private static Task<DemGrid> ReadTerrainAsync(PostgisDemReader reader, CancellationToken cancellationToken) =>
        reader.ReadAsync(SharedDomainId, cancellationToken);

    private static async Task<FlowResponse> ReadFlowAsync(
        RoutingCache cache, CancellationToken cancellationToken)
    {
        var cached = await cache.GetAsync(SharedDomainId, cancellationToken);
        var grid = cached.Dem.Grid;
        var flow = cached.Flow;
        var direction = new string?[flow.Directions.Count];
        for (int i = 0; i < direction.Length; i++)
        {
            direction[i] = flow.Directions[i] switch
            {
                null => null,
                D8Direction.None => "NONE",
                var code => code.ToString()
            };
        }

        return new FlowResponse(grid, direction, flow.ContributingCellCounts);
    }

    private sealed record FlowResponse(
        GridMetadata Grid,
        string?[] Direction,
        IReadOnlyList<int?> ContributingCellCount);

    private static async Task<SectorsResponse> ReadSectorsAsync(
        RoutingCache cache, PostgisSectorReader sectorReader, CancellationToken cancellationToken)
    {
        var cached = await cache.GetAsync(SharedDomainId, cancellationToken);
        var grid = cached.Dem.Grid;
        var masks = await cached.GetSectorsAsync(sectorReader, cancellationToken);
        var flow = cached.Flow;
        var reports = new List<SectorReport>(masks.Count);

        foreach (var mask in masks)
        {
            var indices = new List<int>(mask.CellIndices.Length);
            var counts = new List<int>(mask.CellIndices.Length);
            foreach (int index in mask.CellIndices)
            {
                if (flow.ContributingCellCounts[index] is not int count)
                    continue;

                indices.Add(index);
                counts.Add(count);
            }

            reports.Add(new SectorReport(mask.SectorId, indices, counts));
        }

        return new SectorsResponse(grid, reports);
    }

    private sealed record SectorsResponse(GridMetadata Grid, IReadOnlyList<SectorReport> Sectors);

    // Each reported count corresponds to the original grid index at the same position.
    private sealed record SectorReport(
        string SectorId,
        IReadOnlyList<int> CellIndices,
        IReadOnlyList<int> ContributingCellCount);
}
