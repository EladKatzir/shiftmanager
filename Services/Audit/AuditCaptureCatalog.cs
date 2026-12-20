using System.Collections.Concurrent;
using ShiftManager.Models;
using ShiftManager.Models.Navigation;

namespace ShiftManager.Services.Audit;

/// <summary>How the automatic audit capture treats one property (PT-26, B2).</summary>
public enum AuditPropertyClass
{
    /// <summary>The value is written to the audit row (text cut at 200 characters).</summary>
    Recorded,

    /// <summary>A secret: the row says <c>"&lt;changed&gt;"</c> on both sides and never the value.</summary>
    Redacted,

    /// <summary>
    /// Free text written for a RESTRICTED reader (a reason to an approver, a message or e-mail body, a private note, admin-only text, a settings blob):
    /// the row says THAT it changed, never the text. A label or annotation already shown to everyone who sees that page stays <see cref="Recorded"/>.
    /// </summary>
    ChangedOnly,

    /// <summary>Bookkeeping (stamps, concurrency tokens, shadow keys) or a property the capture does not watch: never stored, never a reason for a row.</summary>
    Ignored,
}

/// <summary>Where the audit row of a captured entity gets its desk (company) from.</summary>
public enum AuditDeskSource
{
    /// <summary>The tenant of the request (the desk the person is working in).</summary>
    Tenant,

    /// <summary>The entity's own <c>CompanyId</c> (an int).</summary>
    OwnCompanyId,

    /// <summary>The entity's <c>CompanyId</c> (an int?) when it is set, else the tenant.</summary>
    OptionalCompanyId,

    /// <summary>The entity's <c>DeskCompanyId</c> (an int?) when it is set, else the tenant.</summary>
    OptionalDeskCompanyId,

    /// <summary>The entity IS the desk: its own <c>Id</c> (a deleted desk falls back to the tenant, its id is no longer a valid foreign key).</summary>
    OwnId,
}

/// <summary>The capture rules of one allow-listed entity type.</summary>
/// <param name="ClrType">The entity class.</param>
/// <param name="CatalogName">The <c>EntityType</c> text of its audit rows (the hand-written name where one exists).</param>
/// <param name="Desk">Where the row's desk comes from.</param>
/// <param name="SubjectProperty">The property holding the person the change is ABOUT (<c>UserId</c>, <c>FromUserId</c>, or <c>Id</c> for a user), or null.</param>
/// <param name="NameProperties">The properties tried in order for the readable name in the description (none: the description uses "#id").</param>
/// <param name="CompositeKey">True for a link row whose key is two columns: its audit row has no EntityId, the keys are in Details.</param>
public sealed record AuditTypeRule(
    Type ClrType,
    string CatalogName,
    AuditDeskSource Desk,
    string? SubjectProperty,
    string[] NameProperties,
    bool CompositeKey = false);

/// <summary>
/// PT-26 (B2): the allow-list of the 45 entity types whose saved changes are written to the audit log automatically, the rules of
/// each type (desk, subject, name) and the class of every property.
///
/// The property classes live in ONE place, the embedded resource <c>AuditCaptureInventory.txt</c> (one <c>Type.Property: class</c> line
/// for EVERY Entity Framework property of the 45 types). The catalog is FAIL-CLOSED: a property that the file does not list is treated
/// as <see cref="AuditPropertyClass.ChangedOnly"/> at runtime (its value is never recorded) and a test fails until a person classifies it.
/// Two rules are applied on top of the file and win over it: bookkeeping names and concurrency tokens are always ignored, and a
/// secret-looking name is always redacted (unless the file ignores the property altogether).
/// </summary>
public static class AuditCaptureCatalog
{
    /// <summary>The name of the embedded resource.</summary>
    public const string InventoryResourceName = "AuditCaptureInventory.txt";

    private static readonly string[] ByNameEn = { "NameEn", "NameHe", "Name", "DisplayName" };
    private static readonly string[] ByDisplay = { "DisplayName", "Name" };
    private static readonly string[] None = Array.Empty<string>();

    private static AuditTypeRule R(Type type, AuditDeskSource desk, string? subject, string[] names, string? catalogName = null, bool composite = false)
        => new(type, catalogName ?? type.Name, desk, subject, names, composite);

