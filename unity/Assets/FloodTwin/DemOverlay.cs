
using System;
using System.Collections;
using System.Globalization;
using System.IO;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.Networking;

namespace FloodTwin
{
    internal sealed class DemOverlay : MonoBehaviour
    {
        private static readonly string[] SectorLabels =
        {
            "Shared domain",
            "Gulshan-e-Iqbal",
            "Gulistan-e-Jauhar"
        };

        private const int HotspotsPerPage = 5;

        private static readonly string[] HotspotLabels =
        {
            "Off", "Top 1%", "Top 5%", "Top 10%"
        };

        private static readonly int[] HotspotPercents = { 0, 1, 5, 10 };

        private static readonly int HotspotsId = Shader.PropertyToID("_Hotspots");
        private static readonly int OverlayId = Shader.PropertyToID("_Overlay");
        private static readonly int GridSizeId = Shader.PropertyToID("_GridSize");
        private static readonly int SectorId = Shader.PropertyToID("_Sector");
        private static readonly int PondedId = Shader.PropertyToID("_Ponded");
        private static readonly int ShowPondedId = Shader.PropertyToID("_ShowPonded");

        private MeshRenderer terrainRenderer;
        private Material terrainMaterial;
        private Material overlayMaterial;
        private Texture2D texture;
        private UnityWebRequest request;

        private DemGrid terrain;
        private string domainUrl;
        private string error;

        private bool loading;
        private bool showFlow = true;

        private int selectedSector;
        private int peak;

        private Texture2D legendRamp;

        // Original overlay pixels are never modified.
        private Color32[] overlayPixels;

        private FlowHotspots hotspots;

        private int hotspotFilter;
        private int hotspotPage;

        private int appliedHotspotFilter;
        private int appliedHotspotSector;

        // Rainfall scenario (live API only).
        private float rainfallMm = 100f;
        private float durationHours = 2f;
        private float runoffCoefficient = 0.8f;
        private float drainageMmPerHour;
        private float minPondDepthM = 0.1f;
        private bool sensitivityLoading;
        private SensitivitySummary sensitivity;
        private bool showPonded = true;
        private bool scenarioLoading;
        private string scenarioError;
        private ScenarioSummary scenarioSummary;
        private SectorScenario[] scenarioSectors;
        private float scenarioMaxDepth;
        private float[] scenarioDepths;
        private Texture2D pondedTexture;
        private Texture2D pondLegend;
        private UnityWebRequest scenarioRequest;

        internal FlowGrid Flow { get; private set; }

        /// <summary>Ponded depth of the last scenario at a cell, or null when no scenario is shown.</summary>
        internal float? PondedDepthAt(int index) =>
            scenarioDepths != null && showPonded && index >= 0 && index < scenarioDepths.Length
                ? scenarioDepths[index] : null;

        private void Awake()
        {
            terrainRenderer = GetComponent<MeshRenderer>();
            terrainMaterial = terrainRenderer.sharedMaterial;
        }

        private void OnEnable()
        {
            if (terrain != null)
                Load();
        }

        public void Show(DemGrid dem, string url)
        {
            Clear();

            terrain = dem;
            domainUrl = url;

            if (isActiveAndEnabled)
                Load();
        }

        private void Load()
        {
            error = null;

            if (domainUrl != null)
            {
                loading = true;
                StartCoroutine(LoadLive());
                return;
            }

            var fixture = Resources.Load<TextAsset>("FloodTwin/MockOverlay");

            if (fixture == null)
            {
                Fail("The mock overlay fixture could not be found.");
                return;
            }

            var json = fixture.bytes;
            Apply(json, json);
        }

        private IEnumerator LoadLive()
        {
            byte[] flow = null;
            byte[] sectors = null;

            yield return Download("/flow", data => flow = data);

            if (flow == null)
                yield break;

            yield return Download("/sectors", data => sectors = data);

            if (sectors == null)
                yield break;

            loading = false;
            Apply(flow, sectors);
        }

