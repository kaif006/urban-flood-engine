namespace FloodEngine.Core;

/// <summary>
/// Turns D8 flow accumulation into a rainfall-scenario screening estimate.
/// Runoff is routed downstream cell by cell; filled depressions hold water up to their
/// capacity (fill-and-spill) and only the excess is passed on. This is not a hydrodynamic
/// model: no velocity, no time stepping, no flow spreading, no drainage network.
/// </summary>
public static class RainfallRunoff
{
    private const double LevelTolerance = 1e-6;

    public static ScenarioResult Run(
        int rows, int columns, double cellSizeM,
        ReadOnlySpan<double?> elevationM, D8Result routing, RainfallScenario scenario)
    {
        scenario.Validate();
        int n = rows * columns;
        if (elevationM.Length != n || routing.Directions.Count != n || routing.FilledElevationM.Count != n)
            throw new ArgumentException("Elevation and routing results must match the grid size.");

        double cellArea = cellSizeM * cellSizeM;
        double perCellM3 = scenario.RunoffDepthMm / 1000.0 * cellArea;
        double durationS = scenario.DurationHours * 3600.0;

        var receivers = new int[n];
        var depth = new double[n];
        for (int cell = 0; cell < n; cell++)
        {
            receivers[cell] = routing.Directions[cell] is D8Direction direction
                ? D8Routing.GetReceiver(cell, direction, rows, columns) : -1;
            if (elevationM[cell] is double z && routing.FilledElevationM[cell] is double filled)
                depth[cell] = Math.Max(0, filled - z);
        }

        var regionOf = new int[n];
        Array.Fill(regionOf, -1);
        var regions = BuildRegions(rows, columns, routing, depth, regionOf, cellArea, scenario.MinPondDepthM);

        // Topological routing of volumes, with storage taken out at each pond outlet.
        var incoming = new int[n];
        foreach (int receiver in receivers)
            if (receiver >= 0) incoming[receiver]++;

        var volume = new double[n];
        var routed = new double?[n];
        var ready = new Queue<int>();
        double totalRunoff = 0;
        for (int cell = 0; cell < n; cell++)
        {
            if (!routing.Directions[cell].HasValue) continue;
            volume[cell] = perCellM3;
            totalRunoff += perCellM3;
            if (incoming[cell] == 0) ready.Enqueue(cell);
        }

        double leaving = 0;
        while (ready.TryDequeue(out int cell))
        {
            routed[cell] = volume[cell];
            int receiver = receivers[cell];
            int region = regionOf[cell];
            if (region >= 0 && (receiver < 0 || regionOf[receiver] != region))
            {
                var pond = regions[region];
                pond.Inflow += volume[cell];
                double take = Math.Min(volume[cell], pond.Capacity - pond.Stored);
                pond.Stored += take;
                volume[cell] -= take;
            }

            if (receiver < 0)
            {
                leaving += volume[cell];
                continue;
            }

            volume[receiver] += volume[cell];
            if (--incoming[receiver] == 0) ready.Enqueue(receiver);
        }

        var ponded = new double?[n];
        for (int cell = 0; cell < n; cell++)
            if (routing.Directions[cell].HasValue) ponded[cell] = 0;
        foreach (var region in regions)
            AssignPondedDepths(region, elevationM, ponded, cellArea);

        var discharge = new double?[n];
        var depression = new double?[n];
        for (int cell = 0; cell < n; cell++)
        {
            if (!routing.Directions[cell].HasValue) continue;
            discharge[cell] = routed[cell] / durationS;
            depression[cell] = depth[cell];
        }

        var ponds = new List<Pond>(regions.Count);
        double stored = 0;
        for (int i = 0; i < regions.Count; i++)
        {
            var r = regions[i];
            stored += r.Stored;
            double maxDepth = 0;
            int deepest = r.Cells[0];
            foreach (int cell in r.Cells)
                if (ponded[cell] is double d && d > maxDepth) { maxDepth = d; deepest = cell; }
            ponds.Add(new Pond(i, r.Cells.Count, r.Level, r.Capacity, r.Inflow, r.Stored,
                Math.Max(0, r.Inflow - r.Stored), r.Capacity > 0 ? r.Stored / r.Capacity : 0, maxDepth, deepest));
        }

        return new ScenarioResult(
            scenario.RunoffDepthMm, Array.AsReadOnly(routed), Array.AsReadOnly(discharge),
            Array.AsReadOnly(depression), Array.AsReadOnly(ponded), ponds,
            totalRunoff, stored, leaving);
    }

