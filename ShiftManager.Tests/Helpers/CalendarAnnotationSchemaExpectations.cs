using Microsoft.EntityFrameworkCore;

namespace ShiftManager.Tests.Helpers;

/// <summary>One foreign key of the annotation tables, as 05 §4 and FND-02 decide it.</summary>
internal sealed record ExpectedForeignKey(string Table, string Column, string PrincipalTable, DeleteBehavior OnDelete)
{
    /// <summary>SQLite's spelling of <see cref="OnDelete"/> in <c>PRAGMA foreign_key_list</c>.</summary>
    public string SqliteAction => OnDelete switch
    {
        DeleteBehavior.Cascade => "CASCADE",
        DeleteBehavior.SetNull => "SET NULL",
        _ => throw new InvalidOperationException($"Not an annotation delete behaviour: {OnDelete}")
    };

    public override string ToString() => $"{Table}.{Column} -> {PrincipalTable} {OnDelete}";
}

/// <summary>One index of the annotation tables (05 §4). <see cref="Filter"/> null = not a partial index.</summary>
internal sealed record ExpectedIndex(string Table, string[] Columns, bool Unique, string? Filter = null)
{
    public override string ToString() => $"{(Unique ? "UNIQUE " : "")}{Table}({string.Join(", ", Columns)}){(Filter == null ? "" : " WHERE " + Filter)}";
}

/// <summary>
/// FND-02: the schema of 05 §4 written out once, as data. The model test (<c>CalendarAnnotationSchemaTests</c>) checks
/// the EF model against it and the migration test (<c>CalendarAnnotationMigrationTests</c>) checks the SQL the
/// migration really produced against the same rows, so the model and the migration cannot drift apart unnoticed.
/// </summary>
internal static class CalendarAnnotationSchemaExpectations
{
    public const string FreeTexts = "CalendarFreeTexts";
    public const string FreeTextRevisions = "CalendarFreeTextRevisions";
    public const string CellNotes = "CalendarCellNotes";
    public const string CellNoteRevisions = "CalendarCellNoteRevisions";
    public const string ModePreferences = "UserCalendarModePreferences";
    public const string StagedChanges = "DraftAnnotationChanges";

    public static readonly string[] Tables =
    {
        FreeTexts, FreeTextRevisions, CellNotes, CellNoteRevisions, ModePreferences, StagedChanges
    };

    /// <summary>
    /// The anchor block of 05 section 4: the columns a Free Text carries, which a Cell Note carries too ("same anchor
    /// columns as CalendarFreeText") and a staged change carries too ("same anchor columns as CalendarFreeText ...").
    /// Same name, same type, same nullability and the same maximum length on every table in <see cref="AnchorTables"/>
    /// (R103: the staged table had lost the typed scope ids and the tab-name snapshots). The typed scope ids and the
    /// snapshots have a foreign key only where <see cref="ForeignKeys"/> lists one, which for the staged table is TabId,
    /// SubjectUserId and ShiftTypeId.
    /// </summary>
    public static readonly string[] AnchorColumns =
    {
        "ScopeKey", "CalendarKey", "TabId", "TabNameEn", "TabNameHe", "CalendarKind", "MoleculeId", "JobTypeId", "AreaId",
        "DeskCompanyId", "AnchorKind", "Date", "TargetId", "SubjectUserId", "ShiftTypeId"
    };

    /// <summary>The tables that carry <see cref="AnchorColumns"/>; the first one is the reference.</summary>
    public static readonly string[] AnchorTables = { FreeTexts, CellNotes, StagedChanges };

    /// <summary>The columns R103 added to <c>DraftAnnotationChanges</c>: nullable, plain (no foreign key).</summary>
    public static readonly string[] StagedDetailColumns =
    {
        "MoleculeId", "JobTypeId", "AreaId", "DeskCompanyId", "TabNameEn", "TabNameHe"
    };

    // Op values are the numbers of DraftAnnotationOp (FreeTextSet = 1, NoteAdd = 2, NoteEdit = 3, NoteDelete = 4).
    public const string FreeTextSetOnly = "\"Op\" = 1";
    public const string NoteEditOrDelete = "\"Op\" IN (3, 4)";

    public static IReadOnlyList<ExpectedForeignKey> ForeignKeys { get; } = BuildForeignKeys();