    /// <summary>The 45 allow-listed types, in the order of the plan.</summary>
    public static IReadOnlyList<AuditTypeRule> Rules { get; } = new[]
    {
        R(typeof(ShiftAssignment), AuditDeskSource.OwnCompanyId, "UserId", None),
        R(typeof(ShiftInstance), AuditDeskSource.OwnCompanyId, null, new[] { "Name" }),
        R(typeof(ShiftType), AuditDeskSource.OptionalCompanyId, null, new[] { "NameEn", "NameHe", "Key" }),
        R(typeof(ShiftCategory), AuditDeskSource.Tenant, null, ByDisplay),
        R(typeof(ShiftGrouping), AuditDeskSource.Tenant, null, ByDisplay),
        R(typeof(Chore), AuditDeskSource.OwnCompanyId, "UserId", new[] { "Title" }),
        R(typeof(ChoreType), AuditDeskSource.Tenant, null, ByNameEn),
        R(typeof(ChoreCategory), AuditDeskSource.Tenant, null, ByNameEn),
        R(typeof(ChoreTemplate), AuditDeskSource.Tenant, null, new[] { "Name" }),
        R(typeof(OnDuty), AuditDeskSource.Tenant, "UserId", None),
        R(typeof(OnDutyTypeConfig), AuditDeskSource.Tenant, null, new[] { "NameEn", "NameHe" }),
        R(typeof(TimeOffRequest), AuditDeskSource.OwnCompanyId, "UserId", None),
        R(typeof(SwapRequest), AuditDeskSource.OwnCompanyId, "FromUserId", None),
        R(typeof(Grant), AuditDeskSource.Tenant, "UserId", None),
        R(typeof(RoleTemplate), AuditDeskSource.Tenant, null, new[] { "Key" }),
        R(typeof(RoleTemplateGrant), AuditDeskSource.Tenant, null, None),
        R(typeof(CompanyMembership), AuditDeskSource.OwnCompanyId, "UserId", None),
        R(typeof(AppUser), AuditDeskSource.OwnCompanyId, "Id", new[] { "DisplayName" }),
        R(typeof(Company), AuditDeskSource.OwnId, null, ByDisplay, catalogName: "company"),
        R(typeof(Molecule), AuditDeskSource.Tenant, null, ByDisplay, catalogName: "molecule"),
        R(typeof(Area), AuditDeskSource.Tenant, null, ByDisplay, catalogName: "area"),
        R(typeof(JobType), AuditDeskSource.Tenant, null, ByDisplay),
        R(typeof(ShiftTab), AuditDeskSource.Tenant, null, new[] { "NameEn", "NameHe" }),
        R(typeof(ShiftTabCompany), AuditDeskSource.OwnCompanyId, null, None, composite: true),
        R(typeof(ShiftTabShiftType), AuditDeskSource.Tenant, null, None, composite: true),
        R(typeof(ShiftTabCategory), AuditDeskSource.Tenant, null, None, composite: true),
        R(typeof(ShiftTabGroup), AuditDeskSource.Tenant, null, new[] { "Name" }),
        R(typeof(FeatureFlag), AuditDeskSource.OptionalCompanyId, "UserId", new[] { "Name" }),
        R(typeof(CompanySettings), AuditDeskSource.OwnCompanyId, null, None),
        R(typeof(MoleculeSettings), AuditDeskSource.Tenant, null, None),
        R(typeof(DeskHiddenShiftType), AuditDeskSource.OwnCompanyId, null, None),
        R(typeof(SidebarHideRule), AuditDeskSource.OptionalDeskCompanyId, null, new[] { "Name" }),
        R(typeof(SidebarHideRuleItem), AuditDeskSource.Tenant, null, None),
        R(typeof(ShiftProgram), AuditDeskSource.OwnCompanyId, null, new[] { "Name" }),
        R(typeof(ProgramDay), AuditDeskSource.Tenant, null, None),
        R(typeof(MasterProgram), AuditDeskSource.OwnCompanyId, null, new[] { "Name" }),
        R(typeof(MasterProgramItem), AuditDeskSource.Tenant, null, None),
        R(typeof(HomeType), AuditDeskSource.OwnCompanyId, null, new[] { "Name" }),
        R(typeof(HomeTypeOverride), AuditDeskSource.OwnCompanyId, "UserId", None),
        R(typeof(DutyRotation), AuditDeskSource.OwnCompanyId, null, new[] { "Name" }),
        R(typeof(DutyRotationEntry), AuditDeskSource.Tenant, "UserId", None),
        R(typeof(VacationApprovalRule), AuditDeskSource.OwnCompanyId, null, None),
        R(typeof(MoleculeApprovalSettings), AuditDeskSource.Tenant, null, None),
        R(typeof(DistributionList), AuditDeskSource.OwnCompanyId, null, new[] { "Name" }),
        R(typeof(DistributionListMember), AuditDeskSource.Tenant, "UserId", None),
        R(typeof(Announcement), AuditDeskSource.OwnCompanyId, null, new[] { "Title" }),
        R(typeof(EmailTemplateCustomization), AuditDeskSource.OwnCompanyId, null, None, catalogName: "EmailTemplate"),
    };

    private static readonly Dictionary<Type, AuditTypeRule> ByClrType = Rules.ToDictionary(r => r.ClrType);

    /// <summary>The rule of an entity class, or false when the type is not on the list (an <c>AuditLog</c>, a revision, a log, a preference ...).</summary>
    public static bool TryGetRule(Type clrType, out AuditTypeRule rule) => ByClrType.TryGetValue(clrType, out rule!);

    // ----- property classes ------------------------------------------------------------------------------------------

    private static readonly HashSet<string> Bookkeeping = new(StringComparer.Ordinal)
    {
        "CreatedAt", "UpdatedAt", "CreatedBy", "UpdatedBy", "UpdatedByUserId", "GrantedAt", "JoinedAt", "AddedAt", "LastGeneratedAt", "RowVersion",
    };

