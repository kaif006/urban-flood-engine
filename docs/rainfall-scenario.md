# Rainfall scenario layer

Addresses the main limit of the D8 engine: accumulation counts upstream cells, so 10 mm and
100 mm of rain gave identical output. The scenario layer adds rainfall, losses, pond storage
and ponded depth on top of the existing D8 result. It is a **screening estimate**, not a
hydrodynamic simulation.

## Endpoint

```
GET /api/v1/domains/gulshan_jauhar/scenario
    ?rainfallMm=100            required, 0-1000
    &durationHours=2           default 1, (0-168]
    &runoffCoefficient=0.8     default 0.8, 0-1
    &drainageCapacityMmPerHour=5   default 0, 0-500
    &minPondDepthM=0.1         default 0.1, 0-5 (pits shallower than this are treated as DEM noise)
    &compact=true              optional, omits the large volume/discharge/depression arrays
```

Returns grid metadata, the scenario echo, a summary (total runoff, stored, leaving domain,
pond count), the 100 largest ponds, per-cell arrays (`routedVolumeM3`, `meanDischargeM3PerS`,
`depressionDepthM`, `pondedDepthM`, null = NoData) and a `limitations` list for clients to show.

## Model

1. Runoff depth: `R = max(0, P*C - D*T)` mm, with P rainfall, C runoff coefficient,
   D drainage/loss rate (mm/h), T duration (h).
2. Volume per cell: `v = R/1000 * delta^2` (m3). Routed volume at a cell replaces the
   cell count: `V(c) = v + sum(V(n))` over upstream neighbours, so without ponds
   `V = A(c) * v`.
3. Depressions: cells raised by depression filling (`z' > z`) form ponds (8-connected, same
   spill level). Capacity `= sum((z' - z)) * delta^2`.
4. Fill-and-spill: at a pond outlet the pond takes `min(inflow, remaining capacity)`; only the
   excess continues downstream. Upstream ponds therefore fill before downstream ones.
5. Ponded depth: the water level `h` in the pond with `sum(max(0, h - z)) * delta^2 = stored`,
   capped at the spill level.
6. Mean discharge: `Q = V / (T * 3600)` m3/s (uniform-intensity assumption).

Mass balance is checked in the tests: `runoff = stored + leaving the domain`.

## What this still cannot do

- Flow velocity, time-stepped flood duration, or spreading beyond the filled depressions.
- Sewer/drain networks (drainage is one lumped mm/h number).
- Spatially varying runoff coefficient (roads/buildings are not used in routing).
- Street-scale depth: the DEM is a 30 m surface model.
- Any claim of accuracy: no validation against observed flooding yet.

## Suggested wording for the report

> Section 3.5.4 / 3.7.3: The engine now accepts a rainfall scenario (depth, duration, runoff
> coefficient, lumped drainage loss). Runoff volume is routed along D8 paths and stored in
> filled depressions up to their capacity, giving a scenario-dependent routed volume,
> mean discharge and ponded depth per cell. This is a documented screening model, not a
> hydrodynamic simulation; it is still unvalidated against observed flooding.

## DEM-noise filter and sensitivity check

- `minPondDepthM` (default 0.1 m): a filled depression whose deepest cell is shallower than this holds no water. It stops 1 cm radar artefacts from counting as storage. The value is an assumption, not a calibrated one.
- `GET /api/v1/domains/gulshan_jauhar/scenario/sensitivity?rainfallMm=100&sigmaM=1&runs=10` perturbs the DEM with smooth zero-mean noise of standard deviation `sigmaM`, reruns routing and the scenario `runs` times (fixed seed, so repeatable) and returns min / median / max of stored volume, pond count, full-pond count and deepest ponded depth, overall and per sector. A wide range means the result depends on DEM error. The noise model is a simple assumption, not a model of SRTM error. It is CPU-heavy (each run reroutes the whole grid).
- Quick check on the 61x58 sample raster in `data/processed` (100 mm, 2 h, C 0.8, drainage 5 mm/h): with +-1 m noise, stored volume ranged about 118k to 166k m3 (median about 132k) against 114k with no noise, and pond count 18 to 27 against 20. This is the sample raster, not the 512x414 study grid; re-run on the real grid before quoting numbers.

## Routing cache

`/flow`, `/sectors`, `/scenario` and `/scenario/sensitivity` share one in-memory copy of the DEM, its D8 routing and the sector masks, refreshed after 10 minutes. This removes the per-request recomputation listed as a limitation in the report. Restart the API to pick up a re-ingested DEM immediately.