        private IEnumerator Download(string path, Action<byte[]> receive)
        {
            request = UnityWebRequest.Get(domainUrl + path);
            request.timeout = 15;

            UnityWebRequestAsyncOperation operation;

            try
            {
                operation = request.SendWebRequest();
            }
            catch (InvalidOperationException exception)
            {
                ReleaseRequest();
                Fail($"Could not start the {path} request. {exception.Message}");
                yield break;
            }

            yield return operation;

            if (request.result == UnityWebRequest.Result.Success)
            {
                receive(request.downloadHandler.data);
            }
            else
            {
                Fail($"Could not load {path}. {request.error}");
            }

            ReleaseRequest();
        }

        private void Apply(byte[] flowJson, byte[] sectorJson)
        {
            Color32[] pixels;
            FlowGrid flow;

            try
            {
                using var flowStream = new MemoryStream(flowJson, writable: false);
                using var sectorStream = new MemoryStream(sectorJson, writable: false);

                flow = DemGrid.ReadJson<FlowGrid>(flowStream);

                pixels = OverlayGrid.Pack(
                    terrain,
                    flow,
                    DemGrid.ReadJson<SectorGrid>(sectorStream),
                    out peak
                );
            }
            catch (Exception exception) when (
                exception is InvalidDataException or JsonException)
            {
                Fail($"Could not apply the overlays. {exception.Message}");
                return;
            }

            var shader = Resources.Load<Shader>("FloodTwin/FlowOverlay");

            if (shader == null || !shader.isSupported)
            {
                Fail("The flow overlay shader is unavailable.");
                return;
            }

            var grid = terrain.Grid;

            texture = new Texture2D(
                grid.Cols,
                grid.Rows,
                TextureFormat.RGBA32,
                mipChain: false,
                linear: true
            )
            {
                name = "Flow and sector grid",
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };

            // Preserve original overlay pixels.
            overlayPixels = (Color32[])pixels.Clone();

            texture.SetPixels32(overlayPixels);
            texture.Apply(updateMipmaps: false);

            overlayMaterial = new Material(shader)
            {
                name = "Flow overlay"
            };

            overlayMaterial.SetTexture(OverlayId, texture);

            overlayMaterial.SetVector(
                GridSizeId,
                new Vector4(
                    grid.Cols * grid.CellSizeM,
                    grid.Rows * grid.CellSizeM,
                    0f,
                    0f
                )
            );

            Flow = flow;

            // Initialize hotspot shader state.
            overlayMaterial.SetFloat(HotspotsId, 0f);

            // Keep an existing scenario layer when the overlays are re-applied.
            if (pondedTexture != null)
            {
                overlayMaterial.SetTexture(PondedId, pondedTexture);
                overlayMaterial.SetFloat(ShowPondedId, showPonded ? 1f : 0f);
            }

            ApplySelection();
        }

        private void ApplySelection()
        {
            overlayMaterial.SetFloat(SectorId, selectedSector);

            terrainRenderer.sharedMaterial =
                showFlow ? overlayMaterial : terrainMaterial;
        }

        private void Fail(string message)
        {
            error = message;
            loading = false;

            Debug.LogWarning(message, this);
        }

        internal void DrawControls()
        {
            if (terrain == null)
                return;

            DemoHud.Section("Flow accumulation");

            if (loading || error != null)
            {
                GUILayout.Label(
                    loading ? "Loading flow and sectors…" : error,
                    DemoHud.Body
                );

                if (!loading && GUILayout.Button("Retry overlays", DemoHud.Button))
                    Load();
            }
            else if (overlayMaterial != null)
            {
                GUILayout.Label(
                    domainUrl == null
                        ? "Contributing cells · Mock data"
                        : "Contributing cells",
                    DemoHud.Caption
                );

                int sector = GUILayout.SelectionGrid(
                    selectedSector,
                    SectorLabels,
                    1,
                    DemoHud.Tab
                );

                bool visible = GUILayout.Toggle(
                    showFlow,
                    showFlow ? "Overlay on" : "Overlay off",
                    DemoHud.Button
                );

                if (visible != showFlow || sector != selectedSector)
                {
                    showFlow = visible;
                    selectedSector = sector;

                    ApplySelection();
                }

                if (legendRamp == null)
                    legendRamp = CreateLegendRamp();

                GUILayout.Space(6);

                DemoHud.FlowRamp(peak, legendRamp);
            }
        }

