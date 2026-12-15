using Moq;
using ShiftManager.Services;

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// One audit row as a service or page handed it to <see cref="IAuditLogService"/>, whichever of the seven overloads it used
/// (the pre-PT-22 ones carry no subject and no explicit desk; the <see cref="AuditEntry"/> ones may).
/// </summary>
public sealed record RecordedAudit(
    string Action, string EntityType, int? EntityId, string Description, string? Details, int? SubjectUserId, int? CompanyId, int? ActorId);

/// <summary>
/// A <see cref="IAuditLogService"/> double that records every call on every overload into <see cref="Entries"/> in order
/// (PT-23: "the audit row of this action names the person, the shift and the desk"). Moq cannot use optional parameters in an
/// expression, so each overload is set up with every argument spelled out.
/// </summary>
public sealed class AuditRecorder
{
    public Mock<IAuditLogService> Mock { get; } = new();
    public List<RecordedAudit> Entries { get; } = new();

    public IAuditLogService Object => Mock.Object;

    public AuditRecorder()
    {
        Mock.Setup(a => a.LogAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<string>(), It.IsAny<string?>()))
            .Callback((string action, string type, int? id, string text, string? details) =>
                Entries.Add(new RecordedAudit(action, type, id, text, details, null, null, null)))
            .Returns(Task.CompletedTask);
        Mock.Setup(a => a.LogAsync(It.IsAny<AuditEntry>()))
            .Callback((AuditEntry e) => Entries.Add(From(e, null)))
            .Returns(Task.CompletedTask);
        Mock.Setup(a => a.LogUserActionAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<string>(), It.IsAny<string?>()))
            .Callback((int actor, string action, string type, int? id, string text, string? details) =>
                Entries.Add(new RecordedAudit(action, type, id, text, details, null, null, actor)))
            .Returns(Task.CompletedTask);
        Mock.Setup(a => a.LogUserActionAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<string>(), It.IsAny<string?>()))
            .Callback((int actor, int desk, string action, string type, int? id, string text, string? details) =>
                Entries.Add(new RecordedAudit(action, type, id, text, details, null, desk, actor)))
            .Returns(Task.CompletedTask);
        Mock.Setup(a => a.LogUserActionAsync(It.IsAny<int>(), It.IsAny<AuditEntry>()))
            .Callback((int actor, AuditEntry e) => Entries.Add(From(e, actor)))
            .Returns(Task.CompletedTask);
        Mock.Setup(a => a.LogSystemActionAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<string>(), It.IsAny<string?>()))
            .Callback((string action, string type, int? id, string text, string? details) =>
                Entries.Add(new RecordedAudit(action, type, id, text, details, null, null, null)))
            .Returns(Task.CompletedTask);
        Mock.Setup(a => a.LogSystemActionAsync(It.IsAny<AuditEntry>()))
            .Callback((AuditEntry e) => Entries.Add(From(e, null)))
            .Returns(Task.CompletedTask);
    }

    private static RecordedAudit From(AuditEntry e, int? actor) =>
        new(e.Action, e.EntityType, e.EntityId, e.Description, e.Details, e.SubjectUserId, e.CompanyId, actor);
}
