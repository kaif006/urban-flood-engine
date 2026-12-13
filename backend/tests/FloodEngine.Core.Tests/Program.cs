using FloodEngine.Core;

Check("Unity fixture", 2, 3,
    [12, 11, null, 10, 9, 8],
    [D8Direction.SE, D8Direction.SE, null, D8Direction.E, D8Direction.E, D8Direction.None],
    [1, 1, null, 1, 3, 5]);

Check("Flat shared with earlier boundary", 3, 3,
    [4, 4, 4, 4, 4, 4, 4, 4, 4],
    [D8Direction.None, D8Direction.None, D8Direction.None,
     D8Direction.None, D8Direction.NW, D8Direction.None,
     D8Direction.None, D8Direction.None, D8Direction.None],
    [2, 1, 1, 1, 1, 1, 1, 1, 1]);

Check("Pit fills to the spill", 3, 3,
    [9, 9, 9, 9, 0, 3, 9, 9, 9],
    [D8Direction.SE, D8Direction.S, D8Direction.S, D8Direction.E, D8Direction.E,
     D8Direction.None, D8Direction.NE, D8Direction.N, D8Direction.N],
    [1, 1, 1, 1, 6, 9, 1, 1, 1]);

Check("NoData separates a negative terminal from another cell", 1, 3,
    [-2, null, 4], [D8Direction.None, null, D8Direction.None], [1, null, 1]);
Check("All NoData", 1, 1, [null], [null], [null]);

static void Check(string name, int rows, int cols, double?[] elevation,
    D8Direction?[] directions, int?[] counts)
{
    var original = (double?[])elevation.Clone();
    var result = D8Routing.Run(rows, cols, 30, elevation);
    if (!result.Directions.SequenceEqual(directions))
        throw new InvalidOperationException($"{name}: directions were {string.Join(", ", result.Directions)}");
    if (!result.ContributingCellCounts.SequenceEqual(counts))
        throw new InvalidOperationException($"{name}: counts were {string.Join(", ", result.ContributingCellCounts)}");
    if (!elevation.SequenceEqual(original))
        throw new InvalidOperationException($"{name}: routing modified the source elevations.");
    Console.WriteLine($"PASS {name}");
}

