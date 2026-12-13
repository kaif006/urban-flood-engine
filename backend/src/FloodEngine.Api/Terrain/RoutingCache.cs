using FloodEngine.Core;

namespace FloodEngine.Api.Terrain;

/// <summary>One cached domain: the DEM, its D8 routing, and (lazily) the sector masks.</summary>
internal sealed class CachedDomain(DemGrid dem, D8Result flow, DateTime expiresUtc)
{
    private readonly SemaphoreSlim sectorGate = new(1, 1);
    private IReadOnlyList<SectorMask>? sectors;

    public DemGrid Dem { get; } = dem;
    public D8Result Flow { get; } = flow;
    public DateTime ExpiresUtc { get; } = expiresUtc;

    public async Task<IReadOnlyList<SectorMask>> GetSectorsAsync(
        PostgisSectorReader reader, CancellationToken cancellationToken)
    {
        if (sectors != null)
            return sectors;

        await sectorGate.WaitAsync(cancellationToken);
        try
        {
            return sectors ??= await reader.ReadAsync(Dem.Grid, Dem.ElevationM.Length, cancellationToken);
        }
        finally
        {
            sectorGate.Release();
        }
    }
}

/// <summary>
/// Keeps the DEM and its routing in memory so /flow, /sectors and /scenario do not recompute
/// them on every request. Entries expire so a re-ingested DEM is picked up.
/// </summary>
internal sealed class RoutingCache(PostgisDemReader demReader)
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Dictionary<string, CachedDomain> entries = new();

    public async Task<CachedDomain> GetAsync(string domainId, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (entries.TryGetValue(domainId, out var cached) && cached.ExpiresUtc > DateTime.UtcNow)
                return cached;

            var dem = await demReader.ReadAsync(domainId, cancellationToken);
            var grid = dem.Grid;
            var flow = D8Routing.Run(grid.Rows, grid.Cols, grid.CellSizeM, dem.ElevationM);
            return entries[domainId] = new CachedDomain(dem, flow, DateTime.UtcNow + Lifetime);
        }
        finally
        {
            gate.Release();
        }
    }
}
