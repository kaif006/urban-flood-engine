\set ON_ERROR_STOP on
WITH m AS (SELECT * FROM flood.dem_matrix('gulshan_jauhar'))
SELECT ncols,nrows,srid,origin_x,origin_y,cell_size,
 (SELECT count(v) FROM unnest(elev) v) AS valid_cells,
 (SELECT count(*)-count(v) FROM unnest(elev) v) AS nodata_cells,
 (SELECT min(v) FROM unnest(elev) v) AS min_m,
 (SELECT max(v) FROM unnest(elev) v) AS max_m,
 (SELECT avg(v) FROM unnest(elev) v) AS mean_m FROM m;
SELECT name FROM flood.aoi WHERE name IN ('gulshan_jauhar','gulshan_e_iqbal','gulistan_e_jauhar') ORDER BY name;
