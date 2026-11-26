using Microsoft.EntityFrameworkCore;
using ProductionService.Domain.Entities;
using ProductionService.Domain.Interfaces;
using ProductionService.Infrastructure.Persistence;

namespace ProductionService.Infrastructure.Repositories;

/// <summary>R31 — bảng <c>ai_signals</c>, <c>ai_signal_feedback</c>.</summary>
public class AiSignalRepository : IAiSignalRepository
{
    private readonly ProductionDbContext _db;

    public AiSignalRepository(ProductionDbContext db) => _db = db;

    public Task<AiSignal?> GetAsync(Guid id, CancellationToken ct = default)
        => _db.AiSignals.Include(s => s.Feedback).FirstOrDefaultAsync(s => s.Id == id, ct);

    public async Task<IReadOnlyList<AiSignal>> QueryAsync(Guid? stationId, string? detectorCode, AiSignalState? state, DateTimeOffset? from,
        DateTimeOffset? to, CancellationToken ct = default)
    {
        var q = _db.AiSignals.AsNoTracking().Include(s => s.Feedback).AsQueryable();
        if (stationId is { } station) q = q.Where(s => s.StationId == station);
        if (!string.IsNullOrWhiteSpace(detectorCode)) q = q.Where(s => s.DetectorCode == detectorCode);
        if (state is { } st) q = q.Where(s => s.State == st);
        if (from is { } f) q = q.Where(s => s.DetectedAtUtc >= f);
        if (to is { } t) q = q.Where(s => s.DetectedAtUtc < t);
        return await q.OrderByDescending(s => s.DetectedAtUtc).Take(2_000).ToListAsync(ct);
    }

    public async Task AddAsync(AiSignal signal, CancellationToken ct = default)
    {
        _db.AiSignals.Add(signal);
        await _db.SaveChangesAsync(ct);
    }

    public Task SaveAsync(AiSignal signal, CancellationToken ct = default) => _db.SaveChangesAsync(ct);

    public async Task<IReadOnlyList<AiSignalFeedback>> GetFeedbackAsync(DateTimeOffset? since, CancellationToken ct = default)
    {
        var q = _db.AiSignalFeedback.AsNoTracking().AsQueryable();
        q = since is { } s ? q.Where(f => f.CreatedAtUtc >= s) : q.Where(f => f.SyncedAtUtc == null);
        return await q.OrderBy(f => f.CreatedAtUtc).Take(5_000).ToListAsync(ct);
    }

    public async Task MarkFeedbackSyncedAsync(IReadOnlyCollection<Guid> feedbackIds, DateTimeOffset syncedAtUtc, CancellationToken ct = default)
    {
        if (feedbackIds.Count == 0) return;
        await _db.AiSignalFeedback.Where(f => feedbackIds.Contains(f.Id))
            .ExecuteUpdateAsync(set => set.SetProperty(f => f.SyncedAtUtc, syncedAtUtc), ct);
    }
}