    public static IReadOnlyList<ExpectedIndex> Indexes { get; } = new[]
    {
        new ExpectedIndex(FreeTexts, new[] { "ScopeKey", "AnchorKind", "Date", "TargetId" }, Unique: true),
        new ExpectedIndex(FreeTexts, new[] { "CalendarKey", "Date" }, Unique: false),
        new ExpectedIndex(FreeTextRevisions, new[] { "FreeTextId", "Version" }, Unique: true),
        new ExpectedIndex(CellNotes, new[] { "CalendarKey", "Date" }, Unique: false),
        new ExpectedIndex(CellNotes, new[] { "ScopeKey", "AnchorKind", "Date", "TargetId" }, Unique: false),
        new ExpectedIndex(CellNoteRevisions, new[] { "CellNoteId", "Version" }, Unique: false),
        new ExpectedIndex(ModePreferences, new[] { "UserId", "CalendarKey" }, Unique: true),
        new ExpectedIndex(StagedChanges, new[] { "DraftSessionId" }, Unique: false),
        new ExpectedIndex(StagedChanges, new[] { "DraftSessionId", "ScopeKey", "AnchorKind", "Date", "TargetId" },
            Unique: true, FreeTextSetOnly),
        new ExpectedIndex(StagedChanges, new[] { "DraftSessionId", "CellNoteId" }, Unique: true, NoteEditOrDelete)
    };

    private static List<ExpectedForeignKey> BuildForeignKeys()
    {
        var all = new List<ExpectedForeignKey>();

        // The anchor's typed scope columns are integrity and cleanup aids only: identity lives in the non-null ScopeKey
        // and TargetId, so deleting a molecule, job type, area, desk, shift type or tab must keep the text (SetNull)
        // and never add a new reason for those deletes to fail. The subject's rows are person data and go with them.
        foreach (var table in new[] { FreeTexts, CellNotes })
        {
            all.Add(new(table, "TabId", "ShiftTabs", DeleteBehavior.SetNull));
            all.Add(new(table, "MoleculeId", "Molecules", DeleteBehavior.SetNull));
            all.Add(new(table, "JobTypeId", "JobTypes", DeleteBehavior.SetNull));
            all.Add(new(table, "AreaId", "Areas", DeleteBehavior.SetNull));
            all.Add(new(table, "DeskCompanyId", "Companies", DeleteBehavior.SetNull));
            all.Add(new(table, "ShiftTypeId", "ShiftTypes", DeleteBehavior.SetNull));
            all.Add(new(table, "SubjectUserId", "Users", DeleteBehavior.Cascade));
        }

        // Authorship is a permission: a deleted author becomes NULL, never somebody else.
        all.Add(new(FreeTexts, "CreatedByUserId", "Users", DeleteBehavior.SetNull));
        all.Add(new(FreeTexts, "UpdatedByUserId", "Users", DeleteBehavior.SetNull));
        all.Add(new(CellNotes, "AuthorUserId", "Users", DeleteBehavior.SetNull));
        all.Add(new(CellNotes, "DeletedByUserId", "Users", DeleteBehavior.SetNull));

        all.Add(new(FreeTextRevisions, "FreeTextId", FreeTexts, DeleteBehavior.Cascade));
        all.Add(new(FreeTextRevisions, "EditorUserId", "Users", DeleteBehavior.SetNull));
        all.Add(new(FreeTextRevisions, "ViaDraftSessionId", "DraftSessions", DeleteBehavior.SetNull));
        all.Add(new(CellNoteRevisions, "CellNoteId", CellNotes, DeleteBehavior.Cascade));
        all.Add(new(CellNoteRevisions, "EditorUserId", "Users", DeleteBehavior.SetNull));
        all.Add(new(CellNoteRevisions, "ViaDraftSessionId", "DraftSessions", DeleteBehavior.SetNull));

        all.Add(new(ModePreferences, "UserId", "Users", DeleteBehavior.Cascade));

        all.Add(new(StagedChanges, "DraftSessionId", "DraftSessions", DeleteBehavior.Cascade));
        all.Add(new(StagedChanges, "CellNoteId", CellNotes, DeleteBehavior.SetNull));
        all.Add(new(StagedChanges, "SubjectUserId", "Users", DeleteBehavior.Cascade));
        all.Add(new(StagedChanges, "ShiftTypeId", "ShiftTypes", DeleteBehavior.SetNull));
        all.Add(new(StagedChanges, "TabId", "ShiftTabs", DeleteBehavior.SetNull));
        return all;
    }
}
