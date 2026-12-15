using System.Buffers;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ShiftManager.Data;

namespace ShiftManager.Services.Housekeeping;

/// <summary>
/// PT-27 (R170/R171, PD-9): see <see cref="IMonthlyArchiver"/>.
///
/// For one (table, month): the eligible rows are exported, ordered by id, to a scratch <c>rows-&lt;hex&gt;.tmp</c>; the zips already in the
/// month's folder are verified and compared with that export row by row; rows that no verified zip holds go into a new zip (written to a
/// scratch name, renamed, reopened and verified); only then (Apply) exactly the exported ids are deleted, 1,000 per transaction.
/// <list type="bullet">
/// <item>A zip that holds only rows that are still in the database (a dry run, or a run that died before the delete) is stale-safe: it is
/// reused when it covers every row, rewritten in place when rows were added since.</item>
/// <item>A zip that holds a row the database no longer has is the only copy of that row: it is never rewritten; late rows of that month
/// go into a supplement <c>yyyy-MM-N.zip</c>.</item>
/// <item>A zip that does not verify is set aside as <c>*.bad-&lt;utc&gt;</c>, never used, never deleted.</item>
/// </list>
/// It reads and writes with plain SQL on the application's connection (a system job: no tenant), so no query filter is involved.
/// </summary>
public sealed class MonthlyArchiver : IMonthlyArchiver
{
    private const string RowsEntry = "rows.jsonl";
    private const string ManifestEntry = "manifest.json";
    private const int DeleteBatchSize = 1000;
    private const string IdPrefix = "{\"Id\":";
    private const string IsoFormat = "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'";
    private const string DbFormat = "yyyy-MM-dd HH:mm:ss.FFFFFFF";

