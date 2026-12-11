using ShiftManager.Data;

namespace ShiftManager.Services.Annotations;

public sealed class CalendarAnnotationService : ICalendarAnnotationService
{
    public CalendarAnnotationService(AppDbContext db, TimeProvider timeProvider) { }
    public Task<AnnotationRange> GetRangeAsync(CalendarRef cal, DateOnly from, DateOnly to) => throw new NotImplementedException();
    public Task<CellAnnotationDetail> GetCellAsync(CellAnchor a) => throw new NotImplementedException();
    public Task<SaveResult> SaveFreeTextAsync(CellAnchor a, string text, int baseVersion, int editorUserId) => throw new NotImplementedException();
    public Task<IReadOnlyList<FreeTextRevisionView>> GetFreeTextHistoryAsync(CellAnchor a) => throw new NotImplementedException();
    public Task<SaveResult> RestoreFreeTextAsync(CellAnchor a, int version, int baseVersion, int userId) => throw new NotImplementedException();
    public Task<NoteResult> CreateNoteAsync(CellAnchor a, string text, int authorId) => throw new NotImplementedException();
    public Task<NoteResult> EditNoteAsync(int noteId, string text, int baseVersion, int userId) => throw new NotImplementedException();
    public Task<NoteResult> DeleteNoteAsync(int noteId, int userId, bool asModerator) => throw new NotImplementedException();
    public Task<NoteResult> RestoreNoteAsync(int noteId, int version, int userId) => throw new NotImplementedException();
    public Task<IReadOnlyList<NoteRevisionView>?> GetNoteHistoryAsync(int noteId, bool includeDeletedText) => throw new NotImplementedException();
    public Task<NoteFacts?> GetNoteFactsAsync(int noteId) => throw new NotImplementedException();
}
