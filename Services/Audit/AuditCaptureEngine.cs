using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Logging;
using ShiftManager.Models;

namespace ShiftManager.Services.Audit;

/// <summary>The person and the request an automatic audit row is written for.</summary>
public sealed record AuditActor(int? UserId, string Email, string DisplayName, string IpAddress, string UserAgent);

/// <summary>One saved change of an allow-listed entity, captured in SavingChanges and turned into an audit row in SavedChanges.</summary>
public sealed class CapturedChange
{
    public required AuditTypeRule Rule { get; init; }
    public required EntityState State { get; init; }

    /// <summary>The tracked entry, kept for an ADDED change only: its store-generated key is read after the save.</summary>
    public EntityEntry? Entry { get; init; }

    /// <summary>The key, for a Modified or Deleted change (null for a composite-key link row; set at row time for an Added one).</summary>
    public int? EntityId { get; init; }

    public IReadOnlyList<string> Changed { get; init; } = Array.Empty<string>();
    public Dictionary<string, object?>? Before { get; init; }
    public Dictionary<string, object?>? After { get; init; }

    /// <summary>The properties of an Added change whose value was a temporary one (a store-generated key): re-read after the save.</summary>
    public IReadOnlyList<string> GeneratedProperties { get; init; } = Array.Empty<string>();

    public int? SubjectUserId { get; init; }

    /// <summary>The desk the entity itself names (null: the tenant).</summary>
    public int? DeskId { get; init; }

    /// <summary>The raw name text for the description (cleaned and cut when the row is built).</summary>
    public string? Name { get; init; }

    public string Op => State.ToString();
}

/// <summary>What one SavingChanges found: the rows to write, or only the counts (inside a bulk scope, or past the per-save cap).</summary>
public sealed class CaptureResult
{
    public List<CapturedChange> Changes { get; } = new();

    /// <summary>Every change that would write a row, whether its values were built or not.</summary>
    public int Total { get; internal set; }

    /// <summary>Per catalog name, per operation: the number of changes.</summary>
    public Dictionary<string, Dictionary<string, int>> Counts { get; } = new(StringComparer.Ordinal);

    /// <summary>True when more than <see cref="AuditCaptureEngine.MaxRowsPerSave"/> changes were found: ONE bulk row is written instead.</summary>
    public bool Overflow => Total > AuditCaptureEngine.MaxRowsPerSave;

    /// <summary>False when the values were not built (a bulk scope counts only).</summary>
    public bool WithValues { get; internal set; }

    internal void Count(string catalogName, string op)
    {
        Total++;
        if (!Counts.TryGetValue(catalogName, out var ops))
            Counts[catalogName] = ops = new Dictionary<string, int>(StringComparer.Ordinal);
        ops[op] = ops.GetValueOrDefault(op) + 1;
    }

    /// <summary>The counts in the shape the Details writer takes.</summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>> CountsForDetails()
        => Counts.ToDictionary(kv => kv.Key, kv => (IReadOnlyDictionary<string, int>)kv.Value, StringComparer.Ordinal);
}

/// <summary>
/// PT-26 (B2): the pure part of the automatic audit capture: reads the pending changes of a change tracker into
/// <see cref="CapturedChange"/>s (<see cref="Capture"/>) and builds the audit rows from them (<see cref="ToRows"/>). No I/O, no
/// DbContext write: the interceptor owns the transaction and save mechanics, this class owns WHAT is recorded.
/// </summary>
public static class AuditCaptureEngine
{
    /// <summary>A single unscoped save that changes more allow-listed entities than this writes ONE <c>Auto:Bulk</c> row.</summary>
    public const int MaxRowsPerSave = 200;

    private const int MaxNameLength = 60;
    private const int MaxDescriptionLength = 500;

    private static readonly string[] PrivateLeaveProperties = { "Status" };

    private sealed record PropertyInfo(IProperty Property, AuditPropertyClass Class);

    private static readonly ConcurrentDictionary<IEntityType, PropertyInfo[]> Plans = new();

