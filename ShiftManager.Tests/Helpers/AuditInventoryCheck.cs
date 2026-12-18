using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Services.Audit;

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// PT-26 (B2): compares the checked-in inventory file with the EF model and with the capture rules, and says what a person has to do to
/// make them agree. Pure: the files and the model are passed in, so a test can feed it a doctored file.
/// </summary>
internal static class AuditInventoryCheck
{
    /// <summary>Every <c>Type.Property</c> of the 45 catalog types, from the model (shadow properties included).</summary>
    public static List<(string Key, bool ConcurrencyToken)> ModelProperties(AppDbContext ctx)
    {
        var list = new List<(string, bool)>();
        foreach (var rule in AuditCaptureCatalog.Rules)
        {
            var entityType = ctx.Model.FindEntityType(rule.ClrType)
                ?? throw new InvalidOperationException($"{rule.ClrType.Name} is not an entity type of the model.");
            foreach (var property in entityType.GetProperties())
                list.Add(($"{rule.ClrType.Name}.{property.Name}", property.IsConcurrencyToken));
        }
        return list.OrderBy(p => p.Item1, StringComparer.Ordinal).ToList();
    }

    /// <summary>The class a property gets from the RULES alone (no file): a secret name is redacted, bookkeeping and tokens are ignored, the rest is
    /// changed-only (the fail-closed default). Used to pre-fill a missing line.</summary>
    public static AuditPropertyClass SafeDefault(string key, bool concurrencyToken)
    {
        var name = key[(key.IndexOf('.') + 1)..];
        if (concurrencyToken || AuditCaptureCatalog.IsBookkeepingName(name))
            return AuditPropertyClass.Ignored;
        return AuditCaptureCatalog.IsSecretName(name) ? AuditPropertyClass.Redacted : AuditPropertyClass.ChangedOnly;
    }

    /// <summary>Null when the file lists exactly the model's properties and every listed class agrees with the rules; else the instruction text.</summary>
    public static string? Compare(
        IReadOnlyDictionary<string, AuditPropertyClass> file,
        IReadOnlyList<(string Key, bool ConcurrencyToken)> model,
        string fullFilePath)
    {
        var modelKeys = model.Select(m => m.Key).ToHashSet(StringComparer.Ordinal);
        var missing = model.Where(m => !file.ContainsKey(m.Key)).OrderBy(m => m.Key, StringComparer.Ordinal).ToList();
        var stale = file.Where(kv => !modelKeys.Contains(kv.Key)).OrderBy(kv => kv.Key, StringComparer.Ordinal).ToList();
        var disagree = new List<string>();
        foreach (var (key, token) in model)
        {
            if (!file.TryGetValue(key, out var fileClass))
                continue;
            var type = key[..key.IndexOf('.')];
            var name = key[(key.IndexOf('.') + 1)..];
            var effective = AuditCaptureCatalog.Classify(type, name, token, out _, file);
            if (effective != fileClass)
                disagree.Add($"{key}: the file says {AuditCaptureCatalog.ClassText(fileClass)}, the rules make it {AuditCaptureCatalog.ClassText(effective)}");
        }

        if (missing.Count == 0 && stale.Count == 0 && disagree.Count == 0)
            return null;

        var lines = new List<string>
        {
            "The audit capture inventory does not match the EF model.",
            $"File: {fullFilePath}",
        };
        if (missing.Count > 0)
        {
            lines.Add("ADD these lines (ordinal order; the class is the SAFE default, change it if it is wrong):");
            lines.AddRange(missing.Select(m => $"  {m.Key}: {AuditCaptureCatalog.ClassText(SafeDefault(m.Key, m.ConcurrencyToken))}"));
        }
        if (stale.Count > 0)
        {
            lines.Add("DELETE these stale lines (the property no longer exists):");
            lines.AddRange(stale.Select(s => $"  {s.Key}: {AuditCaptureCatalog.ClassText(s.Value)}"));
        }
        if (disagree.Count > 0)
        {
            lines.Add("FIX these lines (the file disagrees with the capture rules):");
            lines.AddRange(disagree.Select(d => "  " + d));
        }
        lines.Add("RULE: a secret -> redacted; free text written for a RESTRICTED reader (a reason to an approver, a message or e-mail body, a private note, admin-only text) -> changed-only, " +
                  "while a label or annotation already shown to everyone who sees that page stays recorded (cut at 200); bookkeeping (stamps, tokens, shadow keys) -> ignored; " +
                  "an AppUser property stays ignored unless it is allow-listed (CompanyId, Role, RoleTemplateId, JobTypeId, IsActive, DisplayName, Email).");
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>The path of the inventory file in the repository (walks up from the test binaries to the folder with ShiftManager.csproj).</summary>
    public static string RepositoryFilePath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "ShiftManager.csproj")))
            dir = dir.Parent;
        if (dir == null)
            throw new InvalidOperationException("ShiftManager.csproj was not found above " + AppContext.BaseDirectory);
        return Path.Combine(dir.FullName, "Services", "Audit", "AuditCaptureInventory.txt");
    }
}
