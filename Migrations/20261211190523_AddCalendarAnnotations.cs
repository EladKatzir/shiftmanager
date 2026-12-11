using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShiftManager.Migrations
{
    /// <summary>
    /// FND-02 (05 §4): the annotation data plane — Free Text, Cell Notes, their revision history, the per-user calendar
    /// mode preference and the annotation edits staged inside a Draft Mode session. Migration 3 of the notes-excel
    /// release, applied at startup after ApiKeyOwnerHashOnly and ApiKeyVacuum.
    ///
    /// <para><b>Additive by construction:</b> six <c>CreateTable</c> calls and their indexes, nothing else. No existing
    /// table is altered, rebuilt or touched (EF rebuilds a SQLite table only for AddForeignKey/AlterColumn on an existing
    /// one, and this migration has none), so it is a single transaction and cannot interact with the irreversible
    /// ApiKeyOwnerHashOnly steps. Pinned by CalendarAnnotationMigrationTests, which compare the SQL of every pre-existing
    /// schema object before and after.</para>
    ///
    /// <para><b>Down() drops the six tables and with them every annotation text.</b> It must never be run without the
    /// owner's explicit approval; the rollback of the feature is the FF_CALENDAR_ANNOTATIONS switch, not this method.</para>
    /// </summary>
    public partial class AddCalendarAnnotations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CalendarCellNotes",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ScopeKey = table.Column<string>(type: "TEXT", maxLength: 48, nullable: false),
                    CalendarKey = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    TabId = table.Column<int>(type: "INTEGER", nullable: true),
                    TabNameEn = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    TabNameHe = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    CalendarKind = table.Column<int>(type: "INTEGER", nullable: false),
                    MoleculeId = table.Column<int>(type: "INTEGER", nullable: true),
                    JobTypeId = table.Column<int>(type: "INTEGER", nullable: true),
                    AreaId = table.Column<int>(type: "INTEGER", nullable: true),
                    DeskCompanyId = table.Column<int>(type: "INTEGER", nullable: true),
                    AnchorKind = table.Column<int>(type: "INTEGER", nullable: false),
                    Date = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    TargetId = table.Column<int>(type: "INTEGER", nullable: false),
                    SubjectUserId = table.Column<int>(type: "INTEGER", nullable: true),
                    ShiftTypeId = table.Column<int>(type: "INTEGER", nullable: true),
                    AuthorUserId = table.Column<int>(type: "INTEGER", nullable: true),
                    Text = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false),
                    Version = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    DeletedByUserId = table.Column<int>(type: "INTEGER", nullable: true),
                    DeletionKind = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CalendarCellNotes", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CalendarCellNotes_Areas_AreaId",
                        column: x => x.AreaId,
                        principalTable: "Areas",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_CalendarCellNotes_Companies_DeskCompanyId",
                        column: x => x.DeskCompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_CalendarCellNotes_JobTypes_JobTypeId",
                        column: x => x.JobTypeId,
                        principalTable: "JobTypes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_CalendarCellNotes_Molecules_MoleculeId",
                        column: x => x.MoleculeId,
                        principalTable: "Molecules",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_CalendarCellNotes_ShiftTabs_TabId",
                        column: x => x.TabId,
                        principalTable: "ShiftTabs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_CalendarCellNotes_ShiftTypes_ShiftTypeId",
                        column: x => x.ShiftTypeId,
                        principalTable: "ShiftTypes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_CalendarCellNotes_Users_AuthorUserId",
                        column: x => x.AuthorUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_CalendarCellNotes_Users_DeletedByUserId",
                        column: x => x.DeletedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_CalendarCellNotes_Users_SubjectUserId",
                        column: x => x.SubjectUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CalendarFreeTexts",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ScopeKey = table.Column<string>(type: "TEXT", maxLength: 48, nullable: false),
                    CalendarKey = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    TabId = table.Column<int>(type: "INTEGER", nullable: true),
                    TabNameEn = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    TabNameHe = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    CalendarKind = table.Column<int>(type: "INTEGER", nullable: false),
                    MoleculeId = table.Column<int>(type: "INTEGER", nullable: true),
                    JobTypeId = table.Column<int>(type: "INTEGER", nullable: true),
                    AreaId = table.Column<int>(type: "INTEGER", nullable: true),
                    DeskCompanyId = table.Column<int>(type: "INTEGER", nullable: true),
                    AnchorKind = table.Column<int>(type: "INTEGER", nullable: false),
                    Date = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    TargetId = table.Column<int>(type: "INTEGER", nullable: false),
                    SubjectUserId = table.Column<int>(type: "INTEGER", nullable: true),
                    ShiftTypeId = table.Column<int>(type: "INTEGER", nullable: true),
                    Text = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                    Version = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CreatedByUserId = table.Column<int>(type: "INTEGER", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedByUserId = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CalendarFreeTexts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CalendarFreeTexts_Areas_AreaId",
                        column: x => x.AreaId,
                        principalTable: "Areas",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_CalendarFreeTexts_Companies_DeskCompanyId",
                        column: x => x.DeskCompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_CalendarFreeTexts_JobTypes_JobTypeId",
                        column: x => x.JobTypeId,
                        principalTable: "JobTypes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_CalendarFreeTexts_Molecules_MoleculeId",
                        column: x => x.MoleculeId,
                        principalTable: "Molecules",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_CalendarFreeTexts_ShiftTabs_TabId",
                        column: x => x.TabId,
                        principalTable: "ShiftTabs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_CalendarFreeTexts_ShiftTypes_ShiftTypeId",
                        column: x => x.ShiftTypeId,
                        principalTable: "ShiftTypes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_CalendarFreeTexts_Users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_CalendarFreeTexts_Users_SubjectUserId",
                        column: x => x.SubjectUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_CalendarFreeTexts_Users_UpdatedByUserId",
                        column: x => x.UpdatedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "UserCalendarModePreferences",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    UserId = table.Column<int>(type: "INTEGER", nullable: false),
                    CalendarKey = table.Column<string>(type: "TEXT", maxLength: 48, nullable: false),
                    Mode = table.Column<int>(type: "INTEGER", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserCalendarModePreferences", x => x.Id);
                    table.ForeignKey(
                        name: "FK_UserCalendarModePreferences_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CalendarCellNoteRevisions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CellNoteId = table.Column<int>(type: "INTEGER", nullable: false),
                    Version = table.Column<int>(type: "INTEGER", nullable: false),
                    Text = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false),
                    ChangeKind = table.Column<int>(type: "INTEGER", nullable: false),
                    EditorUserId = table.Column<int>(type: "INTEGER", nullable: true),
                    EditedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ViaDraftSessionId = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CalendarCellNoteRevisions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CalendarCellNoteRevisions_CalendarCellNotes_CellNoteId",
                        column: x => x.CellNoteId,
                        principalTable: "CalendarCellNotes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_CalendarCellNoteRevisions_DraftSessions_ViaDraftSessionId",
                        column: x => x.ViaDraftSessionId,
                        principalTable: "DraftSessions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_CalendarCellNoteRevisions_Users_EditorUserId",
                        column: x => x.EditorUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "DraftAnnotationChanges",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    DraftSessionId = table.Column<int>(type: "INTEGER", nullable: false),
                    Op = table.Column<int>(type: "INTEGER", nullable: false),
                    ScopeKey = table.Column<string>(type: "TEXT", maxLength: 48, nullable: false),
                    CalendarKey = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    TabId = table.Column<int>(type: "INTEGER", nullable: true),
                    TabNameEn = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    TabNameHe = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    CalendarKind = table.Column<int>(type: "INTEGER", nullable: false),
                    MoleculeId = table.Column<int>(type: "INTEGER", nullable: true),
                    JobTypeId = table.Column<int>(type: "INTEGER", nullable: true),
                    AreaId = table.Column<int>(type: "INTEGER", nullable: true),
                    DeskCompanyId = table.Column<int>(type: "INTEGER", nullable: true),
                    AnchorKind = table.Column<int>(type: "INTEGER", nullable: false),
                    Date = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    TargetId = table.Column<int>(type: "INTEGER", nullable: false),
                    SubjectUserId = table.Column<int>(type: "INTEGER", nullable: true),
                    ShiftTypeId = table.Column<int>(type: "INTEGER", nullable: true),
                    CellNoteId = table.Column<int>(type: "INTEGER", nullable: true),
                    StagedNoteKey = table.Column<Guid>(type: "TEXT", nullable: true),
                    Text = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    BaseVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DraftAnnotationChanges", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DraftAnnotationChanges_CalendarCellNotes_CellNoteId",
                        column: x => x.CellNoteId,
                        principalTable: "CalendarCellNotes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_DraftAnnotationChanges_DraftSessions_DraftSessionId",
                        column: x => x.DraftSessionId,
                        principalTable: "DraftSessions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_DraftAnnotationChanges_ShiftTabs_TabId",
                        column: x => x.TabId,
                        principalTable: "ShiftTabs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_DraftAnnotationChanges_ShiftTypes_ShiftTypeId",
                        column: x => x.ShiftTypeId,
                        principalTable: "ShiftTypes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_DraftAnnotationChanges_Users_SubjectUserId",
                        column: x => x.SubjectUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CalendarFreeTextRevisions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    FreeTextId = table.Column<int>(type: "INTEGER", nullable: false),
                    Version = table.Column<int>(type: "INTEGER", nullable: false),
                    Text = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                    ChangeKind = table.Column<int>(type: "INTEGER", nullable: false),
                    RestoredFromVersion = table.Column<int>(type: "INTEGER", nullable: true),
                    ViaDraftSessionId = table.Column<int>(type: "INTEGER", nullable: true),
                    EditorUserId = table.Column<int>(type: "INTEGER", nullable: true),
                    EditedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CalendarFreeTextRevisions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CalendarFreeTextRevisions_CalendarFreeTexts_FreeTextId",
                        column: x => x.FreeTextId,
                        principalTable: "CalendarFreeTexts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_CalendarFreeTextRevisions_DraftSessions_ViaDraftSessionId",
                        column: x => x.ViaDraftSessionId,
                        principalTable: "DraftSessions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_CalendarFreeTextRevisions_Users_EditorUserId",
                        column: x => x.EditorUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CalendarCellNoteRevisions_CellNoteId_Version",
                table: "CalendarCellNoteRevisions",
                columns: new[] { "CellNoteId", "Version" });

            migrationBuilder.CreateIndex(
                name: "IX_CalendarCellNoteRevisions_EditorUserId",
                table: "CalendarCellNoteRevisions",
                column: "EditorUserId");

            migrationBuilder.CreateIndex(
                name: "IX_CalendarCellNoteRevisions_ViaDraftSessionId",
                table: "CalendarCellNoteRevisions",
                column: "ViaDraftSessionId");

            migrationBuilder.CreateIndex(
                name: "IX_CalendarCellNotes_AreaId",
                table: "CalendarCellNotes",
                column: "AreaId");

            migrationBuilder.CreateIndex(
                name: "IX_CalendarCellNotes_AuthorUserId",
                table: "CalendarCellNotes",
                column: "AuthorUserId");

            migrationBuilder.CreateIndex(
                name: "IX_CalendarCellNotes_CalendarKey_Date",
                table: "CalendarCellNotes",
                columns: new[] { "CalendarKey", "Date" });

            migrationBuilder.CreateIndex(
                name: "IX_CalendarCellNotes_DeletedByUserId",
                table: "CalendarCellNotes",
                column: "DeletedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_CalendarCellNotes_DeskCompanyId",
                table: "CalendarCellNotes",
                column: "DeskCompanyId");

            migrationBuilder.CreateIndex(
                name: "IX_CalendarCellNotes_JobTypeId",
                table: "CalendarCellNotes",
                column: "JobTypeId");

            migrationBuilder.CreateIndex(
                name: "IX_CalendarCellNotes_MoleculeId",
                table: "CalendarCellNotes",
                column: "MoleculeId");

            migrationBuilder.CreateIndex(
                name: "IX_CalendarCellNotes_ScopeKey_AnchorKind_Date_TargetId",
                table: "CalendarCellNotes",
                columns: new[] { "ScopeKey", "AnchorKind", "Date", "TargetId" });

            migrationBuilder.CreateIndex(
                name: "IX_CalendarCellNotes_ShiftTypeId",
                table: "CalendarCellNotes",
                column: "ShiftTypeId");

            migrationBuilder.CreateIndex(
                name: "IX_CalendarCellNotes_SubjectUserId",
                table: "CalendarCellNotes",
                column: "SubjectUserId");

            migrationBuilder.CreateIndex(
                name: "IX_CalendarCellNotes_TabId",
                table: "CalendarCellNotes",
                column: "TabId");

            migrationBuilder.CreateIndex(
                name: "IX_CalendarFreeTextRevisions_EditorUserId",
                table: "CalendarFreeTextRevisions",
                column: "EditorUserId");

            migrationBuilder.CreateIndex(
                name: "IX_CalendarFreeTextRevisions_FreeTextId_Version",
                table: "CalendarFreeTextRevisions",
                columns: new[] { "FreeTextId", "Version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CalendarFreeTextRevisions_ViaDraftSessionId",
                table: "CalendarFreeTextRevisions",
                column: "ViaDraftSessionId");

            migrationBuilder.CreateIndex(
                name: "IX_CalendarFreeTexts_AreaId",
                table: "CalendarFreeTexts",
                column: "AreaId");

            migrationBuilder.CreateIndex(
                name: "IX_CalendarFreeTexts_CalendarKey_Date",
                table: "CalendarFreeTexts",
                columns: new[] { "CalendarKey", "Date" });

            migrationBuilder.CreateIndex(
                name: "IX_CalendarFreeTexts_CreatedByUserId",
                table: "CalendarFreeTexts",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_CalendarFreeTexts_DeskCompanyId",
                table: "CalendarFreeTexts",
                column: "DeskCompanyId");

            migrationBuilder.CreateIndex(
                name: "IX_CalendarFreeTexts_JobTypeId",
                table: "CalendarFreeTexts",
                column: "JobTypeId");

            migrationBuilder.CreateIndex(
                name: "IX_CalendarFreeTexts_MoleculeId",
                table: "CalendarFreeTexts",
                column: "MoleculeId");

            migrationBuilder.CreateIndex(
                name: "IX_CalendarFreeTexts_ScopeKey_AnchorKind_Date_TargetId",
                table: "CalendarFreeTexts",
                columns: new[] { "ScopeKey", "AnchorKind", "Date", "TargetId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CalendarFreeTexts_ShiftTypeId",
                table: "CalendarFreeTexts",
                column: "ShiftTypeId");

            migrationBuilder.CreateIndex(
                name: "IX_CalendarFreeTexts_SubjectUserId",
                table: "CalendarFreeTexts",
                column: "SubjectUserId");

            migrationBuilder.CreateIndex(
                name: "IX_CalendarFreeTexts_TabId",
                table: "CalendarFreeTexts",
                column: "TabId");

            migrationBuilder.CreateIndex(
                name: "IX_CalendarFreeTexts_UpdatedByUserId",
                table: "CalendarFreeTexts",
                column: "UpdatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_DraftAnnotationChanges_CellNoteId",
                table: "DraftAnnotationChanges",
                column: "CellNoteId");

            migrationBuilder.CreateIndex(
                name: "IX_DraftAnnotationChanges_DraftSessionId",
                table: "DraftAnnotationChanges",
                column: "DraftSessionId");

            migrationBuilder.CreateIndex(
                name: "IX_DraftAnnotationChanges_ShiftTypeId",
                table: "DraftAnnotationChanges",
                column: "ShiftTypeId");

            migrationBuilder.CreateIndex(
                name: "IX_DraftAnnotationChanges_SubjectUserId",
                table: "DraftAnnotationChanges",
                column: "SubjectUserId");

            migrationBuilder.CreateIndex(
                name: "IX_DraftAnnotationChanges_TabId",
                table: "DraftAnnotationChanges",
                column: "TabId");

            migrationBuilder.CreateIndex(
                name: "UX_DraftAnnotationChanges_FreeText_Anchor",
                table: "DraftAnnotationChanges",
                columns: new[] { "DraftSessionId", "ScopeKey", "AnchorKind", "Date", "TargetId" },
                unique: true,
                filter: "\"Op\" = 1");

            migrationBuilder.CreateIndex(
                name: "UX_DraftAnnotationChanges_Note_Target",
                table: "DraftAnnotationChanges",
                columns: new[] { "DraftSessionId", "CellNoteId" },
                unique: true,
                filter: "\"Op\" IN (3, 4)");

            migrationBuilder.CreateIndex(
                name: "IX_UserCalendarModePreferences_UserId_CalendarKey",
                table: "UserCalendarModePreferences",
                columns: new[] { "UserId", "CalendarKey" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CalendarCellNoteRevisions");

            migrationBuilder.DropTable(
                name: "CalendarFreeTextRevisions");

            migrationBuilder.DropTable(
                name: "DraftAnnotationChanges");

            migrationBuilder.DropTable(
                name: "UserCalendarModePreferences");

            migrationBuilder.DropTable(
                name: "CalendarFreeTexts");

            migrationBuilder.DropTable(
                name: "CalendarCellNotes");
        }
    }
}