    private static readonly Regex ArchiveFileName = new(@"^(?<month>\d{4}-\d{2})(?:-(?<seq>\d{1,3}))?\.zip$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));
    private static readonly Regex ScratchPattern = new(@"^(?:rows-[0-9a-f]{16}\.tmp|\d{4}-\d{2}(?:-\d{1,3})?\.zip\.[0-9a-f]{16}\.tmp)$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));
    private static readonly string AppVersion = typeof(MonthlyArchiver).Assembly.GetName().Version?.ToString() ?? "0";
    private static readonly ReadOnlyMemory<byte> NewLine = new[] { (byte)'\n' };

    private static readonly JsonSerializerOptions ManifestJson = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly IServiceScopeFactory _scopes;
    private readonly HousekeepingSettings _settings;
    private readonly ILogger<MonthlyArchiver> _logger;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public MonthlyArchiver(IServiceScopeFactory scopes, HousekeepingSettings settings, ILogger<MonthlyArchiver> logger, TimeProvider? time = null)
    {
        _scopes = scopes;
        _settings = settings;
        _logger = logger;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Test seam: runs after the rows were exported, before anything is decided (a row inserted here is not part of the run).</summary>
    internal Func<Task>? AfterExportForTests { get; set; }

    /// <summary>Test seam: runs with the path of a freshly written zip, before it is verified (tamper with it here).</summary>
    internal Action<string>? AfterZipWrittenForTests { get; set; }

    /// <summary>How many times a zip is opened before it counts as unreadable (a scanner or a backup job may hold it for a moment).</summary>
    private const int ReadAttempts = 3;

    private const string UnreadableReason = "A zip of this month could not be read (it is in use or access is denied); nothing was written or deleted and the zip was left as it is. The next run tries again.";

    /// <summary>Test seam: how long to wait before reading a zip again after it could not be opened.</summary>
    internal TimeSpan ReadRetryDelay { get; set; } = TimeSpan.FromSeconds(2);

    private DateTime NowUtc => _time.GetUtcNow().UtcDateTime;

    private sealed record ArchiveManifest(string Table, string Month, int Part, int RowCount, long MinId, long MaxId, string Sha256, string CreatedUtc, string AppVersion);

    private sealed record ZipContent(string Path, int Part, int Rows, long MinId, long MaxId, string Sha256);

    /// <summary>A zip that could not be OPENED (an I/O or access error), as opposed to one that opened and is wrong.</summary>
    private sealed class ZipUnreadableException : Exception
    {
        public ZipUnreadableException(Exception inner) : base("The zip could not be read.", inner) { }
    }

    private sealed record ExportResult(string Path, int Rows, long MinId, long MaxId, string Sha256);

    // ---- archiving -------------------------------------------------------------------------------------------------------------

    public async Task<ArchiveMonthResult> ArchiveMonthAsync(HousekeepingTable table, int year, int month, HousekeepingMode mode, CancellationToken ct = default)
    {
        var monthId = string.Create(CultureInfo.InvariantCulture, $"{year:D4}-{month:D2}");
        if (mode == HousekeepingMode.Off)
            return new ArchiveMonthResult(table, monthId, 0, null, false, 0, null);

        if (!Enum.IsDefined(table))
            return Refused(table, monthId, "The table is not an archived one.");
        var spec = HousekeepingTables.Get(table);
        if (year is < 2000 or > 2999 || month is < 1 or > 12)
            return Refused(table, monthId, "The month is not a valid one.");

        var monthStart = new DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Utc);
        if (monthStart >= EligibleMonthsBefore(spec, NowUtc, _settings.Current))
            return Refused(table, monthId, spec.Kind == HousekeepingTableKind.Revisions
                ? "A month stays in the database until all of it lies before the revision retention line."
                : "The current and the previous month stay in the database.");

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await ArchiveCoreAsync(spec, monthId, monthStart, mode, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // The exception (with the path an I/O error names) goes to the server log; the result, which ends up in an audit row a desk's
            // admins can read, only says that it failed.
            HousekeepingLog.ArchiveFailed(_logger, ex, table.ToString(), monthId);
            return new ArchiveMonthResult(table, monthId, 0, null, false, 0, "The month could not be archived; the server log has the reason.");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// The first month that may NOT be archived yet: a log table keeps the current and the previous month; revisions keep every month that
    /// still holds a day within the retention (a month is zipped once, whole, so it waits until it lies wholly before the line).
    /// </summary>
    private static DateTime EligibleMonthsBefore(HousekeepingTableSpec spec, DateTime nowUtc, HousekeepingOptions options)
    {
        if (spec.Kind == HousekeepingTableKind.Revisions)
        {
            var line = nowUtc.AddDays(-options.RevisionRetentionDays);
            return new DateTime(line.Year, line.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        }

        return new DateTime(nowUtc.Year, nowUtc.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(-1);
    }

    /// <summary>The named parameters the table's <see cref="HousekeepingTableSpec.ExtraWhere"/> uses (none for a log table).</summary>
    private static (string Name, object Value)[] RuleParameters(HousekeepingTableSpec spec, DateTime nowUtc, HousekeepingOptions options) =>
        spec.Kind == HousekeepingTableKind.Revisions
            ? new (string, object)[] { ("@revCutoff", DbTime(nowUtc.AddDays(-options.RevisionRetentionDays))), ("@revKeep", options.RevisionsKept) }
            : Array.Empty<(string, object)>();

    private ArchiveMonthResult Refused(HousekeepingTable table, string monthId, string reason)
    {
        HousekeepingLog.ArchiveRefused(_logger, table.ToString(), monthId, reason);
        return new ArchiveMonthResult(table, monthId, 0, null, false, 0, reason);
    }

    private async Task<ArchiveMonthResult> ArchiveCoreAsync(HousekeepingTableSpec spec, string monthId, DateTime monthStart, HousekeepingMode mode, CancellationToken ct)
    {
        var options = _settings.Current;
        var folder = Path.Combine(options.ArchiveDirectory, spec.FolderName);
        Directory.CreateDirectory(folder);
        SweepScratchFiles(folder);

        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var dateColumns = db.Model.GetEntityTypes()
            .Where(t => t.GetTableName() == spec.SqlTable)
            .SelectMany(t => t.GetProperties())
            .Where(p => p.ClrType == typeof(DateTime) || p.ClrType == typeof(DateTime?))
            .Select(p => p.GetColumnName())
            .ToHashSet(StringComparer.Ordinal);

        var conn = db.Database.GetDbConnection();
        var openedHere = conn.State != ConnectionState.Open;
        if (openedHere)
            await conn.OpenAsync(ct).ConfigureAwait(false);

        var exportPath = Path.Combine(folder, "rows-" + RandomHex() + ".tmp");
        try
        {
            var export = await ExportAsync(conn, spec, dateColumns, monthStart, monthStart.AddMonths(1), RuleParameters(spec, NowUtc, options), exportPath, ct).ConfigureAwait(false);
            if (export.Rows == 0)
                return new ArchiveMonthResult(spec.Table, monthId, 0, null, false, 0, null);

            if (AfterExportForTests is { } afterExport)
                await afterExport().ConfigureAwait(false);

            // The zips this month already has: verified ones count, the rest are set aside.
            var zips = new List<ZipContent>();
            foreach (var (part, path) in ListMonthZips(folder, monthId))
            {
                ZipContent? content;
                try
                {
                    content = await ReadZipWithRetryAsync(path, spec, monthId, ct).ConfigureAwait(false);
                }
                catch (ZipUnreadableException ex)
                {
                    // Not the same as a corrupt zip: it may be the only copy of rows already deleted from the database, so it is neither
                    // set aside nor replaced. The month waits for the next run.
                    HousekeepingLog.ArchiveZipUnreadable(_logger, ex.InnerException ?? ex, spec.FolderName, monthId, Path.GetFileName(path));
                    return new ArchiveMonthResult(spec.Table, monthId, export.Rows, null, false, 0, UnreadableReason);
                }

                if (content is null)
                    SetAside(path);
                else
                    zips.Add(content with { Part = part });
            }

            // Which exported rows does a verified zip hold already (same id, same bytes)?
            var covered = new HashSet<long>();
            var lastZipOnly = 0;
            foreach (var zip in zips)
            {
                var (rowsCovered, zipOnly) = await CompareAsync(export.Path, zip.Path, ct).ConfigureAwait(false);
                covered.UnionWith(rowsCovered);
                lastZipOnly = zipOnly;
            }

            string zipPath;
            if (export.Rows == covered.Count && zips.Count > 0)
            {
                zipPath = zips[^1].Path;
                HousekeepingLog.ArchiveReused(_logger, spec.FolderName, monthId, Path.GetFileName(zipPath));
            }
            else
            {
                // A last zip that holds only rows that are still here is stale: it is replaced by one zip of everything the earlier zips do
                // not hold. Otherwise (a first zip, or a last zip whose rows are partly gone) the uncovered rows go into a new zip.
                var replaceLast = zips.Count > 0 && lastZipOnly == 0;
                var exclude = covered;
                if (replaceLast)
                {
                    exclude = new HashSet<long>();
                    for (var i = 0; i < zips.Count - 1; i++)
                    {
                        var (rowsCovered, _) = await CompareAsync(export.Path, zips[i].Path, ct).ConfigureAwait(false);
                        exclude.UnionWith(rowsCovered);
                    }
                }

                var part = zips.Count == 0 ? 1 : replaceLast ? zips[^1].Part : zips.Max(z => z.Part) + 1;
                zipPath = Path.Combine(folder, part == 1 ? monthId + ".zip" : string.Create(CultureInfo.InvariantCulture, $"{monthId}-{part}.zip"));

                var written = await WriteZipAsync(export.Path, exclude, spec, monthId, part, zipPath, replaceLast, ct).ConfigureAwait(false);
                AfterZipWrittenForTests?.Invoke(zipPath);

                ZipContent? verified;
                try
                {
                    verified = await ReadZipWithRetryAsync(zipPath, spec, monthId, ct).ConfigureAwait(false);
                }
                catch (ZipUnreadableException ex)
                {
                    HousekeepingLog.ArchiveZipUnreadable(_logger, ex.InnerException ?? ex, spec.FolderName, monthId, Path.GetFileName(zipPath));
                    return new ArchiveMonthResult(spec.Table, monthId, export.Rows, null, false, 0, UnreadableReason);
                }

                if (verified is null || verified.Rows != written.Rows || verified.MinId != written.MinId || verified.MaxId != written.MaxId || verified.Sha256 != written.Sha256)
                {
                    const string reason = "The zip did not match the rows it was written from.";
                    HousekeepingLog.ArchiveVerificationFailed(_logger, spec.FolderName, monthId, Path.GetFileName(zipPath), reason);
                    if (File.Exists(zipPath))
                        SetAside(zipPath);
                    return new ArchiveMonthResult(spec.Table, monthId, export.Rows, null, false, 0, reason);
                }

                HousekeepingLog.ArchiveWritten(_logger, spec.FolderName, monthId, written.Rows, Path.GetFileName(zipPath), new FileInfo(zipPath).Length / 1024.0);
            }

            if (mode != HousekeepingMode.Apply)
            {
                HousekeepingLog.DryRunArchive(_logger, spec.FolderName, monthId, export.Rows, Path.GetFileName(zipPath));
                return new ArchiveMonthResult(spec.Table, monthId, export.Rows, zipPath, true, 0, null);
            }

            // Every exported row is now held by a verified zip: delete exactly those ids.
            var deleted = 0;
            try
            {
                deleted = await DeleteExportedAsync(conn, spec, export.Path, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is DbException or InvalidOperationException)
            {
                HousekeepingLog.ArchiveFailed(_logger, ex, spec.FolderName, monthId);
                return new ArchiveMonthResult(spec.Table, monthId, export.Rows, zipPath, true, deleted, "The delete did not finish; the next run completes it from the same zip.");
            }

            HousekeepingLog.RowsDeleted(_logger, deleted, spec.FolderName, monthId);
            return new ArchiveMonthResult(spec.Table, monthId, export.Rows, zipPath, true, deleted, null);
        }
        finally
        {
            TryDelete(exportPath);
            if (openedHere)
                await conn.CloseAsync().ConfigureAwait(false);
        }
    }

    // ---- reading the database --------------------------------------------------------------------------------------------------

    private static DbCommand Command(DbConnection conn, string sql, params (string Name, object Value)[] parameters)
    {
        var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            var p = cmd.CreateParameter();
            p.ParameterName = name;
            p.Value = value;
            cmd.Parameters.Add(p);
        }

        return cmd;
    }

    private static string DbTime(DateTime utc) => utc.ToString(DbFormat, CultureInfo.InvariantCulture);

    private static bool TryParseUtc(string text, out DateTime utc) =>
        DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out utc);

    /// <summary>Exports the eligible rows of the month to a scratch file, one JSON object per line, ordered by id.</summary>
    private static async Task<ExportResult> ExportAsync(
        DbConnection conn, HousekeepingTableSpec spec, HashSet<string> dateColumns, DateTime from, DateTime to, (string Name, object Value)[] ruleParameters, string path, CancellationToken ct)
    {
        var sql = $"SELECT r.* FROM \"{spec.SqlTable}\" r WHERE r.\"{spec.TimestampColumn}\" >= @from AND r.\"{spec.TimestampColumn}\" < @to"
                  + (spec.ExtraWhere is null ? "" : " AND " + spec.ExtraWhere)
                  + " ORDER BY r.\"Id\"";
        await using var cmd = Command(conn, sql, new (string, object)[] { ("@from", DbTime(from)), ("@to", DbTime(to)) }.Concat(ruleParameters).ToArray());
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var idOrdinal = reader.GetOrdinal("Id");

        await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new ArrayBufferWriter<byte>(4096);
        using var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        var rows = 0;
        long minId = long.MaxValue, maxId = long.MinValue;

        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            buffer.Clear();
            json.Reset(buffer);
            var id = reader.GetInt64(idOrdinal);
            json.WriteStartObject();
            json.WriteNumber("Id", id);
            for (var i = 0; i < reader.FieldCount; i++)
            {
                if (i != idOrdinal)
                    WriteColumn(json, reader, i, dateColumns.Contains(reader.GetName(i)));
            }

            json.WriteEndObject();
            json.Flush();

            await file.WriteAsync(buffer.WrittenMemory, ct).ConfigureAwait(false);
            await file.WriteAsync(NewLine, ct).ConfigureAwait(false);
            hash.AppendData(buffer.WrittenSpan);
            hash.AppendData(NewLine.Span);
            rows++;
            minId = Math.Min(minId, id);
            maxId = Math.Max(maxId, id);
        }

        await file.FlushAsync(ct).ConfigureAwait(false);
        return new ExportResult(path, rows, rows == 0 ? 0 : minId, rows == 0 ? 0 : maxId, Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant());
    }

    private static void WriteColumn(Utf8JsonWriter json, DbDataReader reader, int ordinal, bool isDate)
    {
        var name = reader.GetName(ordinal);
        if (reader.IsDBNull(ordinal))
        {
            json.WriteNull(name);
            return;
        }

        var value = reader.GetValue(ordinal);
        switch (value)
        {
            case long l:
                json.WriteNumber(name, l);
                break;
            case int i:
                json.WriteNumber(name, i);
                break;
            case double d:
                json.WriteNumber(name, d);
                break;
            case byte[] bytes:
                json.WriteString(name, Convert.ToBase64String(bytes));
                break;
            case string s when isDate && TryParseUtc(s, out var dt):
                json.WriteString(name, dt.ToString(IsoFormat, CultureInfo.InvariantCulture));
                break;
            case string s:
                json.WriteString(name, s);
                break;
            default:
                json.WriteString(name, Convert.ToString(value, CultureInfo.InvariantCulture));
                break;
        }
    }

    /// <summary>Deletes exactly the ids in the export file, <see cref="DeleteBatchSize"/> per transaction.</summary>
    private static async Task<int> DeleteExportedAsync(DbConnection conn, HousekeepingTableSpec spec, string exportPath, CancellationToken ct)
    {
        var deleted = 0;
        var batch = new List<long>(DeleteBatchSize);
        using var reader = new StreamReader(exportPath, new UTF8Encoding(false));
        string? line;
        while ((line = await reader.ReadLineAsync(ct).ConfigureAwait(false)) is not null)
        {
            batch.Add(ParseId(line));
            if (batch.Count == DeleteBatchSize)
            {
                deleted += await DeleteBatchAsync(conn, spec, batch, ct).ConfigureAwait(false);
                batch.Clear();
            }
        }

        if (batch.Count > 0)
            deleted += await DeleteBatchAsync(conn, spec, batch, ct).ConfigureAwait(false);
        return deleted;
    }

    private static async Task<int> DeleteBatchAsync(DbConnection conn, HousekeepingTableSpec spec, List<long> ids, CancellationToken ct)
    {
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        var names = string.Join(",", ids.Select((_, i) => "@p" + i.ToString(CultureInfo.InvariantCulture)));
        await using var cmd = Command(conn, $"DELETE FROM \"{spec.SqlTable}\" WHERE \"Id\" IN ({names})",
            ids.Select((id, i) => ("@p" + i.ToString(CultureInfo.InvariantCulture), (object)id)).ToArray());
        cmd.Transaction = tx;
        var n = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return n;
    }

    // ---- the zips ----------------------------------------------------------------------------------------------------------------

    private static long ParseId(string line)
    {
        // Every line starts with {"Id":<digits>: the writer puts the id first.
        if (!line.StartsWith(IdPrefix, StringComparison.Ordinal))
            throw new InvalidDataException("A row line does not start with its id.");
        var end = IdPrefix.Length;
        while (end < line.Length && char.IsAsciiDigit(line[end]))
            end++;
        return long.Parse(line.AsSpan(IdPrefix.Length, end - IdPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture);
    }

    /// <summary>The zip files of one month in order: <c>yyyy-MM.zip</c> is part 1, <c>yyyy-MM-N.zip</c> part N.</summary>
    private static List<(int Part, string Path)> ListMonthZips(string folder, string monthId)
    {
        var list = new List<(int Part, string Path)>();
        foreach (var path in Directory.EnumerateFiles(folder, monthId + "*.zip"))
        {
            var m = ArchiveFileName.Match(System.IO.Path.GetFileName(path));
            if (m.Success && m.Groups["month"].Value == monthId)
                list.Add((m.Groups["seq"].Success ? int.Parse(m.Groups["seq"].Value, CultureInfo.InvariantCulture) : 1, path));
        }

        return list.OrderBy(z => z.Part).ToList();
    }

    /// <summary><see cref="ReadZip"/>, opened again a few times when the file could not be opened at all (<see cref="ZipUnreadableException"/>).</summary>
    private async Task<ZipContent?> ReadZipWithRetryAsync(string path, HousekeepingTableSpec spec, string monthId, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return ReadZip(path, spec, monthId);
            }
            catch (ZipUnreadableException) when (attempt < ReadAttempts)
            {
                await Task.Delay(ReadRetryDelay, ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Opens a zip, checks it holds exactly <c>rows.jsonl</c> and <c>manifest.json</c> and that the manifest's count, id range and
    /// SHA-256 are what the rows file really has. <c>null</c> for a zip that opens and does not pass; <see cref="ZipUnreadableException"/>
    /// for one that cannot be opened (an I/O or access error), which says nothing about its content.</summary>
    private static ZipContent? ReadZip(string path, HousekeepingTableSpec spec, string monthId)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            if (zip.Entries.Count != 2)
                return null;
            var rowsEntry = zip.GetEntry(RowsEntry);
            var manifestEntry = zip.GetEntry(ManifestEntry);
            if (rowsEntry is null || manifestEntry is null)
                return null;

            ArchiveManifest? manifest;
            using (var ms = manifestEntry.Open())
                manifest = JsonSerializer.Deserialize<ArchiveManifest>(ms, ManifestJson);
            if (manifest is null || manifest.Table != spec.FolderName || manifest.Month != monthId)
                return null;

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var rows = 0;
            long minId = long.MaxValue, maxId = long.MinValue;
            using (var reader = new StreamReader(rowsEntry.Open(), new UTF8Encoding(false)))
            {
                string? line;
                while ((line = reader.ReadLine()) is not null)
                {
                    var id = ParseId(line);
                    hash.AppendData(Encoding.UTF8.GetBytes(line));
                    hash.AppendData(NewLine.Span);
                    rows++;
                    minId = Math.Min(minId, id);
                    maxId = Math.Max(maxId, id);
                }
            }

            var sha = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            if (rows == 0 || manifest.RowCount != rows || manifest.MinId != minId || manifest.MaxId != maxId
                || !string.Equals(manifest.Sha256, sha, StringComparison.OrdinalIgnoreCase))
                return null;

            return new ZipContent(path, manifest.Part, rows, minId, maxId, sha);
        }
        catch (Exception ex) when (ex is EndOfStreamException or InvalidDataException or JsonException or FormatException or OverflowException)
        {
            return null;   // it opened (or was cut short) and is wrong
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ZipUnreadableException(ex);
        }
    }

    /// <summary>Merge-joins (both are ordered by id) the export with a zip's rows: which exported rows the zip holds byte for byte, and how
    /// many of the zip's rows are not in the export (gone from the database, or changed).</summary>
    private static async Task<(HashSet<long> Covered, int ZipOnly)> CompareAsync(string exportPath, string zipPath, CancellationToken ct)
    {
        var covered = new HashSet<long>();
        var zipOnly = 0;
        using var zip = ZipFile.OpenRead(zipPath);
        using var zipReader = new StreamReader(zip.GetEntry(RowsEntry)!.Open(), new UTF8Encoding(false));
        using var dbReader = new StreamReader(exportPath, new UTF8Encoding(false));

        var dbLine = await dbReader.ReadLineAsync(ct).ConfigureAwait(false);
        var zipLine = await zipReader.ReadLineAsync(ct).ConfigureAwait(false);
        while (dbLine is not null || zipLine is not null)
        {
            if (dbLine is null)
            {
                zipOnly++;
                zipLine = await zipReader.ReadLineAsync(ct).ConfigureAwait(false);
            }
            else if (zipLine is null)
            {
                dbLine = await dbReader.ReadLineAsync(ct).ConfigureAwait(false);
            }
            else
            {
                var dbId = ParseId(dbLine);
                var zipId = ParseId(zipLine);
                if (dbId == zipId)
                {
                    if (string.Equals(dbLine, zipLine, StringComparison.Ordinal))
                        covered.Add(dbId);
                    else
                        zipOnly++;
                    dbLine = await dbReader.ReadLineAsync(ct).ConfigureAwait(false);
                    zipLine = await zipReader.ReadLineAsync(ct).ConfigureAwait(false);
                }
                else if (dbId < zipId)
                {
                    dbLine = await dbReader.ReadLineAsync(ct).ConfigureAwait(false);
                }
                else
                {
                    zipOnly++;
                    zipLine = await zipReader.ReadLineAsync(ct).ConfigureAwait(false);
                }
            }
        }

        return (covered, zipOnly);
    }

    /// <summary>Writes the export (minus <paramref name="exclude"/>) into a zip: to a scratch name, flushed to disk, then renamed to
    /// <paramref name="targetPath"/> (overwriting only a stale zip of rows that are all still in the database).</summary>
    private async Task<ExportResult> WriteZipAsync(
        string exportPath, HashSet<long> exclude, HousekeepingTableSpec spec, string monthId, int part, string targetPath, bool replace, CancellationToken ct)
    {
        var scratch = targetPath + "." + RandomHex() + ".tmp";
        var rows = 0;
        long minId = long.MaxValue, maxId = long.MinValue;
        var sha = string.Empty;
        try
        {
            await using (var file = new FileStream(scratch, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                using (var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
                {
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    var rowsEntry = zip.CreateEntry(RowsEntry, CompressionLevel.Optimal);
                    await using (var rowsStream = rowsEntry.Open())
                    using (var reader = new StreamReader(exportPath, new UTF8Encoding(false)))
                    {
                        string? line;
                        while ((line = await reader.ReadLineAsync(ct).ConfigureAwait(false)) is not null)
                        {
                            var id = ParseId(line);
                            if (exclude.Contains(id))
                                continue;
                            var bytes = Encoding.UTF8.GetBytes(line);
                            await rowsStream.WriteAsync(bytes, ct).ConfigureAwait(false);
                            await rowsStream.WriteAsync(NewLine, ct).ConfigureAwait(false);
                            hash.AppendData(bytes);
                            hash.AppendData(NewLine.Span);
                            rows++;
                            minId = Math.Min(minId, id);
                            maxId = Math.Max(maxId, id);
                        }
                    }

                    sha = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
                    var manifest = new ArchiveManifest(spec.FolderName, monthId, part, rows, rows == 0 ? 0 : minId, rows == 0 ? 0 : maxId, sha,
                        NowUtc.ToString(IsoFormat, CultureInfo.InvariantCulture), AppVersion);
                    var manifestEntry = zip.CreateEntry(ManifestEntry, CompressionLevel.Optimal);
                    await using var manifestStream = manifestEntry.Open();
                    await JsonSerializer.SerializeAsync(manifestStream, manifest, ManifestJson, ct).ConfigureAwait(false);
                }

                await file.FlushAsync(ct).ConfigureAwait(false);
                file.Flush(flushToDisk: true);
            }

            File.Move(scratch, targetPath, overwrite: replace);
        }
        catch
        {
            TryDelete(scratch);
            throw;
        }

        return new ExportResult(targetPath, rows, rows == 0 ? 0 : minId, rows == 0 ? 0 : maxId, sha);
    }

    private void SetAside(string path)
    {
        var directory = Path.GetDirectoryName(path)!;
        var newName = Path.GetFileName(path) + ".bad-" + NowUtc.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        var newPath = Path.Combine(directory, newName);
        for (var n = 2; File.Exists(newPath); n++)
            newPath = Path.Combine(directory, newName + "-" + n.ToString(CultureInfo.InvariantCulture));
        File.Move(path, newPath);
        HousekeepingLog.ArchiveSetAside(_logger, Path.GetFileName(path), Path.GetFileName(newPath));
    }

    /// <summary>Deletes the scratch files of an earlier crashed run (exact generated names, older than a day); anything else in the folder is left alone.</summary>
    private void SweepScratchFiles(string folder)
    {
        try
        {
            foreach (var path in Directory.EnumerateFiles(folder))
            {
                if (ScratchPattern.IsMatch(Path.GetFileName(path)) && NowUtc - File.GetLastWriteTimeUtc(path) > TimeSpan.FromDays(1))
                    TryDelete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or RegexMatchTimeoutException)
        {
            // best effort: the next run looks again
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // a scratch file that is in use is swept by a later run
        }
    }

    private static string RandomHex() => Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();

    // ---- listing ----------------------------------------------------------------------------------------------------------------------

    public async Task<IReadOnlyList<string>> GetArchivableMonthsAsync(HousekeepingTable table, CancellationToken ct = default)
    {
        var spec = HousekeepingTables.Get(table);
        var now = NowUtc;
        var options = _settings.Current;
        var before = EligibleMonthsBefore(spec, now, options);

        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var conn = db.Database.GetDbConnection();
        var openedHere = conn.State != ConnectionState.Open;
        if (openedHere)
            await conn.OpenAsync(ct).ConfigureAwait(false);
        try
        {
            var sql = $"SELECT DISTINCT substr(r.\"{spec.TimestampColumn}\", 1, 7) FROM \"{spec.SqlTable}\" r WHERE r.\"{spec.TimestampColumn}\" < @before"
                      + (spec.ExtraWhere is null ? "" : " AND " + spec.ExtraWhere)
                      + " ORDER BY 1";
            await using var cmd = Command(conn, sql, new (string, object)[] { ("@before", DbTime(before)) }.Concat(RuleParameters(spec, now, options)).ToArray());
            await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            var months = new List<string>();
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
                months.Add(reader.GetString(0));
            return months;
        }
        finally
        {
            if (openedHere)
                await conn.CloseAsync().ConfigureAwait(false);
        }
    }

    public Task<IReadOnlyList<ArchiveInfo>> ListArchivesAsync(CancellationToken ct = default)
    {
        var root = _settings.Current.ArchiveDirectory;
        var list = new List<ArchiveInfo>();
        foreach (var spec in HousekeepingTables.All)
        {
            var folder = Path.Combine(root, spec.FolderName);
            if (!Directory.Exists(folder))
                continue;
            foreach (var path in Directory.EnumerateFiles(folder, "*.zip").OrderBy(p => p, StringComparer.Ordinal))
            {
                ct.ThrowIfCancellationRequested();
                var m = ArchiveFileName.Match(Path.GetFileName(path));
                if (!m.Success)
                    continue;
                try
                {
                    using var zip = ZipFile.OpenRead(path);
                    var entry = zip.GetEntry(ManifestEntry);
                    if (entry is null)
                        continue;
                    ArchiveManifest? manifest;
                    using (var ms = entry.Open())
                        manifest = JsonSerializer.Deserialize<ArchiveManifest>(ms, ManifestJson);
                    if (manifest is null)
                        continue;
                    _ = TryParseUtc(manifest.CreatedUtc ?? string.Empty, out var created);
                    list.Add(new ArchiveInfo(spec.Table, Path.GetFileNameWithoutExtension(path), m.Groups["month"].Value, manifest.RowCount, new FileInfo(path).Length, manifest.Sha256, created));
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
                {
                    // a zip that cannot be read is not listed
                }
            }
        }

        return Task.FromResult<IReadOnlyList<ArchiveInfo>>(list);
    }

    public async Task<IReadOnlyList<HousekeepingTableStats>> GetStatsAsync(CancellationToken ct = default)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var conn = db.Database.GetDbConnection();
        var openedHere = conn.State != ConnectionState.Open;
        if (openedHere)
            await conn.OpenAsync(ct).ConfigureAwait(false);
        try
        {
            var stats = new List<HousekeepingTableStats>();
            foreach (var spec in HousekeepingTables.All)
            {
                await using var cmd = Command(conn, $"SELECT COUNT(*), MIN(\"{spec.TimestampColumn}\") FROM \"{spec.SqlTable}\"");
                await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                await reader.ReadAsync(ct).ConfigureAwait(false);
                var count = reader.GetInt64(0);
                DateTime? oldest = null;
                if (!reader.IsDBNull(1) && TryParseUtc(reader.GetString(1), out var parsed))
                    oldest = parsed;
                stats.Add(new HousekeepingTableStats(spec.Table, count, oldest));
            }

            return stats;
        }
        finally
        {
            if (openedHere)
                await conn.CloseAsync().ConfigureAwait(false);
        }
    }

    public string? TryGetArchivePath(HousekeepingTable table, string archiveId)
    {
        if (!HousekeepingTables.IsArchiveId(archiveId) || !Enum.IsDefined(table))
            return null;
        var path = Path.Combine(_settings.Current.ArchiveDirectory, table.ToString(), archiveId + ".zip");
        return File.Exists(path) ? path : null;
    }

    public bool HasArchives(HousekeepingTable table)
    {
        var folder = Path.Combine(_settings.Current.ArchiveDirectory, table.ToString());
        return Directory.Exists(folder) && Directory.EnumerateFiles(folder, "*.zip").Any(p => ArchiveFileName.IsMatch(Path.GetFileName(p)));
    }
}