        internal FlowHotspot? DrawHotspots()
        {
            if (overlayMaterial == null)
                return null;

            if (Event.current.type == EventType.Layout &&
                (appliedHotspotFilter != hotspotFilter ||
                 appliedHotspotSector != selectedSector))
            {
                appliedHotspotFilter = hotspotFilter;
                appliedHotspotSector = selectedSector;

                hotspotPage = 0;
                hotspots = null;

                if (hotspotFilter != 0)
                {
                    // Create a fresh copy for every calculation.
                    Color32[] hotspotPixels =
                        (Color32[])overlayPixels.Clone();

                    hotspots = FlowHotspots.Apply(
                        Flow.Counts,
                        hotspotPixels,
                        terrain.Grid.Cols,
                        selectedSector,
                        HotspotPercents[hotspotFilter]
                    );

                    texture.SetPixels32(hotspotPixels);
                }
                else
                {
                    // Restore untouched original overlay.
                    texture.SetPixels32(overlayPixels);
                }

                texture.Apply(updateMipmaps: false);

                overlayMaterial.SetFloat(
                    HotspotsId,
                    hotspotFilter == 0 ? 0f : 1f
                );
            }

            DemoHud.Section("Flow hotspots");

            int filter = GUILayout.SelectionGrid(
                hotspotFilter,
                HotspotLabels,
                4,
                DemoHud.Tab
            );

            if (filter != hotspotFilter)
            {
                hotspotFilter = filter;

                if (filter != 0 && !showFlow)
                {
                    showFlow = true;
                    ApplySelection();
                }
            }

            if (hotspots == null)
                return null;

            if (hotspots.Groups.Count == 0)
            {
                GUILayout.Label(
                    "No valid cells in this selection.",
                    DemoHud.Caption
                );

                return null;
            }

            GUILayout.Label(
                $"{hotspots.CellCount:N0} cells at or above " +
                $"{hotspots.Cutoff:N0} contributing cells",
                DemoHud.Caption
            );

            GUILayout.Label(
                $"{hotspots.Groups.Count:N0} hotspots · Ties included",
                DemoHud.Caption
            );

            int first = hotspotPage * HotspotsPerPage;

            int end = Math.Min(
                first + HotspotsPerPage,
                hotspots.Groups.Count
            );

            FlowHotspot? selected = null;

            for (int i = first; i < end; i++)
            {
                var group = hotspots.Groups[i];

                if (GUILayout.Button(
                    $"#{i + 1:N0} · Peak {group.PeakCount:N0} · " +
                    $"{group.CellCount:N0} cells",
                    DemoHud.Button))
                {
                    selected = group;
                }
            }

            int pages =
                (hotspots.Groups.Count + HotspotsPerPage - 1)
                / HotspotsPerPage;

            if (pages > 1)
            {
                using (new GUILayout.HorizontalScope())
                {
                    int nextPage = hotspotPage;
                    bool enabled = GUI.enabled;

                    GUI.enabled = enabled && hotspotPage > 0;

                    if (GUILayout.Button("Previous", DemoHud.Tab))
                        nextPage--;

                    GUI.enabled = enabled;

                    GUILayout.Label(
                        $"{hotspotPage + 1:N0} / {pages:N0}",
                        DemoHud.Caption
                    );

                    GUI.enabled =
                        enabled && hotspotPage + 1 < pages;

                    if (GUILayout.Button("Next", DemoHud.Tab))
                        nextPage++;

                    GUI.enabled = enabled;

                    hotspotPage = nextPage;
                }
            }

            return selected;
        }

