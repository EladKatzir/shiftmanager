using System.Globalization;
using System.Text;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Helpers;
using ShiftManager.Models;
using ShiftManager.Models.Annotations;
using ShiftManager.Models.Support;
using ShiftManager.Services.Annotations;
using ShiftManager.Services.Notifications;
using ShiftManager.Tests.Helpers;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Services.Annotations;

/// <summary>
/// LEG-04 (D38, AC 19): <see cref="AnnotationNotifyService"/> - the explicit "Notify relevant people". Real SQLite
/// (<see cref="CalendarAnnotationWorld"/> with the FND-04 personas), the real authorizer / resolver / validator /
/// grants, the real in-app notification and preference services and the real resx localizer; mail goes to the kit's
/// in-memory double only.
/// </summary>
public sealed class AnnotationNotifyServiceTests : IAsyncLifetime
{
    private const int Sender = W.PLead;                 // Lead template [Desk1], Alhut
    private const string Secret = "SECRET-NOTE-TEXT-LEG04";
    private const string CultureEn = "en-US";
    private const string CultureHe = "he-IL";

    private static readonly CalendarRef ShiftsM1 = H.ShiftsM1;
    private static readonly CalendarRef OverviewDesk1 = H.OverviewDesk1;
    private static readonly CalendarRef OnDutyArea1 = CalendarRef.OnDuty(W.Area1);

    private W _world = null!;
    private AnnotationNotifyTestKit _kit = null!;

    public async Task InitializeAsync()
    {
        _world = W.Create();
        await _world.SeedPersonasAsync();
        _kit = new AnnotationNotifyTestKit();
    }

    public Task DisposeAsync()
    {
        _world.Dispose();
        return Task.CompletedTask;
    }

    // ---- arrange ---------------------------------------------------------------------------------------------------

    private CalendarAnnotationService Annotations() => new(_world.Db, new W.FixedTime(W.D));

    private async Task<int> NoteAsync(CellAnchor anchor, string text = Secret, int author = Sender)
    {
        var result = await Annotations().CreateNoteAsync(anchor, text, author);
        _world.Db.ChangeTracker.Clear();
        return result.Should().BeOfType<NoteResult.Saved>().Subject.Note.Id;
    }

    private async Task<int> FreeTextAsync(CellAnchor anchor, string text = Secret, int baseVersion = 0, int editor = Sender)
    {
        var result = await Annotations().SaveFreeTextAsync(anchor, text, baseVersion, editor);
        _world.Db.ChangeTracker.Clear();
        return result.Should().BeOfType<SaveResult.Saved>().Subject.Version;
    }

    private void Assign(int shiftTypeId, int desk, int userId, int? traineeId = null, DateOnly? date = null)
    {
        var instance = new ShiftInstance
        {
            CompanyId = desk, ShiftTypeId = shiftTypeId, WorkDate = date ?? W.D, Name = "LEG04", StaffingRequired = 1
        };
        _world.Db.ShiftInstances.Add(instance);
        _world.Db.SaveChanges();
        _world.Db.ShiftAssignments.Add(new ShiftAssignment
        {
            ShiftInstanceId = instance.Id, CompanyId = desk, UserId = userId, TraineeUserId = traineeId
        });
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
    }

    private void Duty(int userId, OnDutyType type, DateOnly? date = null, bool canceled = false)
    {
        _world.Db.OnDuties.Add(new OnDuty
        {
            UserId = userId, Date = date ?? W.D, Type = type, CreatedBy = W.Owner,
            CanceledAt = canceled ? DateTime.UtcNow : null, CanceledBy = canceled ? W.Owner : null
        });
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
    }

    private void Edit(int userId, Action<AppUser> change)
    {
        var user = _world.Db.Users.IgnoreQueryFilters().Single(u => u.Id == userId);
        change(user);
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
    }

    private async Task<NotifyPreview> PreviewAsync(CellAnchor anchor, int? noteId = null, int userId = Sender,
        int? switchedDesk = null)
    {
        using var caller = _world.As(userId, switchedDesk);
        return await _kit.For(caller).PreviewAsync(anchor, noteId, userId);
    }

    private async Task<NotifySendResult> SendAsync(string? token, int userId = Sender)
    {
        using var caller = _world.As(userId);
        return await _kit.For(caller).SendAsync(token, userId);
    }

    private List<UserNotification> Stored() =>
        _world.Db.UserNotifications.IgnoreQueryFilters().AsNoTracking()
            .Where(n => n.Type == NotificationType.CalendarNoteNotify).OrderBy(n => n.UserId).ToList();

    private static int[] Ids(IEnumerable<NotifyPerson> people) => people.Select(p => p.Id).ToArray();

    /// <summary>The default cell of most tests: the AlhutMorning slot of D on Molecule 1's Alhut Shifts calendar, with
    /// Alice (Desk1) and Bob (Desk2, seeded) on it and one note.</summary>
    private async Task<(CellAnchor Anchor, int NoteId)> SlotWithAliceAndBobAsync(string noteText = Secret)
    {
        Assign(W.AlhutMorning, W.Desk1, W.Alice);
        var anchor = H.Slot(ShiftsM1, W.AlhutMorning);
        return (anchor, await NoteAsync(anchor, noteText));
    }

    // ---- who is offered (candidates) and who is notified (readers) ---------------------------------------------------

    [Fact]
    public async Task Preview_OfAPersonsDay_OffersThatPerson()
    {
        var anchor = H.Person(ShiftsM1, W.Alice);
        var noteId = await NoteAsync(anchor);

        var preview = await PreviewAsync(anchor, noteId);

        preview.Status.Should().Be(NotifyStatus.Ok);
        preview.Recipients.Should().Equal(new NotifyPerson(W.Alice, "User 20"));
        preview.CannotSee.Should().BeEmpty();
        preview.Token.Should().NotBeNullOrEmpty();
        preview.ExpiresAt.Should().BeAfter(_kit.Clock.Now.UtcDateTime);
        Stored().Should().BeEmpty("a preview sends nothing");
        _kit.Mail.Should().BeEmpty();
    }

    [Fact]
    public async Task Preview_OfTheSendersOwnDay_OffersNobody_AndGivesNoToken()
    {
        var anchor = H.Person(ShiftsM1, Sender);
        await NoteAsync(anchor);

        var preview = await PreviewAsync(anchor);

        preview.Status.Should().Be(NotifyStatus.Ok);
        preview.Recipients.Should().BeEmpty("nobody is notified of their own action");
        preview.CannotSee.Should().BeEmpty();
        preview.Token.Should().BeNull();
    }

