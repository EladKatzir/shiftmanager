using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models;

namespace ShiftManager.Services;

public class CalendarRowOrderService : ICalendarRowOrderService
{
    private readonly AppDbContext _db;
    public CalendarRowOrderService(AppDbContext db) => _db = db;

    public async Task<Dictionary<(string, string), int>> GetOrderMapAsync(int userId, string contextKey)
    {
        var rows = await _db.UserCalendarRowOrders
            .Where(o => o.UserId == userId && o.ContextKey == contextKey)
            .Select(o => new { o.GroupId, o.RowId, o.SortOrder })
            .ToListAsync();
        return rows.ToDictionary(o => (o.GroupId, o.RowId), o => o.SortOrder);
    }

    public async Task SaveOrderAsync(int userId, string contextKey, string groupId, IReadOnlyList<string> itemIds,
        IReadOnlyList<string>? defaultOrder = null)
    {
        // The namespace is rewritten (delete + insert) from the MERGE of the saved order and the sent one (D12, see MergeOrder), so a save
        // from a filtered view (Just mine, a calendar tab, a distribution-list filter) does not wipe the positions of the rows it hides.
        // ExecuteDeleteAsync commits immediately on its own, so without a transaction a failed insert would leave the user's order
        // WIPED (#6). Wrap read + delete + insert in a transaction so they are atomic; participate in an ambient transaction if the
        // caller opened one.
        var ownsTransaction = _db.Database.CurrentTransaction == null;
        await using var tx = ownsTransaction ? await _db.Database.BeginTransactionAsync() : null;

        var saved = await _db.UserCalendarRowOrders
            .Where(o => o.UserId == userId && o.ContextKey == contextKey && o.GroupId == groupId)
            .OrderBy(o => o.SortOrder).ThenBy(o => o.RowId)
            .Select(o => o.RowId)
            .ToListAsync();
        // F-A (D23): with NOTHING stored for this namespace yet there is no order to merge into, and the rows a partial view hides would get no
        // stored position (the grid draws positioned rows first, so they would jump to the end). The caller's full default order stands in
        // for the saved one: the stored order becomes that order with the moved visible rows changed, hidden rows in their default slots.
        if (saved.Count == 0 && defaultOrder is { Count: > 0 })
            saved = SeedFromDefaultOrder(defaultOrder);
        var merged = MergeOrder(saved, itemIds);

        await _db.UserCalendarRowOrders
            .Where(o => o.UserId == userId && o.ContextKey == contextKey && o.GroupId == groupId)
            .ExecuteDeleteAsync();

        for (var i = 0; i < merged.Count; i++)
        {
            _db.UserCalendarRowOrders.Add(new UserCalendarRowOrder
            {
                UserId = userId,
                ContextKey = contextKey,
                GroupId = groupId,
                RowId = merged[i],
                SortOrder = i
            });
        }
        await _db.SaveChangesAsync();
        if (ownsTransaction) await tx!.CommitAsync();
    }

    /// <summary>The default order as a saved one: each id once (the first occurrence counts - the unique index must never see an id twice),
    /// empty ids skipped.</summary>
    private static List<string> SeedFromDefaultOrder(IReadOnlyList<string> defaultOrder) =>
        defaultOrder.Where(id => !string.IsNullOrEmpty(id)).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>
    /// D12: the saved order of a namespace with the sent (possibly partial) order merged in. The sent rows take, in the order they were
    /// sent, the slots the visible rows held in the saved order; every other saved row (hidden by the sender's filter, or since
    /// deleted) keeps its slot, so hidden rows keep their saved positions relative to each other. A sent row with no saved slot takes
    /// a new slot after the saved ones. A sender that shows every saved row therefore gets exactly the order it sent.
    /// </summary>
    internal static List<string> MergeOrder(IReadOnlyList<string> saved, IReadOnlyList<string> sent)
    {
        var visible = new HashSet<string>(sent, StringComparer.Ordinal);
        var merged = saved.ToList();
        var slots = new List<int>();
        for (var i = 0; i < merged.Count; i++)
        {
            if (visible.Contains(merged[i])) slots.Add(i);
        }
        while (slots.Count < sent.Count)
        {
            slots.Add(merged.Count);
            merged.Add(string.Empty);
        }
        for (var j = 0; j < sent.Count; j++) merged[slots[j]] = sent[j];
        return merged;
    }
}