        internal void DrawScenario()
        {
            if (overlayMaterial == null)
                return;

            DemoHud.Section("Rainfall scenario");

            if (domainUrl == null)
            {
                GUILayout.Label("Needs the live API. Not available with mock data.", DemoHud.Caption);
                return;
            }

            rainfallMm = DrawSlider("Rainfall", rainfallMm, 0f, 300f, 5f, "0", "mm");
            durationHours = DrawSlider("Duration", durationHours, 0.5f, 24f, 0.5f, "0.0", "h");
            runoffCoefficient = DrawSlider("Runoff coefficient", runoffCoefficient, 0f, 1f, 0.05f, "0.00", "");
            drainageMmPerHour = DrawSlider("Drainage loss", drainageMmPerHour, 0f, 50f, 1f, "0", "mm/h");
            minPondDepthM = DrawSlider("Ignore pits shallower than", minPondDepthM, 0f, 1f, 0.05f, "0.00", "m");

            bool enabled = GUI.enabled;
            GUI.enabled = enabled && !scenarioLoading && !sensitivityLoading;
            if (GUILayout.Button(scenarioLoading ? "Running…" : "Run scenario", DemoHud.Button))
                StartScenario();
            if (scenarioSummary != null &&
                GUILayout.Button(sensitivityLoading ? "Checking…" : "Check DEM-noise sensitivity", DemoHud.Button))
                StartSensitivity();
            GUI.enabled = enabled;

            if (sensitivity != null)
            {
                GUILayout.Label(
                    $"With ±{sensitivity.SigmaM:0.#} m smooth DEM noise ({sensitivity.Runs} runs): " +
                    $"stored {sensitivity.TotalStoredM3.Min:N0} to {sensitivity.TotalStoredM3.Max:N0} m³ " +
                    $"(median {sensitivity.TotalStoredM3.Median:N0}), " +
                    $"{sensitivity.PondCount.Min:0} to {sensitivity.PondCount.Max:0} ponds, " +
                    $"deepest {sensitivity.MaxPondedDepthM.Min:0.00} to {sensitivity.MaxPondedDepthM.Max:0.00} m. " +
                    "A wide range means the result depends on DEM error.",
                    DemoHud.Caption);
            }

            if (scenarioError != null)
                GUILayout.Label(scenarioError, DemoHud.Caption);

            if (scenarioSummary != null)
            {
                bool visible = GUILayout.Toggle(showPonded, showPonded ? "Ponds on" : "Ponds off", DemoHud.Button);
                if (visible != showPonded)
                {
                    showPonded = visible;
                    overlayMaterial.SetFloat(ShowPondedId, showPonded ? 1f : 0f);
                }

                GUILayout.Label(
                    $"{scenarioSummary.FullPondCount:N0} of {scenarioSummary.PondCount:N0} ponds full · " +
                    $"deepest {scenarioMaxDepth:0.00} m",
                    DemoHud.Caption);
                DrawSectorScenario("Gulshan-e-Iqbal", OverlayGrid.Iqbal, 1);
                DrawSectorScenario("Gulistan-e-Jauhar", OverlayGrid.Jauhar, 2);
                GUILayout.Label(
                    $"Whole grid: runoff {scenarioSummary.TotalRunoffM3:N0} m³ · stored {scenarioSummary.TotalStoredM3:N0} m³ · " +
                    $"left the grid {scenarioSummary.TotalLeavingDomainM3:N0} m³",
                    DemoHud.Caption);

                if (pondLegend == null)
                    pondLegend = CreatePondLegend();
                var bounds = GUILayoutUtility.GetRect(0, 8, GUILayout.ExpandWidth(true));
                if (Event.current.type == EventType.Repaint)
                    GUI.DrawTexture(bounds, pondLegend, ScaleMode.StretchToFill);
                using (new GUILayout.HorizontalScope())
                {
                    GUILayout.Label("0.01 m", DemoHud.Caption);
                    GUILayout.FlexibleSpace();
                    GUILayout.Label("Ponded depth", DemoHud.Caption);
                    GUILayout.FlexibleSpace();
                    GUILayout.Label($"{ScenarioLayer.DepthCapM:0}+ m", DemoHud.Caption);
                }
            }

            GUILayout.Label(
                "Screening estimate from a 30 m surface DEM. Uniform rain, one drainage value, " +
                "no velocity or spreading. Not validated against observed flooding.",
                DemoHud.Caption);
        }

        private void DrawSectorScenario(string label, string id, int sectorIndex)
        {
            // Show the selected sector, or both when the shared domain is selected.
            if (selectedSector != 0 && selectedSector != sectorIndex)
                return;

            var sector = scenarioSectors == null ? null : Array.Find(scenarioSectors, item => item?.Id == id);
            if (sector == null)
                return;

            GUILayout.Label(
                $"{label}: deepest {sector.MaxPondedDepthM:0.00} m · {sector.CellsAbove10Cm:N0} cells over 10 cm · " +
                $"ponded {sector.PondedVolumeM3:N0} m³ of {sector.RunoffGeneratedM3:N0} m³ local runoff",
                DemoHud.Caption);
        }

