using Microsoft.EntityFrameworkCore;
using ProductionService.Domain.Entities;
using ProductionService.Domain.Interfaces;
using ProductionService.Infrastructure.Persistence;
using ProductionService.Infrastructure.Persistence.Entities;

namespace ProductionService.Infrastructure.Repositories;

public class MrpRunRepository : IMrpRunRepository
{
    private readonly ProductionDbContext _db;

    public MrpRunRepository(ProductionDbContext db) => _db = db;

    public async Task<MrpRun?> GetByIdAsync(string id, CancellationToken ct = default)
    {
        if (!Guid.TryParse(id, out var g)) return null;
        var e = await _db.MrpRuns.AsNoTracking().Include(x => x.Suggestions).FirstOrDefaultAsync(x => x.Id == g, ct);
        return e is null ? null : Map(e);
    }

    public async Task<IReadOnlyList<MrpRun>> GetAllAsync(int limit, CancellationToken ct = default)
    {
        var list = await _db.MrpRuns.AsNoTracking()
            .Include(x => x.Suggestions)
            .OrderByDescending(x => x.RunAtUtc)
            .Take(Math.Clamp(limit, 1, 200))
            .ToListAsync(ct);
        return list.Select(Map).ToList();
    }

    public async Task CreateAsync(MrpRun model, CancellationToken ct = default)
    {
        var e = new MrpRunEntity
        {
            Id = model.Id == Guid.Empty ? Guid.NewGuid() : model.Id,
            RunAtUtc = model.RunAtUtc,
            RequestedByUserId = model.RequestedByUserId,
            Status = (int)model.Status,
            Error = model.Error,
            Suggestions = model.Suggestions.Select(s => new PlannedOrderSuggestionEntity
            {
                Id = s.Id == Guid.Empty ? Guid.NewGuid() : s.Id,
                PartId = s.PartId,
                Type = (int)s.Type,
                GrossRequirement = s.GrossRequirement,
                AvailableStock = s.AvailableStock,
                NetRequirement = s.NetRequirement,
                DueDateUtc = s.DueDateUtc,
                Status = (int)s.Status,
                Note = s.Note
            }).ToList()
        };
        foreach (var s in e.Suggestions) s.MrpRunId = e.Id;

        await _db.MrpRuns.AddAsync(e, ct);
        await _db.SaveChangesAsync(ct);

        model.Id = e.Id;
        for (var i = 0; i < model.Suggestions.Count; i++)
        {
            model.Suggestions[i].Id = e.Suggestions[i].Id;
            model.Suggestions[i].MrpRunId = e.Id;
        }
    }

    public async Task<PlannedOrderSuggestion?> GetSuggestionByIdAsync(string suggestionId, CancellationToken ct = default)
    {
        if (!Guid.TryParse(suggestionId, out var g)) return null;
        var e = await _db.PlannedOrderSuggestions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == g, ct);
        return e is null ? null : MapSuggestion(e);
    }

    public async Task<bool> UpdateSuggestionAsync(PlannedOrderSuggestion suggestion, CancellationToken ct = default)
    {
        var e = await _db.PlannedOrderSuggestions.FirstOrDefaultAsync(x => x.Id == suggestion.Id, ct);
        if (e is null) return false;

        e.Status = (int)suggestion.Status;
        e.CreatedProductionOrderId = suggestion.CreatedProductionOrderId;
        e.Note = suggestion.Note;
        await _db.SaveChangesAsync(ct);
        return true;
    }

    private static MrpRun Map(MrpRunEntity e) => new()
    {
        Id = e.Id,
        RunAtUtc = e.RunAtUtc,
        RequestedByUserId = e.RequestedByUserId,
        Status = (MrpRunStatus)e.Status,
        Error = e.Error,
        Suggestions = e.Suggestions.Select(MapSuggestion).ToList()
    };

    private static PlannedOrderSuggestion MapSuggestion(PlannedOrderSuggestionEntity s) => new()
    {
        Id = s.Id,
        MrpRunId = s.MrpRunId,
        PartId = s.PartId,
        Type = (SuggestionType)s.Type,
        GrossRequirement = s.GrossRequirement,
        AvailableStock = s.AvailableStock,
        NetRequirement = s.NetRequirement,
        DueDateUtc = s.DueDateUtc,
        Status = (SuggestionStatus)s.Status,
        CreatedProductionOrderId = s.CreatedProductionOrderId,
        Note = s.Note
    };
}