    private static readonly HashSet<string> SecretNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "PasswordHash", "PasswordSalt", "KeyHash", "PlainTextKey", "EncryptedApiKey", "Token", "SecurityStamp",
    };

    private static readonly string[] SecretSuffixes = { "Hash", "Salt", "Secret", "Token", "ApiKey", "Password" };

    /// <summary>True for the bookkeeping names that never count as a change and are never stored.</summary>
    public static bool IsBookkeepingName(string propertyName) => Bookkeeping.Contains(propertyName);

    /// <summary>True for a property name that looks like a secret (the plan's names and suffixes; never a plain <c>...Key</c>).</summary>
    public static bool IsSecretName(string propertyName)
    {
        if (SecretNames.Contains(propertyName))
            return true;
        foreach (var suffix in SecretSuffixes)
            if (propertyName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    private static readonly Lazy<IReadOnlyDictionary<string, AuditPropertyClass>> InventoryLines = new(() => ParseInventory(LoadInventoryText()));

    /// <summary>The checked-in inventory: <c>"Type.Property"</c> to its class, as the embedded file says.</summary>
    public static IReadOnlyDictionary<string, AuditPropertyClass> Inventory => InventoryLines.Value;

    /// <summary>The text of the embedded inventory file.</summary>
    public static string LoadInventoryText()
    {
        var assembly = typeof(AuditCaptureCatalog).Assembly;
        using var stream = assembly.GetManifestResourceStream(InventoryResourceName)
            ?? throw new InvalidOperationException($"The embedded resource {InventoryResourceName} is missing from {assembly.GetName().Name}.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>Parses inventory text: <c>Type.Property: recorded|redacted|changed-only|ignored</c> per line, <c>#</c> comments and blank lines skipped.
    /// Throws on a line it cannot read: a broken file must fail loudly in a test, never classify silently.</summary>
    public static IReadOnlyDictionary<string, AuditPropertyClass> ParseInventory(string text)
    {
        var result = new Dictionary<string, AuditPropertyClass>(StringComparer.Ordinal);
        var lineNumber = 0;
        foreach (var raw in text.Split('\n'))
        {
            lineNumber++;
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#')
                continue;
            var colon = line.IndexOf(':');
            if (colon <= 0 || line.IndexOf('.') is var dot && (dot <= 0 || dot > colon))
                throw new FormatException($"Inventory line {lineNumber} is not 'Type.Property: class': {line}");
            var key = line[..colon].Trim();
            var cls = ParseClass(line[(colon + 1)..].Trim())
                ?? throw new FormatException($"Inventory line {lineNumber} has an unknown class (recorded | redacted | changed-only | ignored): {line}");
            if (!result.TryAdd(key, cls))
                throw new FormatException($"Inventory line {lineNumber} repeats {key}.");
        }
        return result;
    }

    /// <summary>The file spelling of a class.</summary>
    public static string ClassText(AuditPropertyClass cls) => cls switch
    {
        AuditPropertyClass.Recorded => "recorded",
        AuditPropertyClass.Redacted => "redacted",
        AuditPropertyClass.ChangedOnly => "changed-only",
        _ => "ignored",
    };

    private static AuditPropertyClass? ParseClass(string text) => text switch
    {
        "recorded" => AuditPropertyClass.Recorded,
        "redacted" => AuditPropertyClass.Redacted,
        "changed-only" => AuditPropertyClass.ChangedOnly,
        "ignored" => AuditPropertyClass.Ignored,
        _ => null,
    };

    /// <summary>
    /// The class of one property of a catalog type. <paramref name="inventory"/> defaults to the embedded file. Order: a concurrency token or a
    /// bookkeeping name is ignored; then the file (ignored stays ignored); then a secret-looking name is redacted; a property the file does not
    /// list is changed-only (<paramref name="unlisted"/> is set so the caller can warn once).
    /// </summary>
    public static AuditPropertyClass Classify(
        string catalogClrName,
        string propertyName,
        bool isConcurrencyToken,
        out bool unlisted,
        IReadOnlyDictionary<string, AuditPropertyClass>? inventory = null)
    {
        unlisted = false;
        if (isConcurrencyToken || IsBookkeepingName(propertyName))
            return AuditPropertyClass.Ignored;

        var listed = (inventory ?? Inventory).TryGetValue(catalogClrName + "." + propertyName, out var cls);
        if (listed && cls == AuditPropertyClass.Ignored)
            return AuditPropertyClass.Ignored;
        if (IsSecretName(propertyName))
            return AuditPropertyClass.Redacted;
        if (!listed)
        {
            unlisted = true;
            return AuditPropertyClass.ChangedOnly;
        }
        return cls;
    }

    private static readonly ConcurrentDictionary<string, byte> Warned = new(StringComparer.Ordinal);

    /// <summary>True the first time a name is offered (so an unlisted property is warned about once per process).</summary>
    public static bool FirstTimeSeen(string key) => Warned.TryAdd(key, 0);

    /// <summary>The repository-relative path of the inventory file (for test messages).</summary>
    public const string InventoryRelativePath = "Services/Audit/AuditCaptureInventory.txt";
}
