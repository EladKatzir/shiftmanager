using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// P0-06c: a TEST-ONLY counter of the SQL a context sends to the annotation tables. It is how the budget line of 05 §14 —
/// "annotation queries per grid render = 2" — is measured: the browser harness (<c>tests/e2e/notes-excel</c>) cannot see
/// the database commands of a request, and the application carries no counter of its own (nothing is added to production,
/// no endpoint, no flag), so the number is asserted here, on the real SQLite engine, by attaching this interceptor to the
/// context that runs the code under test:
/// <code>
/// var counter = new AnnotationQueryCounter();
/// var options = new DbContextOptionsBuilder&lt;AppDbContext&gt;().UseSqlite(connection).AddInterceptors(counter).Options;
/// // ... run the read ...
/// counter.AnnotationContentCommands.Should().HaveCount(2);
/// </code>
///
/// <para><b>What counts.</b> <see cref="AnnotationContentCommands"/> are the commands that name a table that holds annotation
/// content: <c>CalendarFreeTexts</c>, <c>CalendarCellNotes</c> and their two revision tables. A grid render reads only the
/// first two (the range read of <c>ICalendarAnnotationService.GetRangeAsync</c>: one query per table, whatever the number of
/// anchors, dates, tabs or rows); a revision query in a render would be a regression, so the revision tables are counted
/// too. Draft staging (<c>DraftAnnotationChanges</c>) and the mode preference (<c>UserCalendarModePreferences</c>) are
/// separate reads with their own budgets and are not content queries: see <see cref="Commands"/> for everything the
/// context sent.</para>
///
/// <para>Every command kind is recorded (reader, scalar, non-query, sync and async), so a write that sneaks into a render
/// is seen as well. Table names are matched as quoted identifiers (<c>"CalendarFreeTexts"</c>), which is how EF Core writes
/// them, so <c>CalendarFreeTexts</c> never matches <c>CalendarFreeTextRevisions</c>.</para>
///
/// <para>The first page-level test that renders a calendar grid with the switch on (SH-01 onwards) reuses this class on the
/// request's context instead of writing another counter.</para>
/// </summary>
public sealed class AnnotationQueryCounter : DbCommandInterceptor
{
    /// <summary>The tables whose commands <see cref="AnnotationContentCommands"/> counts.</summary>
    public static readonly IReadOnlyList<string> ContentTables = new[]
    {
        "CalendarFreeTexts", "CalendarFreeTextRevisions", "CalendarCellNotes", "CalendarCellNoteRevisions"
    };

    private readonly List<string> _commands = new();

    /// <summary>The text of every command the intercepted context sent, in order.</summary>
    public IReadOnlyList<string> Commands => _commands;

    /// <summary>The commands that name an annotation content table (see <see cref="ContentTables"/>).</summary>
    public IReadOnlyList<string> AnnotationContentCommands =>
        _commands.Where(sql => ContentTables.Any(t => Names(sql, t))).ToList();

    /// <summary>The commands that name <paramref name="table"/> (a quoted identifier match).</summary>
    public int CountFor(string table) => _commands.Count(sql => Names(sql, table));

    public void Reset() => _commands.Clear();

    private static bool Names(string sql, string table) => sql.Contains('"' + table + '"', StringComparison.Ordinal);

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData,
        InterceptionResult<DbDataReader> result)
    {
        _commands.Add(command.CommandText);
        return result;
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
        CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        _commands.Add(command.CommandText);
        return ValueTask.FromResult(result);
    }

    public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData,
        InterceptionResult<object> result)
    {
        _commands.Add(command.CommandText);
        return result;
    }

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command,
        CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
    {
        _commands.Add(command.CommandText);
        return ValueTask.FromResult(result);
    }

    public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData,
        InterceptionResult<int> result)
    {
        _commands.Add(command.CommandText);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
        CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        _commands.Add(command.CommandText);
        return ValueTask.FromResult(result);
    }
}