    /// <summary>
    /// Reads the pending changes. Call it after <c>DetectChanges</c> (the entries enumeration does that). With
    /// <paramref name="withValues"/> false only the counts are kept (a bulk scope; the cheap path for a mass save).
    /// </summary>
    public static CaptureResult Capture(ChangeTracker tracker, bool withValues = true, ILogger? logger = null)
    {
        var result = new CaptureResult { WithValues = withValues };
        foreach (var entry in tracker.Entries())
        {
            var state = entry.State;
            if (state is not (EntityState.Added or EntityState.Modified or EntityState.Deleted))
                continue;
            if (!AuditCaptureCatalog.TryGetRule(entry.Metadata.ClrType, out var rule))
                continue;

            var buildValues = withValues && result.Total < MaxRowsPerSave;
            var change = Read(entry, rule, state, buildValues, logger);
            if (change == null)
                continue;
            result.Count(rule.CatalogName, change.Op);
            if (buildValues)
                result.Changes.Add(change);
        }

        if (result.Overflow)
            result.Changes.Clear();
        return result;
    }

    private static PropertyInfo[] PlanOf(IEntityType entityType, string clrName, ILogger? logger)
        => Plans.GetOrAdd(entityType, et =>
        {
            var plan = new List<PropertyInfo>();
            foreach (var property in et.GetProperties().OrderBy(p => p.Name, StringComparer.Ordinal))
            {
                var cls = AuditCaptureCatalog.Classify(clrName, property.Name, property.IsConcurrencyToken, out var unlisted);
                if (unlisted && AuditCaptureCatalog.FirstTimeSeen(clrName + "." + property.Name))
                    logger?.LogWarning(
                        "Audit capture: {Type}.{Property} is not in AuditCaptureInventory.txt; it is treated as changed-only (its value is never recorded) until someone classifies it",
                        clrName, property.Name);
                plan.Add(new PropertyInfo(property, cls));
            }
            return plan.ToArray();
        });

    private static CapturedChange? Read(EntityEntry entry, AuditTypeRule rule, EntityState state, bool buildValues, ILogger? logger)
    {
        var plan = PlanOf(entry.Metadata, rule.ClrType.Name, logger);
        var isPrivateLeave = rule.ClrType == typeof(TimeOffRequest) && IsPrivateLeave(entry, state);

        var changed = new List<string>();
        Dictionary<string, object?>? before = buildValues && state != EntityState.Added ? new(StringComparer.Ordinal) : null;
        Dictionary<string, object?>? after = buildValues && state != EntityState.Deleted ? new(StringComparer.Ordinal) : null;
        List<string>? generated = null;

        // A Modified entry needs the property comparison even when only counting: it decides whether there is a row at all.
        if (state == EntityState.Modified || buildValues)
        {
            foreach (var info in plan)
            {
                if (info.Class == AuditPropertyClass.Ignored)
                    continue;
                var name = info.Property.Name;
                if (isPrivateLeave && Array.IndexOf(PrivateLeaveProperties, name) < 0)
                    continue;

                var property = entry.Property(name);
                switch (state)
                {
                    case EntityState.Modified:
                        var original = property.OriginalValue;
                        var current = property.CurrentValue;
                        if (info.Property.GetValueComparer().Equals(original, current))
                            continue;
                        changed.Add(name);
                        if (buildValues)
                        {
                            before![name] = Shape(info.Class, original, always: true);
                            after![name] = Shape(info.Class, current, always: true);
                        }
                        break;
                    case EntityState.Added:
                        after![name] = Shape(info.Class, property.CurrentValue, always: false);
                        if (property.IsTemporary)
                            (generated ??= new List<string>()).Add(name);
                        break;
                    default:
                        before![name] = Shape(info.Class, property.OriginalValue, always: false);
                        break;
                }
            }
        }

        if (state == EntityState.Modified && changed.Count == 0)
            return null;
        if (!buildValues)
            return new CapturedChange { Rule = rule, State = state };

        var read = state == EntityState.Deleted ? (Func<string, object?>)(n => entry.Property(n).OriginalValue) : n => entry.Property(n).CurrentValue;
        var keyProperty = rule.CompositeKey ? null : entry.Metadata.FindPrimaryKey()?.Properties.FirstOrDefault();
        int? entityId = state == EntityState.Added || keyProperty == null ? null : AsInt(entry.Property(keyProperty.Name).OriginalValue);

        return new CapturedChange
        {
            Rule = rule,
            State = state,
            Entry = state == EntityState.Added ? entry : null,
            EntityId = entityId,
            Changed = changed,
            Before = before,
            After = after,
            GeneratedProperties = (IReadOnlyList<string>?)generated ?? Array.Empty<string>(),
            SubjectUserId = SubjectOf(entry, rule, read),
            DeskId = DeskOf(entry, rule, state, read, entityId),
            Name = NameOf(entry, rule, read),
        };
    }