        private static float DrawSlider(string label, float value, float min, float max, float step, string format, string unit)
        {
            GUILayout.Label($"{label}: {value.ToString(format, CultureInfo.InvariantCulture)} {unit}".TrimEnd(), DemoHud.Caption);
            float next = GUILayout.HorizontalSlider(value, min, max);
            return Mathf.Clamp(Mathf.Round(next / step) * step, min, max);
        }

        private void StartScenario()
        {
            if (scenarioLoading || terrain == null || domainUrl == null)
                return;

            scenarioError = null;
            sensitivity = null;
            scenarioLoading = true;
            StartCoroutine(LoadScenario(domainUrl + "/scenario" +
                ScenarioLayer.BuildQuery(rainfallMm, durationHours, runoffCoefficient, drainageMmPerHour, minPondDepthM)));
        }

        private void StartSensitivity()
        {
            if (scenarioLoading || sensitivityLoading || terrain == null || domainUrl == null)
                return;

            scenarioError = null;
            sensitivityLoading = true;
            StartCoroutine(LoadSensitivity(domainUrl + "/scenario/sensitivity" +
                ScenarioLayer.BuildQuery(rainfallMm, durationHours, runoffCoefficient, drainageMmPerHour,
                    minPondDepthM, compact: false, noiseSigmaM: 1f)));
        }

        private IEnumerator LoadSensitivity(string url)
        {
            scenarioRequest = UnityWebRequest.Get(url);
            scenarioRequest.timeout = 180;

            UnityWebRequestAsyncOperation operation;
            try
            {
                operation = scenarioRequest.SendWebRequest();
            }
            catch (InvalidOperationException exception)
            {
                ReleaseScenarioRequest();
                sensitivityLoading = false;
                scenarioError = $"Could not start the sensitivity request. {exception.Message}";
                yield break;
            }

            yield return operation;
            sensitivityLoading = false;

            if (scenarioRequest.result != UnityWebRequest.Result.Success)
            {
                scenarioError = $"Could not run the sensitivity check. {scenarioRequest.error}";
                ReleaseScenarioRequest();
                yield break;
            }

            var json = scenarioRequest.downloadHandler.data;
            ReleaseScenarioRequest();
            try
            {
                using var stream = new MemoryStream(json, writable: false);
                var result = DemGrid.ReadJson<SensitivityGrid>(stream);
                if (!terrain.Grid.Matches(result.Grid))
                    throw new InvalidDataException("Sensitivity grid metadata differs from the loaded terrain.");
                sensitivity = result.Sensitivity;
            }
            catch (Exception exception) when (exception is InvalidDataException or JsonException)
            {
                scenarioError = $"Could not read the sensitivity result. {exception.Message}";
            }
        }

        private IEnumerator LoadScenario(string url)
        {
            scenarioRequest = UnityWebRequest.Get(url);
            scenarioRequest.timeout = 60;

            UnityWebRequestAsyncOperation operation;
            try
            {
                operation = scenarioRequest.SendWebRequest();
            }
            catch (InvalidOperationException exception)
            {
                ReleaseScenarioRequest();
                scenarioLoading = false;
                scenarioError = $"Could not start the scenario request. {exception.Message}";
                yield break;
            }

            yield return operation;
            scenarioLoading = false;

            if (scenarioRequest.result != UnityWebRequest.Result.Success)
            {
                scenarioError = $"Could not run the scenario. {scenarioRequest.error}";
                ReleaseScenarioRequest();
                yield break;
            }

            var json = scenarioRequest.downloadHandler.data;
            ReleaseScenarioRequest();
            ApplyScenario(json);
        }