    [Fact]
    public async Task Preview_OfAShiftSlot_OffersThePeopleOnThatShiftThatDay_AndListsThoseWhoCannotSeeTheCell()
    {
        Assign(W.AlhutMorning, W.Desk1, W.Alice, traineeId: W.PEmployee); // desk member + their trainee
        // Bob (Desk2, the same molecule) is seeded on AlhutMorning on D.
        Assign(W.AlhutMorning, W.Desk3, W.Dan);                           // another molecule: cannot open this calendar
        Assign(W.AlhutMorning, W.Desk1, W.Ina);                           // inactive account
        Assign(W.AlhutMorning, W.Desk1, Sender);                          // the sender
        Assign(W.AlhutMorning, W.Desk1, W.Noa, date: W.D.AddDays(1));     // another day
        Assign(W.AlhutEvening, W.Desk1, W.Hana);                          // another shift type
        var anchor = H.Slot(ShiftsM1, W.AlhutMorning);
        await NoteAsync(anchor);

        var preview = await PreviewAsync(anchor);

        preview.Status.Should().Be(NotifyStatus.Ok);
        Ids(preview.Recipients).Should().BeEquivalentTo(new[] { W.Alice, W.Bob, W.PEmployee });
        Ids(preview.CannotSee).Should().BeEquivalentTo(new[] { W.Dan, W.Ina });
        preview.Recipients.Concat(preview.CannotSee).Should().NotContain(p => p.Id == Sender);
        preview.Recipients.Should().BeInAscendingOrder(p => p.Id);
    }

    [Fact]
    public async Task Preview_OfADutySlot_OffersThePeopleOnThatDutyThatDayInTheCalendarsArea()
    {
        Duty(W.PEmployee, OnDutyType.Hakam);                         // Desk1, Area 1
        Duty(W.Pat, OnDutyType.Hakam);                               // Desk4: Project 2, another area
        Duty(W.Alice, OnDutyType.Hakam, canceled: true);             // canceled
        Duty(W.Bob, OnDutyType.Lead);                                // another duty
        Duty(W.Carol, OnDutyType.Hakam, date: W.D.AddDays(1));       // another day
        Duty(Sender, OnDutyType.Hakam);                              // the sender
        var anchor = new CellAnchor(OnDutyArea1, AnnotationAnchorKind.DutySlot, W.D, (int)OnDutyType.Hakam);
        await NoteAsync(anchor);

        var preview = await PreviewAsync(anchor);

        preview.Status.Should().Be(NotifyStatus.Ok);
        Ids(preview.Recipients).Should().Equal(W.PEmployee);
        preview.CannotSee.Should().BeEmpty("people of another area, another day, another duty or a canceled duty are not on this cell");
    }

    [Fact]
    public async Task Preview_OfAnOverviewPersonDay_OffersTheDeskMember_AlsoOneTheTeamPageWouldHide()
    {
        // Rina has no job type: the Team page hides her, but on her OWN desk's Overview she reads her own cell.
        var anchor = H.Person(OverviewDesk1, W.Rina);
        await NoteAsync(anchor);

        var preview = await PreviewAsync(anchor);

        preview.Status.Should().Be(NotifyStatus.Ok);
        Ids(preview.Recipients).Should().Equal(W.Rina);
    }

    [Fact]
    public async Task Preview_OfAnInactivePersonsDay_NotifiesNobody_AndSaysSo()
    {
        var anchor = H.Person(OverviewDesk1, W.Ina);
        await NoteAsync(anchor);

        var preview = await PreviewAsync(anchor);

        preview.Status.Should().Be(NotifyStatus.Ok);
        preview.Recipients.Should().BeEmpty();
        Ids(preview.CannotSee).Should().Equal(W.Ina);
        preview.Token.Should().BeNull();
    }

    [Fact]
    public async Task Preview_OfADateHeader_IsNotOffered()
    {
        var anchor = H.Header(ShiftsM1);
        await NoteAsync(anchor);

        (await PreviewAsync(anchor)).Status.Should().Be(NotifyStatus.NotOffered);
    }

    // ---- the sender ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Preview_BySomeoneWhoMayNotCreateANoteThere_IsForbidden()
    {
        var (anchor, noteId) = await SlotWithAliceAndBobAsync();

        // W.Employee: Desk1, no grant - reads the calendar, has no note permission.
        var preview = await PreviewAsync(anchor, noteId, userId: W.Employee);

        preview.Status.Should().Be(NotifyStatus.Forbidden);
        preview.Recipients.Should().BeEmpty();
        preview.CannotSee.Should().BeEmpty("a refusal names nobody");
        preview.Token.Should().BeNull();
    }

    [Fact]
    public async Task Preview_OfACalendarTheSenderCannotView_IsNotFound()
    {
        var (anchor, noteId) = await SlotWithAliceAndBobAsync();

        (await PreviewAsync(anchor, noteId, userId: W.PP2Manager)).Status.Should().Be(NotifyStatus.NotFound);
    }

    [Fact]
    public async Task Preview_OnATeamProjection_IsForbidden_ItIsReadOnly()
    {
        var anchor = H.Person(OverviewDesk1, W.Alice);
        var noteId = await NoteAsync(anchor);

        var preview = await PreviewAsync(anchor, noteId, userId: W.POtherDeskDirector);

        preview.Status.Should().Be(NotifyStatus.Forbidden);
        preview.Recipients.Should().BeEmpty();
    }

    // ---- the source: a stored note or stored Free Text, never a staged change ---------------------------------------

    [Fact]
    public async Task Preview_OfACellWithNothingStored_HasNothingToNotify()
    {
        Assign(W.AlhutMorning, W.Desk1, W.Alice);

        (await PreviewAsync(H.Slot(ShiftsM1, W.AlhutMorning))).Status.Should().Be(NotifyStatus.NothingToNotify);
    }

