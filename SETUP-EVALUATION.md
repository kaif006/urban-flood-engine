# Evaluation setup (Windows PowerShell)

The shared domain is restored using the bounds in the bundled OSM coverage generator (67.04, 24.86, 67.19, 24.97). The regenerated padded raster is included. The original individual reporting polygons were not included in the source archive; obtain them from the original database or team GIS files. Do not substitute invented boundaries.

From the repository root, with Docker Desktop and .NET 8 installed:

```powershell
Copy-Item .env.example .env -ErrorAction Stop # only if .env does not already exist
python -m venv .venv
.\.venv\Scripts\python.exe -m pip install -r db/requirements.txt
Get-Content .env | ForEach-Object { if ($_ -match '^([A-Za-z_][A-Za-z0-9_]*)=(.*)$') { [Environment]::SetEnvironmentVariable($Matches[1],$Matches[2],'Process') } }
docker compose up -d --build db
docker compose exec db pg_isready -U $env:POSTGRES_USER -d $env:POSTGRES_DB
.\.venv\Scripts\python.exe db/scripts/ingest.py dem --aoi-name gulshan_jauhar --bbox 67.04 24.86 67.19 24.97 --srtm data/raw/N24E067.tif
```
Wait until the database is healthy before ingestion. **Ingestion replaces flood.dem_tiles**; back up an existing database first. Do not delete the Docker volume.

Export original polygons from the original PostGIS database, if available:

```sql
SELECT jsonb_build_object('type','FeatureCollection','features',jsonb_agg(jsonb_build_object('type','Feature','properties',jsonb_build_object('name',name),'geometry',ST_AsGeoJSON(geom)::jsonb))) FROM flood.aoi WHERE name IN ('gulshan_e_iqbal','gulistan_e_jauhar');
```
Save the JSON result as `data/raw/reporting_sectors.geojson` (WGS84), then:

```powershell
.\.venv\Scripts\python.exe db/scripts/ingest.py sectors --geojson data/raw/reporting_sectors.geojson
Get-Content db/scripts/verify_study.sql -Raw | docker compose exec -T db psql -U $env:POSTGRES_USER -d $env:POSTGRES_DB
 dotnet run --project backend/tests/FloodEngine.Core.Tests
$env:ConnectionStrings__FloodDatabase="Host=127.0.0.1;Port=$env:POSTGRES_PORT;Database=$env:POSTGRES_DB;Username=$env:POSTGRES_USER;Password=$env:POSTGRES_PASSWORD"
dotnet run --project backend/src/FloodEngine.Api -- --urls http://127.0.0.1:5080
```
Open Unity as described in README. Verify both sector overlays and all five endpoints. The sector-dependent API requires the original polygons; mock mode is not evidence of live results.

## Verification status
Offline raster regeneration executed: padded raster 545 columns x 451 rows, 30 m, EPSG:32642. Cell-centre mask using shared bounds: 205176 valid cells, min -2.4454339 m, max 120 m, mean 33.308235 m. PostGIS clipping can retain an extra empty border compared with the cell-centre bounding box; verify the report's 512 x 414 grid and 6792 NoData cells using the SQL above. Routing terminals, peak accumulation, sector counts, hotspot groups, rainfall tests and Unity runtime have not been reproduced here. Rainfall remains a user-defined screening scenario, not live weather or validated hydrodynamics.