// ---- Rainfall scenario tests (Δ = 30 m, so one cell = 900 m²) ----
{
    // Pit example: centre filled from 0 m to 3 m, capacity 3 m x 900 m² = 2700 m³.
    double?[] pit = [9, 9, 9, 9, 0, 3, 9, 9, 9];
    var routing = D8Routing.Run(3, 3, 30, pit);

    // 100 mm, C = 1 -> 90 m³ per cell. The pit receives 6 cells = 540 m³ and holds it all.
    var small = RainfallRunoff.Run(3, 3, 30, pit, routing, new RainfallScenario(100, 1, 1, 0));
    CheckNear("Scenario: pit stores inflow", small.TotalStoredM3, 540);
    CheckNear("Scenario: ponded depth 540/900", small.PondedDepthM[4]!.Value, 0.6);
    CheckNear("Scenario: outlet gets only upstream-of-pit remainder", small.RoutedVolumeM3[5]!.Value, 270);
    CheckNear("Scenario: conservation", small.TotalStoredM3 + small.TotalLeavingDomainM3, small.TotalRunoffM3);

    // 1000 mm: inflow 5400 m³ exceeds capacity, so the pit is full and spills 2700 m³.
    var big = RainfallRunoff.Run(3, 3, 30, pit, routing, new RainfallScenario(1000, 1, 1, 0));
    CheckNear("Scenario: full pit depth", big.PondedDepthM[4]!.Value, 3);
    CheckNear("Scenario: spill passes downstream", big.RoutedVolumeM3[5]!.Value, 900 * 3 + 2700);
    CheckNear("Scenario: conservation (spill)", big.TotalStoredM3 + big.TotalLeavingDomainM3, big.TotalRunoffM3);

    // Same terrain, different rainfall must give different answers (the original weakness).
    if (Math.Abs(small.PondedDepthM[4]!.Value - big.PondedDepthM[4]!.Value) < 1e-9)
        throw new InvalidOperationException("Scenario: rainfall had no effect.");

    // Drainage that covers the rain leaves no runoff.
    var drained = RainfallRunoff.Run(3, 3, 30, pit, routing, new RainfallScenario(10, 1, 1, 10));
    CheckNear("Scenario: drained", drained.TotalRunoffM3, 0);

    // Mean discharge = volume / duration: 540 m³ over 2 h at the pit when C = 1, 100 mm.
    var slow = RainfallRunoff.Run(3, 3, 30, pit, routing, new RainfallScenario(100, 2, 1, 0));
    CheckNear("Scenario: discharge", slow.MeanDischargeM3PerS[4]!.Value, 540 / 7200.0);
    // Sector summary: a "sector" of the left column plus the pit cell.
    var summary = RainfallRunoff.SummarizeSector("test", new[] { 0, 3, 4, 6 }, small, 30);
    if (summary.ValidCells != 4) throw new InvalidOperationException("Sector valid cells");
    CheckNear("Sector: ponded volume", summary.PondedVolumeM3, 0.6 * 900);
    CheckNear("Sector: max depth", summary.MaxPondedDepthM, 0.6);
    CheckNear("Sector: runoff generated", summary.RunoffGeneratedM3, 4 * 90);
    if (summary.CellsAbove10Cm != 1) throw new InvalidOperationException("Sector deep cells");
    // Noise filter: a 5 cm depression is a pond at threshold 0, and ignored at 10 cm.
    double?[] shallow = [9, 9, 9, 9, 5.95, 6, 9, 9, 9];
    var shallowRouting = D8Routing.Run(3, 3, 30, shallow);
    var kept = RainfallRunoff.Run(3, 3, 30, shallow, shallowRouting, new RainfallScenario(100, 1, 1, 0, 0));
    var filtered = RainfallRunoff.Run(3, 3, 30, shallow, shallowRouting, new RainfallScenario(100, 1, 1, 0, 0.10));
    if (kept.Ponds.Count != 1 || filtered.Ponds.Count != 0)
        throw new InvalidOperationException("Min pond depth filter");
    CheckNear("Filter: nothing stored when filtered", filtered.TotalStoredM3, 0);
    CheckNear("Filter: conservation", filtered.TotalLeavingDomainM3, filtered.TotalRunoffM3);

    // Sensitivity: zero noise reproduces the baseline exactly; same seed gives the same answer.
    var none = ScenarioSensitivity.Run(3, 3, 30, pit, new RainfallScenario(100, 1, 1, 0), Array.Empty<SectorCells>(), 0, 3);
    CheckNear("Sensitivity: sigma 0 min=max", none.TotalStoredM3.Max - none.TotalStoredM3.Min, 0);
    CheckNear("Sensitivity: sigma 0 equals baseline", none.TotalStoredM3.Median, small.TotalStoredM3);
    var a = ScenarioSensitivity.Run(3, 3, 30, pit, new RainfallScenario(100, 1, 1, 0), Array.Empty<SectorCells>(), 1.0, 5, 7);
    var b = ScenarioSensitivity.Run(3, 3, 30, pit, new RainfallScenario(100, 1, 1, 0), Array.Empty<SectorCells>(), 1.0, 5, 7);
    CheckNear("Sensitivity: deterministic", a.TotalStoredM3.Median, b.TotalStoredM3.Median);
    Console.WriteLine("PASS Rainfall scenario");
}

static void CheckNear(string name, double actual, double expected)
{
    if (Math.Abs(actual - expected) > 1e-6)
        throw new InvalidOperationException($"{name}: expected {expected}, got {actual}");
    Console.WriteLine($"PASS {name}");
}