    [Fact]
    public async Task Preview_OfACellWithOnlyStagedDraftChanges_HasNothingToNotify()
    {
        Assign(W.AlhutMorning, W.Desk1, W.Alice);
        var anchor = H.Slot(ShiftsM1, W.AlhutMorning);
        foreach (var op in new[] { DraftAnnotationOp.FreeTextSet, DraftAnnotationOp.NoteAdd })
        {
            _world.Db.DraftAnnotationChanges.Add(new DraftAnnotationChange
            {
                DraftSessionId = 4242, Op = op, ScopeKey = anchor.Calendar.ScopeKey, CalendarKey = anchor.Calendar.CalendarKey,
                CalendarKind = anchor.Calendar.Kind, MoleculeId = W.Molecule1, JobTypeId = W.Alhut,
                AnchorKind = anchor.Kind, Date = anchor.Date, TargetId = anchor.TargetId, ShiftTypeId = anchor.TargetId,
                StagedNoteKey = op == DraftAnnotationOp.NoteAdd ? Guid.NewGuid() : null, Text = Secret,
                UpdatedAt = DateTime.UtcNow
            });
        }
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();

        (await PreviewAsync(anchor)).Status.Should().Be(NotifyStatus.NothingToNotify,
            "a staged (Draft Mode) change is not stored yet: nobody is told about it before the commit");
    }

    [Fact]
    public async Task Preview_OfANoteThatIsDeleted_OrOnAnotherCell_OrUnknown_IsNotFound()
    {
        var (anchor, noteId) = await SlotWithAliceAndBobAsync();
        var elsewhere = await NoteAsync(H.Slot(ShiftsM1, W.AlhutEvening));
        var deleted = await NoteAsync(anchor);
        (await Annotations().DeleteNoteAsync(deleted, Sender, asModerator: false)).Should().BeOfType<NoteResult.Saved>();
        _world.Db.ChangeTracker.Clear();

        (await PreviewAsync(anchor, noteId)).Status.Should().Be(NotifyStatus.Ok);
        (await PreviewAsync(anchor, elsewhere)).Status.Should().Be(NotifyStatus.NotFound);
        (await PreviewAsync(anchor, deleted)).Status.Should().Be(NotifyStatus.NotFound);
        (await PreviewAsync(anchor, 987654)).Status.Should().Be(NotifyStatus.NotFound);
    }