    /// <summary>Summarises a scenario result over the cells of one sector. NoData cells are skipped.</summary>
    public static SectorScenarioSummary SummarizeSector(
        string sectorId, IReadOnlyList<int> cellIndices, ScenarioResult result, double cellSizeM)
    {
        double cellArea = cellSizeM * cellSizeM;
        double perCellM3 = result.RunoffDepthMm / 1000.0 * cellArea;
        int valid = 0, ponded = 0, deep = 0;
        double volume = 0, maxDepth = 0;
        foreach (int index in cellIndices)
        {
            if (result.PondedDepthM[index] is not double depth)
                continue;

            valid++;
            volume += depth * cellArea;
            maxDepth = Math.Max(maxDepth, depth);
            if (depth >= 0.01) ponded++;
            if (depth >= 0.10) deep++;
        }

        return new SectorScenarioSummary(
            sectorId, valid, valid * perCellM3, volume, ponded * cellArea, deep, maxDepth);
    }

    private sealed class Region
    {
        public List<int> Cells { get; } = [];
        public double Level;
        public double Capacity;
        public double Inflow;
        public double Stored;
    }

    private static List<Region> BuildRegions(
        int rows, int columns, D8Result routing,
        double[] depth, int[] regionOf, double cellArea, double minPondDepthM)
    {
        var regions = new List<Region>();
        var visited = new bool[depth.Length];
        var stack = new Stack<int>();
        for (int start = 0; start < depth.Length; start++)
        {
            if (depth[start] <= LevelTolerance || visited[start]) continue;

            var region = new Region { Level = routing.FilledElevationM[start]!.Value };
            double deepest = 0;
            visited[start] = true;
            stack.Push(start);
            while (stack.TryPop(out int cell))
            {
                region.Cells.Add(cell);
                region.Capacity += depth[cell] * cellArea;
                deepest = Math.Max(deepest, depth[cell]);
                int row = cell / columns, column = cell % columns;
                for (int dr = -1; dr <= 1; dr++)
                for (int dc = -1; dc <= 1; dc++)
                {
                    int r = row + dr, c = column + dc;
                    if ((dr == 0 && dc == 0) || r < 0 || r >= rows || c < 0 || c >= columns) continue;
                    int neighbor = r * columns + c;
                    if (visited[neighbor] || depth[neighbor] <= LevelTolerance) continue;
                    if (Math.Abs(routing.FilledElevationM[neighbor]!.Value - region.Level) > LevelTolerance) continue;
                    visited[neighbor] = true;
                    stack.Push(neighbor);
                }
            }

            // Shallow depressions are treated as DEM noise: they are not storage.
            if (deepest < minPondDepthM) continue;

            int id = regions.Count;
            foreach (int cell in region.Cells) regionOf[cell] = id;
            regions.Add(region);
        }

        return regions;
    }

    /// <summary>Finds the water level h with sum(max(0, h - z)) * area = stored volume.</summary>
    private static void AssignPondedDepths(
        Region region, ReadOnlySpan<double?> elevation, double?[] ponded, double cellArea)
    {
        if (region.Stored <= 0) return;

        var cells = region.Cells.ToArray();
        var heights = new double[cells.Length];
        for (int i = 0; i < cells.Length; i++) heights[i] = elevation[cells[i]]!.Value;
        Array.Sort(heights, cells);
        double level = region.Level;
        if (region.Stored < region.Capacity)
        {
            double sum = 0;
            for (int j = 0; j < cells.Length; j++)
            {
                sum += heights[j];
                double candidate = (region.Stored / cellArea + sum) / (j + 1);
                if (j == cells.Length - 1 || candidate <= heights[j + 1])
                {
                    level = Math.Min(candidate, region.Level);
                    break;
                }
            }
        }

        foreach (int cell in cells)
            ponded[cell] = Math.Max(0, level - elevation[cell]!.Value);
    }
}