        private void ApplyScenario(byte[] json)
        {
            ScenarioGrid scenario;
            Color32[] pixels;
            float maxDepth;

            try
            {
                using var stream = new MemoryStream(json, writable: false);
                scenario = DemGrid.ReadJson<ScenarioGrid>(stream);
                pixels = ScenarioLayer.Pack(terrain, scenario, out maxDepth);
            }
            catch (Exception exception) when (exception is InvalidDataException or JsonException)
            {
                scenarioError = $"Could not apply the scenario. {exception.Message}";
                return;
            }

            var grid = terrain.Grid;
            if (pondedTexture == null)
            {
                pondedTexture = new Texture2D(grid.Cols, grid.Rows, TextureFormat.RGBA32, mipChain: false, linear: true)
                {
                    name = "Scenario ponded depth",
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp
                };
            }

            pondedTexture.SetPixels32(pixels);
            pondedTexture.Apply(updateMipmaps: false);

            scenarioDepths = new float[scenario.PondedDepthM.Length];
            for (int i = 0; i < scenarioDepths.Length; i++)
                scenarioDepths[i] = scenario.PondedDepthM[i] ?? 0f;

            scenarioSummary = scenario.Summary;
            scenarioSectors = scenario.Sectors;
            scenarioMaxDepth = maxDepth;
            showPonded = true;
            overlayMaterial.SetTexture(PondedId, pondedTexture);
            overlayMaterial.SetFloat(ShowPondedId, 1f);
            terrainRenderer.sharedMaterial = overlayMaterial;
            showFlow = true;
        }

        private static Texture2D CreatePondLegend()
        {
            // Match the stops in FlowOverlay.shader.
            Color shallow = new(1f, 0.60f, 0.75f);
            Color deep = new(0.75f, 0f, 0.30f);

            var ramp = new Texture2D(129, 1, TextureFormat.RGBA32, false, true)
            {
                wrapMode = TextureWrapMode.Clamp
            };
            for (int x = 0; x < ramp.width; x++)
                ramp.SetPixel(x, 0, Color.Lerp(shallow, deep, x / 128f));
            ramp.Apply(false, true);
            return ramp;
        }

        private void ReleaseScenarioRequest()
        {
            scenarioRequest?.Dispose();
            scenarioRequest = null;
        }

        private static Texture2D CreateLegendRamp()
        {
            // Match the linear RGB stops in FlowOverlay.shader.
            Color low = new(0.06f, 0.18f, 0.38f);
            Color mid = new(0.02f, 0.62f, 0.69f);
            Color high = new(1f, 0.76f, 0.14f);

            var ramp = new Texture2D(
                129,
                1,
                TextureFormat.RGBA32,
                false,
                true
            )
            {
                wrapMode = TextureWrapMode.Clamp
            };

            for (int x = 0; x < ramp.width; x++)
            {
                float t = x / 64f;

                ramp.SetPixel(
                    x,
                    0,
                    t <= 1f
                        ? Color.Lerp(low, mid, t)
                        : Color.Lerp(mid, high, t - 1f)
                );
            }

            ramp.Apply(false, true);

            return ramp;
        }

        private void ReleaseRequest()
        {
            request?.Dispose();
            request = null;
        }

        internal void Clear()
        {
            StopAllCoroutines();

            request?.Abort();
            ReleaseRequest();

            loading = false;
            error = null;

            scenarioRequest?.Abort();
            ReleaseScenarioRequest();
            scenarioLoading = false;
            sensitivityLoading = false;
            sensitivity = null;
            scenarioError = null;
            scenarioSummary = null;
            scenarioSectors = null;
            scenarioDepths = null;
            if (pondedTexture != null)
            {
                Destroy(pondedTexture);
                pondedTexture = null;
            }

            terrain = null;
            Flow = null;

            overlayPixels = null;
            hotspots = null;

            hotspotFilter = 0;
            appliedHotspotFilter = 0;

            appliedHotspotSector = selectedSector;
            hotspotPage = 0;

            if (overlayMaterial != null)
            {
                terrainRenderer.sharedMaterial = terrainMaterial;

                Destroy(overlayMaterial);
                overlayMaterial = null;
            }

            if (texture != null)
            {
                Destroy(texture);
                texture = null;
            }
        }

        private void OnDisable()
        {
            Clear();
        }

        private void OnDestroy()
        {
            if (legendRamp != null)
                Destroy(legendRamp);
            if (pondLegend != null)
                Destroy(pondLegend);
        }
    }
}
