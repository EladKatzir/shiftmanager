namespace ShiftManager.Services;

public interface ICalendarRowOrderService
{
    /// <summary>All saved positions for a user+context as (GroupId, RowId) → SortOrder.</summary>
    Task<Dictionary<(string GroupId, string RowId), int>> GetOrderMapAsync(int userId, string contextKey);

    /// <summary>Save the ordering of one namespace. groupId "" = category order (itemIds are group ids);
    /// a real groupId = row order in that group (itemIds are row ids). itemIds are the rows the caller's view shows, which may be
    /// fewer than the saved ones (Just mine, a calendar tab): they are MERGED into the saved order (D12), so rows the view hides keep
    /// their saved positions relative to each other. A view that shows every saved row gets exactly the order it sent.</summary>
    /// <param name="defaultOrder">F-A, D23: the full default order of the namespace - every row of the calendar in the order the grid draws
    /// them with nothing saved, the rows the caller's view hides included. When the namespace has NOTHING stored yet it seeds the merge, so the
    /// first save from a partial view stores the default order with only the moved rows changed and the hidden rows keep their default slots.
    /// Ignored once an order is stored; null / empty = the merge has nothing to seed from (the caller's rows alone are stored, as before).</param>
    Task SaveOrderAsync(int userId, string contextKey, string groupId, IReadOnlyList<string> itemIds,
        IReadOnlyList<string>? defaultOrder = null);
}