    [Fact]
    public async Task Preview_WithoutANoteId_PointsAtTheCellsFreeText()
    {
        Assign(W.AlhutMorning, W.Desk1, W.Alice);
        var anchor = H.Slot(ShiftsM1, W.AlhutMorning);
        await FreeTextAsync(anchor);

        var preview = await PreviewAsync(anchor);
        preview.Status.Should().Be(NotifyStatus.Ok);
        (await SendAsync(preview.Token)).Sent.Should().Be(2);

        var freeTextId = _world.Db.CalendarFreeTexts.AsNoTracking().Single().Id;
        Stored().Should().OnlyContain(n => n.RelatedEntityId == freeTextId
            && n.RelatedEntityType!.StartsWith(AnnotationNotifyService.FreeTextSource + ":", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Preview_WithoutANoteId_PointsAtWhateverWasChangedLast_SoALaterNoteIsANewEvent()
    {
        Assign(W.AlhutMorning, W.Desk1, W.Alice);
        var anchor = H.Slot(ShiftsM1, W.AlhutMorning);
        await FreeTextAsync(anchor);
        (await SendAsync((await PreviewAsync(anchor)).Token)).Sent.Should().Be(2);

        // A note written the day after the Free Text: the cell-level Notify now points at the note.
        var later = await new CalendarAnnotationService(_world.Db, new W.FixedTime(W.D.AddDays(1))).CreateNoteAsync(anchor, Secret, Sender);
        _world.Db.ChangeTracker.Clear();
        var noteId = later.Should().BeOfType<NoteResult.Saved>().Subject.Note.Id;

        (await SendAsync((await PreviewAsync(anchor)).Token)).Should().Be(new NotifySendResult(NotifyStatus.Ok, 2, 0));
        Stored().Where(n => n.RelatedEntityId == noteId
            && n.RelatedEntityType!.StartsWith(AnnotationNotifyService.NoteSource + ":", StringComparison.Ordinal)).Should().HaveCount(2);
        Stored().Should().HaveCount(4);
    }

    // ---- the token ------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-token")]
    [InlineData("a.b")]
    [InlineData("a.b.c")]
    public async Task Send_WithoutAValidToken_IsRejected_AndSendsNothing(string? token)
    {
        await SlotWithAliceAndBobAsync();

        (await SendAsync(token)).Status.Should().Be(NotifyStatus.InvalidToken);
        Stored().Should().BeEmpty();
        _kit.Mail.Should().BeEmpty();
    }

    [Fact]
    public async Task Send_WithATokenWhosePayloadWasChanged_IsRejected()
    {
        var (anchor, noteId) = await SlotWithAliceAndBobAsync();
        var token = (await PreviewAsync(anchor, noteId)).Token!;
        var parts = token.Split('.');
        parts.Should().HaveCount(2, "payload.signature");
        var payload = Encoding.UTF8.GetString(FromBase64Url(parts[0]));
        payload.Should().Contain(W.Bob.ToString(CultureInfo.InvariantCulture));
        // The same payload with Carol added to the recipients, under the old signature.
        var forged = ToBase64Url(Encoding.UTF8.GetBytes(payload.Replace(
            string.Create(CultureInfo.InvariantCulture, $"{W.Alice},{W.Bob}"),
            string.Create(CultureInfo.InvariantCulture, $"{W.Alice},{W.Bob},{W.Carol}"), StringComparison.Ordinal))) + "." + parts[1];
        forged.Should().NotBe(token);

        (await SendAsync(forged)).Status.Should().Be(NotifyStatus.InvalidToken);
        (await SendAsync(parts[0] + "." + ToBase64Url(new byte[32]))).Status.Should().Be(NotifyStatus.InvalidToken);
        Stored().Should().BeEmpty();
        _kit.Mail.Should().BeEmpty();
    }

    [Fact]
    public async Task Send_WithAnotherUsersToken_IsRejected()
    {
        var (anchor, noteId) = await SlotWithAliceAndBobAsync();
        var token = (await PreviewAsync(anchor, noteId)).Token;

        // PMoleculeAdmin may notify here too - but not with the Lead's token.
        (await PreviewAsync(anchor, noteId, userId: W.PMoleculeAdmin)).Status.Should().Be(NotifyStatus.Ok);
        (await SendAsync(token, userId: W.PMoleculeAdmin)).Status.Should().Be(NotifyStatus.InvalidToken);
        Stored().Should().BeEmpty();
    }

    [Fact]
    public async Task Send_WhenTheRecipientsChangedSinceThePreview_IsStale_AndSendsNothing()
    {
        var (anchor, noteId) = await SlotWithAliceAndBobAsync();
        var token = (await PreviewAsync(anchor, noteId)).Token;
        Assign(W.AlhutMorning, W.Desk1, W.PEmployee); // somebody joined the shift meanwhile

        (await SendAsync(token)).Status.Should().Be(NotifyStatus.Stale);
        Stored().Should().BeEmpty();
        _kit.Mail.Should().BeEmpty();

        // A fresh preview shows the new list and its token sends.
        var fresh = await PreviewAsync(anchor, noteId);
        Ids(fresh.Recipients).Should().BeEquivalentTo(new[] { W.Alice, W.Bob, W.PEmployee });
        (await SendAsync(fresh.Token)).Sent.Should().Be(3);
    }

    [Fact]
    public async Task Send_WhenARecipientLostTheCellSinceThePreview_IsStale()
    {
        var (anchor, noteId) = await SlotWithAliceAndBobAsync();
        var token = (await PreviewAsync(anchor, noteId)).Token;
        Edit(W.Bob, u => u.IsActive = false);

        (await SendAsync(token)).Status.Should().Be(NotifyStatus.Stale);
        Stored().Should().BeEmpty();
    }

    [Fact]
    public async Task Send_WhenTheSourceChangedSinceThePreview_IsStale()
    {
        var (anchor, noteId) = await SlotWithAliceAndBobAsync();
        var token = (await PreviewAsync(anchor, noteId)).Token;
        (await Annotations().EditNoteAsync(noteId, "edited", 1, Sender)).Should().BeOfType<NoteResult.Saved>();
        _world.Db.ChangeTracker.Clear();

        (await SendAsync(token)).Status.Should().Be(NotifyStatus.Stale);
        Stored().Should().BeEmpty();
    }

    [Fact]
    public async Task Send_WithAnExpiredToken_IsStale()
    {
        var (anchor, noteId) = await SlotWithAliceAndBobAsync();
        var preview = await PreviewAsync(anchor, noteId);
        _kit.Clock.Now = new DateTimeOffset(preview.ExpiresAt!.Value, TimeSpan.Zero).AddSeconds(1);

        (await SendAsync(preview.Token)).Status.Should().Be(NotifyStatus.Stale);
        Stored().Should().BeEmpty();
    }

    [Fact]
    public async Task Send_BySomeoneWhoLostTheNotePermissionSinceThePreview_IsForbidden()
    {
        var (anchor, noteId) = await SlotWithAliceAndBobAsync();
        var token = (await PreviewAsync(anchor, noteId)).Token;
        _world.RevokeAll(Sender, "WriteOverviewNotes");

        (await SendAsync(token)).Status.Should().Be(NotifyStatus.Forbidden);
        Stored().Should().BeEmpty();
    }

    // ---- what is sent -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Send_StoresOneInAppNotificationPerRecipient_UnderTheRecipientsOwnDesk_AndMailsEach()
    {
        var (anchor, noteId) = await SlotWithAliceAndBobAsync();
        var preview = await PreviewAsync(anchor, noteId);

        var result = await SendAsync(preview.Token);

        result.Should().Be(new NotifySendResult(NotifyStatus.Ok, Sent: 2, AlreadyNotified: 0));
        var stored = Stored();
        stored.Select(n => (n.UserId, n.CompanyId)).Should().Equal((W.Alice, W.Desk1), (W.Bob, W.Desk2));
        var eventKey = string.Create(CultureInfo.InvariantCulture, $"{AnnotationNotifyService.NoteSource}:v1:s{Sender}");
        stored.Should().OnlyContain(n => !n.IsRead && n.RelatedEntityId == noteId && n.RelatedEntityType == eventKey);
        _kit.Mail.Select(m => (m.To, m.RecipientUserId)).Should().BeEquivalentTo(new[]
        {
            ("u20@fnd01.test", W.Alice), ("u21@fnd01.test", W.Bob)
        });
    }

    [Fact]
    public async Task NoNotificationAndNoMail_CarriesTheAnnotationText()
    {
        Assign(W.AlhutMorning, W.Desk1, W.Alice);
        var anchor = H.Slot(ShiftsM1, W.AlhutMorning);
        var noteId = await NoteAsync(anchor, Secret + "-NOTE");
        await FreeTextAsync(anchor, Secret + "-FREE");

        (await SendAsync((await PreviewAsync(anchor, noteId)).Token)).Sent.Should().Be(2);   // about the note
        (await SendAsync((await PreviewAsync(anchor)).Token)).Sent.Should().Be(2);           // about the Free Text

        Stored().Should().HaveCount(4).And.OnlyContain(n =>
            !n.Title.Contains("SECRET", StringComparison.Ordinal) && !n.Message.Contains("SECRET", StringComparison.Ordinal));
        _kit.Mail.Should().HaveCount(4).And.OnlyContain(m =>
            !m.Subject.Contains("SECRET", StringComparison.Ordinal) && !m.Html.Contains("SECRET", StringComparison.Ordinal));
        _world.Db.AuditLogs.IgnoreQueryFilters().AsNoTracking().ToList().Should().OnlyContain(a =>
            !a.Description.Contains("SECRET", StringComparison.Ordinal) && !(a.Details ?? "").Contains("SECRET", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheNotification_NamesTheCalendarTheDateTheRowAndTheSender_AndLinksToTheReAuthorizingPage()
    {
        var (anchor, noteId) = await SlotWithAliceAndBobAsync();
        using (new CultureScope(CultureEn))
        {
            Edit(W.Alice, u => u.PreferredLanguage = CultureEn);
            Edit(W.Bob, u => u.PreferredLanguage = CultureEn);
            (await SendAsync((await PreviewAsync(anchor, noteId)).Token)).Sent.Should().Be(2);
        }

        var link = string.Create(CultureInfo.InvariantCulture, $"/Calendar/NoteLink?note={noteId}");
        foreach (var n in Stored())
        {
            n.Message.Should().Contain("User 51", "the sender is named");
            n.Message.Should().Contain("FND_ALHUT_MORNING-100", "the row (the shift type)");
            n.Message.Should().Contain("M1", "the calendar");
            n.Message.Should().Contain(W.D.ToString("D", CultureInfo.GetCultureInfo(CultureEn)), "the date");
            AnnotationNotifyService.DeepLinkFor(n.RelatedEntityType, n.RelatedEntityId).Should().Be(link);
        }
        _kit.Mail.Should().OnlyContain(m => m.Html.Contains(AnnotationNotifyTestKit.BaseUrl + link, StringComparison.Ordinal)
            && m.Html.Contains("User 51", StringComparison.Ordinal));
        // Ids only in the link: no scope key, no date, no target.
        _kit.Mail.Should().OnlyContain(m => !m.Html.Contains("scope=", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ADeepLink_IsBuiltOnlyFromANotificationOfThisKind()
    {
        AnnotationNotifyService.DeepLinkFor("CellNote:v3:s51", 7).Should().Be("/Calendar/NoteLink?note=7");
        AnnotationNotifyService.DeepLinkFor("FreeText:v12:s51", 9).Should().Be("/Calendar/NoteLink?freeText=9");
        AnnotationNotifyService.DeepLinkFor("TimeOffRequest", 9).Should().BeNull();
        AnnotationNotifyService.DeepLinkFor("CellNote:v3:s51", null).Should().BeNull();
        AnnotationNotifyService.DeepLinkFor("CellNote:v3:s51", 0).Should().BeNull();
        AnnotationNotifyService.DeepLinkFor(null, 7).Should().BeNull();
        await Task.CompletedTask;
    }

    // ---- one notification per recipient per event -------------------------------------------------------------------

    [Fact]
    public async Task Send_Twice_WithTheSameToken_NotifiesNobodyTwice()
    {
        var (anchor, noteId) = await SlotWithAliceAndBobAsync();
        var token = (await PreviewAsync(anchor, noteId)).Token;

        (await SendAsync(token)).Should().Be(new NotifySendResult(NotifyStatus.Ok, 2, 0));
        (await SendAsync(token)).Should().Be(new NotifySendResult(NotifyStatus.Ok, 0, 2), "a retry / double submit");
        // A new preview of the same, unchanged note is the same event too.
        (await SendAsync((await PreviewAsync(anchor, noteId)).Token)).Should().Be(new NotifySendResult(NotifyStatus.Ok, 0, 2));

        Stored().Should().HaveCount(2);
        _kit.Mail.Should().HaveCount(2);
    }

    [Fact]
    public async Task ARecipientWhoJoinsLater_IsNotifiedOnce_AndTheOthersNotAgain()
    {
        var (anchor, noteId) = await SlotWithAliceAndBobAsync();
        (await SendAsync((await PreviewAsync(anchor, noteId)).Token)).Sent.Should().Be(2);
        Assign(W.AlhutMorning, W.Desk1, W.PEmployee);

        (await SendAsync((await PreviewAsync(anchor, noteId)).Token)).Should().Be(new NotifySendResult(NotifyStatus.Ok, 1, 2));

        Stored().Select(n => n.UserId).Should().Equal(W.Alice, W.Bob, W.PEmployee);
    }

    [Fact]
    public async Task AnEditedNote_IsANewEvent()
    {
        var (anchor, noteId) = await SlotWithAliceAndBobAsync();
        (await SendAsync((await PreviewAsync(anchor, noteId)).Token)).Sent.Should().Be(2);
        (await Annotations().EditNoteAsync(noteId, "edited", 1, Sender)).Should().BeOfType<NoteResult.Saved>();
        _world.Db.ChangeTracker.Clear();

        (await SendAsync((await PreviewAsync(anchor, noteId)).Token)).Should().Be(new NotifySendResult(NotifyStatus.Ok, 2, 0));
        Stored().Should().HaveCount(4);
    }

    // ---- rate limit -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheLimiter_AllowsTwentySendsAnHourPerUser()
    {
        var limiter = _kit.Limiter;
        AnnotationNotifyRateLimiter.MaxSendsPerHour.Should().Be(20);
        for (var i = 0; i < 20; i++)
            limiter.TryAcquire(Sender).Should().BeTrue();
        limiter.TryAcquire(Sender).Should().BeFalse("the 21st send of the hour");
        limiter.TryAcquire(W.PMoleculeAdmin).Should().BeTrue("the limit is per user");

        _kit.Clock.Now = _kit.Clock.Now.AddMinutes(59);
        limiter.TryAcquire(Sender).Should().BeFalse();
        _kit.Clock.Now = _kit.Clock.Now.AddMinutes(1);
        limiter.TryAcquire(Sender).Should().BeTrue("the first send left the sliding hour");
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Send_OverTheLimit_IsRefused_AndSendsNothing()
    {
        var (anchor, noteId) = await SlotWithAliceAndBobAsync();
        var token = (await PreviewAsync(anchor, noteId)).Token;
        for (var i = 0; i < AnnotationNotifyRateLimiter.MaxSendsPerHour; i++)
            _kit.Limiter.TryAcquire(Sender);

        (await SendAsync(token)).Status.Should().Be(NotifyStatus.RateLimited);
        Stored().Should().BeEmpty();
        _kit.Mail.Should().BeEmpty();

        _kit.Clock.Now = _kit.Clock.Now.AddMinutes(61);
        (await SendAsync((await PreviewAsync(anchor, noteId)).Token)).Sent.Should().Be(2);
    }

    [Fact]
    public async Task ASendThatNotifiesNobodyNew_DoesNotCountAgainstTheLimit()
    {
        var (anchor, noteId) = await SlotWithAliceAndBobAsync();
        var token = (await PreviewAsync(anchor, noteId)).Token;
        (await SendAsync(token)).Sent.Should().Be(2);                    // 1 of 20
        for (var i = 0; i < 30; i++)
            (await SendAsync(token)).Status.Should().Be(NotifyStatus.Ok); // retries: nobody new
        for (var i = 0; i < AnnotationNotifyRateLimiter.MaxSendsPerHour - 1; i++)
            _kit.Limiter.TryAcquire(Sender).Should().BeTrue("only the one real send was counted");
        _kit.Limiter.TryAcquire(Sender).Should().BeFalse();
    }

    // ---- channels and preferences -----------------------------------------------------------------------------------

    [Fact]
    public async Task ARecipientWhoMutedCalendarMail_OrHasNoAddress_GetsTheInAppNotificationOnly()
    {
        var (anchor, noteId) = await SlotWithAliceAndBobAsync();
        _world.Db.NotificationCategoryMutes.Add(new NotificationCategoryMute
        {
            UserId = W.Alice, CompanyId = W.Desk1, Category = (int)NotificationCategory.CalendarEntry
        });
        _world.Db.SaveChanges();
        Edit(W.Bob, u => u.Email = "");

        (await SendAsync((await PreviewAsync(anchor, noteId)).Token)).Sent.Should().Be(2);

        Stored().Select(n => n.UserId).Should().Equal(W.Alice, W.Bob);
        _kit.Mail.Should().BeEmpty();
    }

    // ---- language: each recipient's own, never the sender's -----------------------------------------------------------

    [Fact]
    public async Task EachRecipient_IsWrittenToInTheirOwnLanguage_WithTheAuthorNamed()
    {
        string titleEn, titleHe;
        using (new CultureScope(CultureEn)) titleEn = _kit.Localizer["CalendarNotify_Title"].Value;
        using (new CultureScope(CultureHe)) titleHe = _kit.Localizer["CalendarNotify_Title"].Value;
        titleEn.Should().NotBe("CalendarNotify_Title", "the key exists in the English resources");
        titleHe.Should().NotBe(titleEn, "the key exists in the Hebrew resources");

        var (anchor, noteId) = await SlotWithAliceAndBobAsync();
        Assign(W.AlhutMorning, W.Desk1, W.PEmployee);
        Edit(W.Alice, u => u.PreferredLanguage = CultureEn);     // an English reader
        Edit(W.Bob, u => u.PreferredLanguage = CultureHe);       // a Hebrew reader
        // PEmployee has no learned language: the app's default (he-IL), not the sender's.

        using (new CultureScope(CultureHe))                      // a Hebrew writer...
            (await SendAsync((await PreviewAsync(anchor, noteId)).Token)).Sent.Should().Be(3);

        var stored = Stored().ToDictionary(n => n.UserId);
        stored[W.Alice].Title.Should().Be(titleEn, "a he-IL writer -> an en-US recipient reads English");
        stored[W.Alice].Message.Should().Contain("User 51");
        stored[W.Bob].Title.Should().Be(titleHe);
        stored[W.Bob].Message.Should().Contain("User 51");
        stored[W.PEmployee].Title.Should().Be(titleHe, "no learned language: the app default");

        var mail = _kit.Mail.ToDictionary(m => m.RecipientUserId);
        mail[W.Alice].Subject.Should().Be(titleEn);
        mail[W.Alice].Html.Should().Contain("dir='ltr'").And.Contain("User 51");
        mail[W.Alice].Html.Should().Contain(W.D.ToString("D", CultureInfo.GetCultureInfo(CultureEn)));
        mail[W.Bob].Subject.Should().Be(titleHe);
        mail[W.Bob].Html.Should().Contain("dir='rtl'").And.Contain("User 51");

        // ...and an English writer changes nothing for a Hebrew reader.
        _kit.Mail.Clear();
        (await Annotations().EditNoteAsync(noteId, "edited", 1, Sender)).Should().BeOfType<NoteResult.Saved>();
        _world.Db.ChangeTracker.Clear();
        using (new CultureScope(CultureEn))
            (await SendAsync((await PreviewAsync(anchor, noteId)).Token)).Sent.Should().Be(3);
        _kit.Mail.Single(m => m.RecipientUserId == W.Bob).Subject.Should().Be(titleHe);
        _kit.Mail.Single(m => m.RecipientUserId == W.Alice).Subject.Should().Be(titleEn);
        CultureInfo.CurrentUICulture.Name.Should().NotBe("xx", "the scope is restored");
    }

    // ---- hostile text ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task HostileNames_AreEncodedInTheMail_AndNeverReachAHeader()
    {
        const string hostile = "<img src=x onerror=alert(1)>\r\nBcc: evil@example.test\r\n\r\n<script>x</script>";
        Edit(Sender, u => u.DisplayName = hostile);
        var shiftType = _world.Db.ShiftTypes.Single(t => t.Id == W.AlhutMorning);
        shiftType.NameEn = "\"><svg onload=alert(2)>";
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
        var (anchor, noteId) = await SlotWithAliceAndBobAsync("<b>note</b>\r\nSubject: SECRET");

        (await SendAsync((await PreviewAsync(anchor, noteId)).Token)).Sent.Should().Be(2);

        foreach (var mail in _kit.Mail)
        {
            mail.Subject.Should().NotContainAny("\r", "\n", "Bcc", "evil@example.test", "<");
            mail.Html.Should().NotContainAny("<img", "<script", "<svg", "onerror=alert(1)>", "SECRET");
            mail.Html.Should().Contain("&lt;img src=x onerror=alert(1)&gt;");
            mail.Html.Should().Contain("&lt;svg onload=alert(2)&gt;");
            mail.To.Should().NotContain("evil");
        }
        _kit.Mail.Select(m => m.To).Should().BeEquivalentTo(new[] { "u20@fnd01.test", "u21@fnd01.test" });
        foreach (var n in Stored())
        {
            // In-app text is plain text (the page encodes it): no line break can forge a second line, no note text.
            n.Title.Should().NotContainAny("\r", "\n", "<");
            n.Message.Should().NotContainAny("\r", "\n", "SECRET");
            n.Message.Length.Should().BeLessThanOrEqualTo(1000);
            n.Title.Length.Should().BeLessThanOrEqualTo(500);
        }
    }

    // ---- audit --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ASend_IsAudited_WithIdsOnly()
    {
        var (anchor, noteId) = await SlotWithAliceAndBobAsync();

        (await SendAsync((await PreviewAsync(anchor, noteId)).Token)).Sent.Should().Be(2);

        var audit = _world.Db.AuditLogs.IgnoreQueryFilters().AsNoTracking().Single(a => a.Action == "CalendarAnnotationNotifySent");
        audit.UserId.Should().Be(Sender);
        audit.EntityType.Should().Be("CalendarCellNote");
        audit.EntityId.Should().Be(noteId);
        audit.Description.Should().Contain(anchor.Calendar.ScopeKey)
            .And.Contain(string.Create(CultureInfo.InvariantCulture, $"recipients={W.Alice},{W.Bob}"))
            .And.NotContain("User 20").And.NotContain("SECRET");
    }

    // ---- fix round 1 ------------------------------------------------------------------------------------------------------

    /// <summary>I-1: the validator accepts the row of an area-scoped shift type on a molecule's calendar, but the Shifts
    /// page reads no assignment of a type that has no molecule (ShiftCalendarQueries.AssignmentsForCalendar). The people
    /// of the whole area on that shift are not "people on this cell": the sender's page never shows them.</summary>
    [Theory]
    [InlineData(W.AreaShared)]
    [InlineData(W.AreaAlhut)]
    public async Task Preview_OfTheSlotOfAnAreaScopedType_NamesNobodyTheSendersCalendarDoesNotShow(int areaType)
    {
        // Gil (Desk2) is seeded on AreaShared on D; add people of this molecule, of another molecule and of another desk.
        Assign(areaType, W.Desk1, W.Alice);
        Assign(areaType, W.Desk3, W.Dan);
        Assign(areaType, W.Desk2, W.Bob, traineeId: W.PEmployee);
        var anchor = H.Slot(ShiftsM1, areaType);
        var noteId = await NoteAsync(anchor);

        foreach (var id in new int?[] { null, noteId })
        {
            var preview = await PreviewAsync(anchor, id);
            preview.Status.Should().Be(NotifyStatus.Ok, "the cell is a row of the calendar and holds a note");
            preview.Recipients.Should().BeEmpty("the calendar shows nobody on this cell");
            preview.CannotSee.Should().BeEmpty("no id and no name of a person the sender's page does not show");
            preview.Token.Should().BeNull();
        }
        Stored().Should().BeEmpty();
        _kit.Mail.Should().BeEmpty();
    }

    [Fact]
    public async Task Preview_OfAMoleculesOwnSlot_StillOffersThePeopleOfEveryDeskOfTheMolecule_AndNotAnotherTypesPeople()
    {
        Assign(W.AreaShared, W.Desk1, W.Hana);                  // an area type the same day: not this cell
        var (anchor, noteId) = await SlotWithAliceAndBobAsync();

        var preview = await PreviewAsync(anchor, noteId);

        Ids(preview.Recipients).Should().Equal(W.Alice, W.Bob);
        preview.CannotSee.Should().BeEmpty();
        (await SendAsync(preview.Token)).Sent.Should().Be(2);
        Stored().Select(n => n.UserId).Should().Equal(W.Alice, W.Bob);
    }

    private void SeedAuditedSends(int userId, int count, DateTimeOffset at, int desk = W.Desk1)
    {
        for (var i = 0; i < count; i++)
        {
            _world.Db.AuditLogs.Add(new AuditLog
            {
                CompanyId = desk, UserId = userId, UserEmail = "x@fnd01.test", UserDisplayName = "x",
                Action = AnnotationNotifyService.AuditAction, EntityType = "CalendarCellNote", EntityId = 1,
                Description = "seeded", Timestamp = at.UtcDateTime, IpAddress = "Unknown", UserAgent = "Unknown"
            });
        }
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
    }

    /// <summary>I-2 / M-2: the hourly limit is counted from the audit trail, so a restart (a new process: a new limiter,
    /// a new service, the same database) does not hand out twenty more sends.</summary>
    [Fact]
    public async Task TheTwentyFirstSendOfTheHour_IsRefused_AlsoAfterARestart()
    {
        var (anchor, noteId) = await SlotWithAliceAndBobAsync();
        var token = (await PreviewAsync(anchor, noteId)).Token;
        // Twenty sends of the last hour, audited under two desks (the sender switched desks in between).
        SeedAuditedSends(Sender, 12, _kit.Clock.Now.AddMinutes(-50));
        SeedAuditedSends(Sender, 8, _kit.Clock.Now.AddMinutes(-5), W.Desk2);
        SeedAuditedSends(W.PMoleculeAdmin, 30, _kit.Clock.Now.AddMinutes(-5));   // somebody else's sends

        var restarted = new AnnotationNotifyTestKit();          // nothing in memory
        restarted.Clock.Now = _kit.Clock.Now;
        using (var caller = _world.As(Sender))
            (await restarted.For(caller).SendAsync(token, Sender)).Status.Should().Be(NotifyStatus.RateLimited);
        Stored().Should().BeEmpty();
        restarted.Mail.Should().BeEmpty();

        // Eleven minutes later the twelve oldest have left the sliding hour.
        restarted.Clock.Now = restarted.Clock.Now.AddMinutes(11);
        using (var caller = _world.As(Sender))
        {
            var service = restarted.For(caller);
            (await service.SendAsync((await service.PreviewAsync(anchor, noteId, Sender)).Token, Sender)).Sent.Should().Be(2);
        }
    }

    [Fact]
    public async Task TwentyAuditedSendsOlderThanAnHour_DoNotCount()
    {
        var (anchor, noteId) = await SlotWithAliceAndBobAsync();
        SeedAuditedSends(Sender, 40, _kit.Clock.Now.AddMinutes(-61));

        (await SendAsync((await PreviewAsync(anchor, noteId)).Token)).Sent.Should().Be(2);
    }

    /// <summary>M-1: a failure for one recipient in the middle of a send does not lose the others, is audited with the
    /// ids actually served, and a retry serves only the one that failed.</summary>
    [Fact]
    public async Task AFailureForOneRecipient_StillServesTheOthers_IsAuditedWithThoseServed_AndARetryServesOnlyTheRest()
    {
        var (anchor, noteId) = await SlotWithAliceAndBobAsync();
        Assign(W.AlhutMorning, W.Desk1, W.PEmployee);
        var token = (await PreviewAsync(anchor, noteId)).Token;
        _kit.FailInAppFor = W.Bob;                              // the middle one of Alice, Bob, PEmployee

        (await SendAsync(token)).Should().Be(new NotifySendResult(NotifyStatus.Ok, 2, 0, Failed: 1));

        Stored().Select(n => n.UserId).Should().Equal(W.Alice, W.PEmployee);
        _kit.Mail.Select(m => m.RecipientUserId).Should().BeEquivalentTo(new[] { W.Alice, W.PEmployee });
        var audit = _world.Db.AuditLogs.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.Action == AnnotationNotifyService.AuditAction).ToList();
        audit.Should().ContainSingle().Which.Description.Should()
            .EndWith(string.Create(CultureInfo.InvariantCulture, $"recipients={W.Alice},{W.PEmployee}"));

        _kit.FailInAppFor = null;
        (await SendAsync(token)).Should().Be(new NotifySendResult(NotifyStatus.Ok, 1, 2), "the retry serves Bob only");
        Stored().Select(n => n.UserId).Should().Equal(W.Alice, W.Bob, W.PEmployee);
        _kit.Mail.Should().HaveCount(3);
        _world.Db.AuditLogs.IgnoreQueryFilters().AsNoTracking()
            .Count(a => a.Action == AnnotationNotifyService.AuditAction).Should().Be(2);
        _world.Db.Database.CurrentTransaction.Should().BeNull("the send's transaction is finished either way");
    }

    /// <summary>M-3: bidi and other format characters (Unicode category Cf) of a display name cannot reorder the sentence
    /// of the notification, the mail or the preview dialog.</summary>
    [Fact]
    public async Task FormatCharactersOfAName_AreDropped_FromThePreviewTheNotificationAndTheMail()
    {
        const string rlo = "\u202E", lri = "\u2066", pdi = "\u2069", rlm = "\u200F", zwsp = "\u200B", bom = "\uFEFF";
        Edit(Sender, u => u.DisplayName = "Eve" + rlo + "gpj.exe" + pdi);
        Edit(W.Alice, u => u.DisplayName = lri + "Ali" + zwsp + "ce" + rlm + bom);
        var (anchor, noteId) = await SlotWithAliceAndBobAsync();

        var preview = await PreviewAsync(anchor, noteId);
        preview.Recipients.Single(p => p.Id == W.Alice).Name.Should().Be("Alice");
        (await SendAsync(preview.Token)).Sent.Should().Be(2);

        var texts = Stored().SelectMany(n => new[] { n.Title, n.Message })
            .Concat(_kit.Mail.SelectMany(m => new[] { m.Subject, m.Html })).ToList();
        foreach (var text in texts)
            text.Where(ch => char.GetUnicodeCategory(ch) == UnicodeCategory.Format).Should().BeEmpty();
        Stored().First().Message.Should().Contain("Evegpj.exe");
        _kit.Mail.Single(m => m.RecipientUserId == W.Alice).Html.Should().Contain("<strong>Alice</strong>");
    }

    /// <summary>R140: a colleague's "look at this note" is not personally actionable: a recipient in Quiet mode gets the
    /// in-app notification and no mail; an Engaged recipient still gets both.</summary>
    [Fact]
    public async Task ARecipientInQuietMode_GetsTheInAppNotificationOnly()
    {
        var (anchor, noteId) = await SlotWithAliceAndBobAsync();
        await new ShiftManager.Services.NotificationPreferenceService(_world.Db, Microsoft.Extensions.Logging.Abstractions.NullLogger<ShiftManager.Services.NotificationPreferenceService>.Instance)
            .SetEngagementModeAsync(W.Alice, W.Desk1, EngagementMode.Quiet);
        _world.Db.ChangeTracker.Clear();

        (await SendAsync((await PreviewAsync(anchor, noteId)).Token)).Sent.Should().Be(2);

        Stored().Select(n => n.UserId).Should().Equal(W.Alice, W.Bob);
        _kit.Mail.Select(m => m.RecipientUserId).Should().Equal(W.Bob);
    }

    // ---- fix round 2 ------------------------------------------------------------------------------------------------------

    /// <summary>N-2: the notification service SWALLOWS a failed insert (it answers false) and leaves the failed row in
    /// the change tracker; the next save would then fail on it again. A trigger makes Bob's insert fail for real.</summary>
    [Fact]
    public async Task ASwallowedInsertFailure_DoesNotPoisonTheRecipientsAfterIt_AndIsReportedAsFailed()
    {
        var (anchor, noteId) = await SlotWithAliceAndBobAsync();
        Assign(W.AlhutMorning, W.Desk1, W.PEmployee);
        var token = (await PreviewAsync(anchor, noteId)).Token;
        _world.Db.Database.ExecuteSqlRaw(
            "CREATE TRIGGER leg04_fail_bob BEFORE INSERT ON UserNotifications WHEN NEW.UserId = 21 BEGIN SELECT RAISE(ABORT, 'leg04'); END;");

        var result = await SendAsync(token);

        result.Should().Be(new NotifySendResult(NotifyStatus.Ok, 2, 0, Failed: 1), "N-1: the failure is counted, not hidden");
        Stored().Select(n => n.UserId).Should().Equal(W.Alice, W.PEmployee);
        _world.Db.AuditLogs.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.Action == AnnotationNotifyService.AuditAction).Should().ContainSingle()
            .Which.Description.Should().EndWith(string.Create(CultureInfo.InvariantCulture, $"recipients={W.Alice},{W.PEmployee}"));
        _kit.Mail.Select(m => m.RecipientUserId).Should().BeEquivalentTo(new[] { W.Alice, W.PEmployee });

        _world.Db.Database.ExecuteSqlRaw("DROP TRIGGER leg04_fail_bob;");
        (await SendAsync(token)).Should().Be(new NotifySendResult(NotifyStatus.Ok, 1, 2));
    }

    [Fact]
    public async Task WhenEveryRecipientFails_NothingIsSent_AndAllAreCountedAsFailed()
    {
        var (anchor, noteId) = await SlotWithAliceAndBobAsync();
        var token = (await PreviewAsync(anchor, noteId)).Token;
        _world.Db.Database.ExecuteSqlRaw(
            "CREATE TRIGGER leg04_fail_all BEFORE INSERT ON UserNotifications BEGIN SELECT RAISE(ABORT, 'leg04'); END;");

        (await SendAsync(token)).Should().Be(new NotifySendResult(NotifyStatus.Ok, 0, 0, Failed: 2));

        Stored().Should().BeEmpty();
        _kit.Mail.Should().BeEmpty();
    }

    /// <summary>N-3: the mail queue is in memory. A mail is handed over only after the rows and the audit row are
    /// committed, so a failed commit cannot leave mails without notifications.</summary>
    [Fact]
    public async Task Mail_IsHandedOverOnlyAfterTheSendIsCommitted()
    {
        var (anchor, noteId) = await SlotWithAliceAndBobAsync();

        (await SendAsync((await PreviewAsync(anchor, noteId)).Token)).Sent.Should().Be(2);

        _kit.Mail.Should().HaveCount(2);
        _kit.MailHandedOverInsideATransaction.Should().BeFalse();
    }

    // ---- helpers ------------------------------------------------------------------------------------------------------

    private static byte[] FromBase64Url(string value)
    {
        var s = value.Replace('-', '+').Replace('_', '/');
        s = s.PadRight(s.Length + (4 - s.Length % 4) % 4, '=');
        return Convert.FromBase64String(s);
    }

    private static string ToBase64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
