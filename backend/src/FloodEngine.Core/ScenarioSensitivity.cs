namespace FloodEngine.Core;

public sealed record SectorCells(string SectorId, IReadOnlyList<int> CellIndices);

public sealed record ValueRange(double Min, double Median, double Max);

public sealed record SectorSensitivity(string SectorId, ValueRange PondedVolumeM3, ValueRange MaxPondedDepthM);

public sealed record SensitivityResult(
    int Runs,
    double SigmaM,
    ValueRange TotalStoredM3,
    ValueRange PondCount,
    ValueRange FullPondCount,
    ValueRange MaxPondedDepthM,
    IReadOnlyList<SectorSensitivity> Sectors);

/// <summary>
/// Stress test for DEM error: perturbs the elevations with spatially smooth noise of a given
/// standard deviation, reruns routing and the scenario, and reports how much the outputs move.
/// The noise is a simple assumption (smooth, zero mean), not a model of SRTM error.
/// </summary>
public static class ScenarioSensitivity
{
    private const int SmoothingRadius = 2;

    public static SensitivityResult Run(
        int rows, int columns, double cellSizeM, double?[] elevationM,
        RainfallScenario scenario, IReadOnlyList<SectorCells> sectors,
        double sigmaM, int runs, int seed = 12345)
    {
        if (!double.IsFinite(sigmaM) || sigmaM < 0)
            throw new ArgumentOutOfRangeException(nameof(sigmaM));
        if (runs < 1)
            throw new ArgumentOutOfRangeException(nameof(runs));

        var stored = new List<double>();
        var pondCount = new List<double>();
        var fullCount = new List<double>();
        var maxDepth = new List<double>();
        var sectorVolume = sectors.Select(_ => new List<double>()).ToArray();
        var sectorDepth = sectors.Select(_ => new List<double>()).ToArray();

        for (int run = 0; run < runs; run++)
        {
            var noisy = sigmaM == 0 ? elevationM : Perturb(rows, columns, elevationM, sigmaM, new Random(seed + run));
            var routing = D8Routing.Run(rows, columns, cellSizeM, noisy);
            var result = RainfallRunoff.Run(rows, columns, cellSizeM, noisy, routing, scenario);

            stored.Add(result.TotalStoredM3);
            pondCount.Add(result.Ponds.Count);
            fullCount.Add(result.Ponds.Count(p => p.FillFraction >= 1 - 1e-9));
            maxDepth.Add(result.Ponds.Count == 0 ? 0 : result.Ponds.Max(p => p.MaxDepthM));
            for (int i = 0; i < sectors.Count; i++)
            {
                var summary = RainfallRunoff.SummarizeSector(
                    sectors[i].SectorId, sectors[i].CellIndices, result, cellSizeM);
                sectorVolume[i].Add(summary.PondedVolumeM3);
                sectorDepth[i].Add(summary.MaxPondedDepthM);
            }
        }

        return new SensitivityResult(
            runs, sigmaM, Range(stored), Range(pondCount), Range(fullCount), Range(maxDepth),
            sectors.Select((sector, i) =>
                new SectorSensitivity(sector.SectorId, Range(sectorVolume[i]), Range(sectorDepth[i]))).ToArray());
    }

    private static ValueRange Range(List<double> values)
    {
        var sorted = values.OrderBy(v => v).ToArray();
        return new ValueRange(sorted[0], sorted[(sorted.Length - 1) / 2], sorted[^1]);
    }

    private static double?[] Perturb(int rows, int columns, double?[] elevation, double sigmaM, Random random)
    {
        int n = rows * columns;
        var field = new double[n];
        for (int i = 0; i < n; i++)
        {
            // Box-Muller
            double u1 = 1.0 - random.NextDouble(), u2 = random.NextDouble();
            field[i] = Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
        }

        field = BoxBlur(field, rows, columns, SmoothingRadius);
        field = BoxBlur(field, rows, columns, SmoothingRadius);

        double mean = 0;
        for (int i = 0; i < n; i++) mean += field[i];
        mean /= n;
        double variance = 0;
        for (int i = 0; i < n; i++) variance += (field[i] - mean) * (field[i] - mean);
        double std = Math.Sqrt(variance / n);
        double scale = std > 0 ? sigmaM / std : 0;

        var noisy = new double?[n];
        for (int i = 0; i < n; i++)
            noisy[i] = elevation[i] is double z ? z + (field[i] - mean) * scale : null;
        return noisy;
    }

    private static double[] BoxBlur(double[] source, int rows, int columns, int radius)
    {
        var horizontal = new double[source.Length];
        for (int r = 0; r < rows; r++)
        for (int c = 0; c < columns; c++)
        {
            double sum = 0; int count = 0;
            for (int k = Math.Max(0, c - radius); k <= Math.Min(columns - 1, c + radius); k++)
            { sum += source[r * columns + k]; count++; }
            horizontal[r * columns + c] = sum / count;
        }

        var result = new double[source.Length];
        for (int r = 0; r < rows; r++)
        for (int c = 0; c < columns; c++)
        {
            double sum = 0; int count = 0;
            for (int k = Math.Max(0, r - radius); k <= Math.Min(rows - 1, r + radius); k++)
            { sum += horizontal[k * columns + c]; count++; }
            result[r * columns + c] = sum / count;
        }

        return result;
    }
}
