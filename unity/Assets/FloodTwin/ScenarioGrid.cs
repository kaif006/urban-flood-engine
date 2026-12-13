using System;
using System.Globalization;
using System.IO;
using Newtonsoft.Json;
using UnityEngine;

namespace FloodTwin
{
    /// <summary>Subset of GET /scenario that the client uses. Other fields are ignored.</summary>
    internal sealed class ScenarioGrid
    {
        [JsonProperty("grid", Required = Required.Always)] public GridMetadata Grid { get; private set; }
        [JsonProperty("summary", Required = Required.Always)] public ScenarioSummary Summary { get; private set; }
        [JsonProperty("pondedDepthM", Required = Required.Always)] public float?[] PondedDepthM { get; private set; }
        [JsonProperty("sectors", Required = Required.Always)] public SectorScenario[] Sectors { get; private set; }
    }

    internal sealed class SectorScenario
    {
        [JsonProperty("sectorId", Required = Required.Always)] public string Id { get; private set; }
        [JsonProperty("validCells")] public int ValidCells { get; private set; }
        [JsonProperty("runoffGeneratedM3")] public double RunoffGeneratedM3 { get; private set; }
        [JsonProperty("pondedVolumeM3")] public double PondedVolumeM3 { get; private set; }
        [JsonProperty("pondedAreaM2")] public double PondedAreaM2 { get; private set; }
        [JsonProperty("cellsAbove10Cm")] public int CellsAbove10Cm { get; private set; }
        [JsonProperty("maxPondedDepthM")] public double MaxPondedDepthM { get; private set; }
    }

    internal sealed class SensitivityGrid
    {
        [JsonProperty("grid", Required = Required.Always)] public GridMetadata Grid { get; private set; }
        [JsonProperty("sensitivity", Required = Required.Always)] public SensitivitySummary Sensitivity { get; private set; }
    }

    internal sealed class SensitivitySummary
    {
        [JsonProperty("runs")] public int Runs { get; private set; }
        [JsonProperty("sigmaM")] public double SigmaM { get; private set; }
        [JsonProperty("totalStoredM3")] public ValueRange TotalStoredM3 { get; private set; }
        [JsonProperty("pondCount")] public ValueRange PondCount { get; private set; }
        [JsonProperty("maxPondedDepthM")] public ValueRange MaxPondedDepthM { get; private set; }
    }

    internal sealed class ValueRange
    {
        [JsonProperty("min")] public double Min { get; private set; }
        [JsonProperty("median")] public double Median { get; private set; }
        [JsonProperty("max")] public double Max { get; private set; }
    }

    internal sealed class ScenarioSummary
    {
        [JsonProperty("totalRunoffM3")] public double TotalRunoffM3 { get; private set; }
        [JsonProperty("totalStoredM3")] public double TotalStoredM3 { get; private set; }
        [JsonProperty("totalLeavingDomainM3")] public double TotalLeavingDomainM3 { get; private set; }
        [JsonProperty("pondCount")] public int PondCount { get; private set; }
        [JsonProperty("fullPondCount")] public int FullPondCount { get; private set; }
    }

    internal static class ScenarioLayer
    {
        /// <summary>Depth that maps to the darkest colour; deeper ponds are clamped.</summary>
        public const float DepthCapM = 3f;

        /// <summary>Ponded depths below this are treated as DEM noise and not drawn.</summary>
        public const float MinVisibleDepthM = 0.01f;

        public static string BuildQuery(
            float rainfallMm, float durationHours, float runoffCoefficient, float drainageMmPerHour,
            float minPondDepthM, bool compact = true, float? noiseSigmaM = null)
        {
            var c = CultureInfo.InvariantCulture;
            string query = $"?rainfallMm={rainfallMm.ToString("0.##", c)}" +
                           $"&durationHours={durationHours.ToString("0.##", c)}" +
                           $"&runoffCoefficient={runoffCoefficient.ToString("0.##", c)}" +
                           $"&drainageCapacityMmPerHour={drainageMmPerHour.ToString("0.##", c)}" +
                           $"&minPondDepthM={minPondDepthM.ToString("0.##", c)}";
            if (noiseSigmaM is float sigma)
                return query + $"&sigmaM={sigma.ToString("0.##", c)}&runs=10";
            return compact ? query + "&compact=true" : query;
        }

        /// <summary>
        /// Packs ponded depth into the red channel (0 = none, 255 = DepthCapM or more).
        /// Texture row zero is north, same as the flow overlay.
        /// </summary>
        public static Color32[] Pack(DemGrid terrain, ScenarioGrid scenario, out float maxDepthM)
        {
            if (!terrain.Grid.Matches(scenario.Grid))
                throw new InvalidDataException("Scenario grid metadata differs from the loaded terrain.");
            int length = terrain.ElevationM.Length;
            if (scenario.PondedDepthM?.Length != length)
                throw new InvalidDataException("Scenario arrays do not match the terrain dimensions.");

            var pixels = new Color32[length];
            maxDepthM = 0f;
            for (int i = 0; i < length; i++)
            {
                float? depth = scenario.PondedDepthM[i];
                if (terrain.ElevationM[i].HasValue != depth.HasValue)
                    throw new InvalidDataException($"Scenario and terrain NoData masks differ at cell {i}.");
                if (!depth.HasValue)
                    continue;
                if (!float.IsFinite(depth.Value) || depth.Value < 0f)
                    throw new InvalidDataException($"Invalid ponded depth at cell {i}.");

                maxDepthM = Math.Max(maxDepthM, depth.Value);
                byte level = 0;
                if (depth.Value >= MinVisibleDepthM)
                    level = (byte)Mathf.Clamp(Mathf.RoundToInt(255f * depth.Value / DepthCapM), 1, 255);
                pixels[i] = new Color32(level, 0, 0, 255);
            }

            return pixels;
        }
    }
}