    private static object? Shape(AuditPropertyClass cls, object? value, bool always)
        => cls is AuditPropertyClass.Redacted or AuditPropertyClass.ChangedOnly
            ? (always || value != null ? AuditChangeDetails.ChangedValue : null)
            : value;

    private static bool IsPrivateLeave(EntityEntry entry, EntityState state)
    {
        var property = entry.Property(nameof(TimeOffRequest.Private));
        return state switch
        {
            EntityState.Deleted => property.OriginalValue is true,
            EntityState.Modified => property.OriginalValue is true || property.CurrentValue is true,
            _ => property.CurrentValue is true,
        };
    }

    private static object? PropertyValue(EntityEntry entry, string name, Func<string, object?> read)
        => entry.Metadata.FindProperty(name) == null ? null : read(name);

    private static int? AsInt(object? value) => value switch
    {
        int i => i,
        long l when l is >= int.MinValue and <= int.MaxValue => (int)l,
        _ => null,
    };

    private static int? Positive(object? value) => AsInt(value) is > 0 and var i ? i : null;

    private static int? DeskOf(EntityEntry entry, AuditTypeRule rule, EntityState state, Func<string, object?> read, int? entityId)
        => rule.Desk switch
        {
            AuditDeskSource.OwnCompanyId or AuditDeskSource.OptionalCompanyId => Positive(PropertyValue(entry, "CompanyId", read)),
            AuditDeskSource.OptionalDeskCompanyId => Positive(PropertyValue(entry, "DeskCompanyId", read)),
            // A deleted desk is no longer a valid foreign key for an audit row: it falls back to the tenant.
            AuditDeskSource.OwnId => state == EntityState.Deleted ? null : entityId,
            _ => null,
        };

    /// <summary>The person the change is about, from the rule's property (a user's own id is the entity key, not read here).</summary>
    private static int? SubjectOf(EntityEntry entry, AuditTypeRule rule, Func<string, object?> read)
        => rule.SubjectProperty is { } subject && subject != "Id" ? Positive(PropertyValue(entry, subject, read)) : null;

    private static string? NameOf(EntityEntry entry, AuditTypeRule rule, Func<string, object?> read)
    {
        foreach (var name in rule.NameProperties)
        {
            if (entry.Metadata.FindProperty(name) == null)
                continue;
            if (read(name) is string text && !string.IsNullOrWhiteSpace(text))
                return text;
        }
        return null;
    }

    // ----- rows ------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Builds the audit rows of a capture. <paramref name="tenantId"/> is asked at most once, and only when a row needs the tenant; a row that
    /// ends up with no desk is not returned (<paramref name="onDropped"/> gets its type and operation, never a value).
    /// Returns nothing for a counts-only capture.
    /// </summary>
    public static List<AuditLog> ToRows(CaptureResult capture, AuditActor actor, Func<int> tenantId, DateTime nowUtc, Action<string, string>? onDropped = null)
    {
        var rows = new List<AuditLog>();
        if (!capture.WithValues && !capture.Overflow)
            return rows;

        var tenant = new Lazy<int>(() => tenantId());

        if (capture.Overflow)
        {
            if (tenant.Value <= 0)
            {
                onDropped?.Invoke("Multiple", "Bulk");
                return rows;
            }
            var counts = capture.CountsForDetails();
            rows.Add(NewRow(actor, nowUtc, tenant.Value, "Auto:Bulk", "Multiple", null, null,
                BulkDescription(capture.Total, counts), AuditChangeDetails.BuildBulk(counts)));
            return rows;
        }

        foreach (var change in capture.Changes)
        {
            var entityId = change.State == EntityState.Added && !change.Rule.CompositeKey ? KeyAfterSave(change) : change.EntityId;
            foreach (var name in change.GeneratedProperties)
                change.After![name] = change.Entry!.Property(name).CurrentValue;

            // An ADDED entity's desk and subject are read again now: at snapshot time a foreign key that points at a principal added in the same
            // save (a new desk and its settings, a new user and his first assignment) was still a temporary, negative value.
            var added = change.State == EntityState.Added && change.Entry != null;
            var current = added ? (Func<string, object?>)(n => change.Entry!.Property(n).CurrentValue) : null;
            var desk = added ? DeskOf(change.Entry!, change.Rule, EntityState.Added, current!, entityId) : change.DeskId;
            var deskId = desk is > 0 ? desk.Value : tenant.Value;
            if (deskId <= 0)
            {
                onDropped?.Invoke(change.Rule.CatalogName, change.Op);
                continue;
            }

            int? subject = change.Rule.SubjectProperty == "Id" ? entityId : added ? SubjectOf(change.Entry!, change.Rule, current!) : change.SubjectUserId;
            var details = AuditChangeDetails.Build(change.Op,
                change.State == EntityState.Modified ? change.Changed.ToList() : null,
                change.Before, change.After);
            rows.Add(NewRow(actor, nowUtc, deskId, $"Auto:{change.Rule.CatalogName}:{change.Op}", change.Rule.CatalogName,
                entityId, subject, DescribeChange(change, entityId), details));
        }
        return rows;
    }

    private static int? KeyAfterSave(CapturedChange change)
    {
        var key = change.Entry?.Metadata.FindPrimaryKey()?.Properties.FirstOrDefault();
        return key == null ? null : AsInt(change.Entry!.Property(key.Name).CurrentValue);
    }

    private static AuditLog NewRow(AuditActor actor, DateTime nowUtc, int companyId, string action, string entityType, int? entityId,
        int? subjectUserId, string description, string details)
        => new()
        {
            CompanyId = companyId,
            UserId = actor.UserId,
            UserEmail = actor.Email,
            UserDisplayName = actor.DisplayName,
            Action = action,
            EntityType = entityType,
            EntityId = entityId,
            SubjectUserId = subjectUserId,
            Description = description,
            Details = details,
            Timestamp = nowUtc,
            IpAddress = actor.IpAddress,
            UserAgent = actor.UserAgent,
        };

    private static string DescribeChange(CapturedChange change, int? entityId)
    {
        var head = change.Rule.CatalogName;
        if (entityId is { } id)
        {
            var name = Shorten(change.Name);
            head += " " + (name.Length == 0 ? AuditText.Unnamed(id) : AuditText.Entity(id, name));
        }

        var text = change.State switch
        {
            EntityState.Added => head + " added",
            EntityState.Deleted => head + " deleted",
            _ => head + " changed: " + string.Join(", ", change.Changed.OrderBy(n => n, StringComparer.Ordinal)),
        };
        return text.Length <= MaxDescriptionLength ? text : text[..MaxDescriptionLength];
    }

    private static string Shorten(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return string.Empty;
        var flat = string.Join(' ', name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (flat.Length <= MaxNameLength)
            return flat;
        var end = MaxNameLength;
        if (char.IsHighSurrogate(flat[end - 1]) && char.IsLowSurrogate(flat[end]))
            end--;
        return flat[..end];
    }

    private static string BulkDescription(int total, IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>> counts)
    {
        var parts = counts.OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .SelectMany(t => t.Value.OrderBy(o => o.Key, StringComparer.Ordinal).Select(o => $"{o.Value} {t.Key} {o.Key.ToLowerInvariant()}"));
        var text = $"Saved {total} changes at once: {string.Join(", ", parts)}";
        return text.Length <= MaxDescriptionLength ? text : text[..MaxDescriptionLength];
    }
}
