using System.Data;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Projects;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;

namespace XFlow.Crm.Infrastructure.Projects;

/// <summary>
/// Meetings and training sessions of deployment projects: schedule, attendees (staff + the customer's contacts), minutes / training
/// content and attendance, cancellation. Staff visibility follows <see cref="ProjectService.StaffAccessFilter"/> (ALL scope, PM or
/// member); editing needs projects.manage or being the project manager. Portal users only ever see customer-visible meetings of
/// their own company, without internal fields. Completed trainings form the customer's training history.
/// </summary>
public sealed partial class ProjectMeetingService
{
    public const string EntityType = "PROJECT_MEETING";
    private const int MaxAttendees = 200, MaxMinutes = 50_000;

    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly IEventPublisher _events;
    private readonly IServiceProvider _sp;
    private readonly IClock _clock;
    private readonly ILogger<ProjectMeetingService> _log;

    public ProjectMeetingService(IDbConnectionFactory db, ICurrentUser user, IAuditWriter audit, IEventPublisher events, IServiceProvider sp, IClock clock,
        ILogger<ProjectMeetingService> log)
    { _db = db; _user = user; _audit = audit; _events = events; _sp = sp; _clock = clock; _log = log; }

    private bool IsCustomer => _user.CustomerId is not null;
    private INotificationWriter? Notifier => _sp.GetService<INotificationWriter>();

    private sealed record ProjectRef(long Id, long CustomerId, long? PmId, string Code, string Name, string Status);

    // ------------------------------------------------------------------ access
    /// <summary>Same rule as ProjectService: portal users see their own company's projects (404 otherwise); staff need ALL scope,
    /// to be the PM or a member (403 otherwise).</summary>
    private async Task<ProjectRef> LoadProjectAsync(SqlConnection c, long projectId, IDbTransaction? tx = null)
    {
        var p = await c.QuerySingleOrDefaultAsync<ProjectRef>(
            "SELECT Id, CustomerId, ProjectManagerId AS PmId, Code, Name, Status FROM prj.Projects WHERE Id=@projectId AND IsDeleted=0", new { projectId }, tx)
            ?? throw new NotFoundException("Project", projectId);
        if (IsCustomer)
        {
            if (p.CustomerId != _user.CustomerId) throw new NotFoundException("Project", projectId);
            return p;
        }
        var (sql, prm) = ProjectService.StaffAccessFilter(_user, "p");
        prm.Add("projectId", projectId);
        var ok = await c.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM prj.Projects p WHERE p.Id=@projectId AND {sql}", prm, tx);
        if (ok == 0) throw new ForbiddenException("You are not a member of this project.");
        return p;
    }

    private async Task<ProjectRef> LoadForStaffAsync(SqlConnection c, long projectId, bool edit, IDbTransaction? tx = null)
    {
        if (IsCustomer) throw new ForbiddenException();
        var p = await LoadProjectAsync(c, projectId, tx);
        if (edit && !(_user.Has(ProjectPermissions.Manage) || (p.PmId is not null && p.PmId == _user.UserId)))
            throw new ForbiddenException("Chỉ quản lý dự án được sắp xếp lịch họp / Only project managers can manage meetings.");
        return p;
    }

    // ------------------------------------------------------------------ queries (staff)
    private const string SelectMeeting = @"
SELECT m.Id, m.ProjectId, m.MeetingType, m.Title, m.Agenda, m.StartAt, m.EndAt, m.Location, m.OnlineUrl, m.Status, m.IsCustomerVisible, m.Minutes,
       m.MinutesFileId, f.FileName AS MinutesFileName, m.CompletedAt, cu.FullName AS CompletedByName, m.CancelReason, m.CancelledAt,
       xu.FullName AS CancelledByName, m.CreatedAt, cr.FullName AS CreatedByName,
       CONVERT(VARCHAR(50), CAST(m.RowVersion AS VARBINARY(8)), 2) AS RowVersion
FROM prj.ProjectMeetings m
LEFT JOIN core.Files f ON f.Id = m.MinutesFileId AND f.IsDeleted = 0
LEFT JOIN sec.Users cu ON cu.Id = m.CompletedBy LEFT JOIN sec.Users xu ON xu.Id = m.CancelledBy LEFT JOIN sec.Users cr ON cr.Id = m.CreatedBy";

    public async Task<IReadOnlyList<ProjectMeetingDto>> ListAsync(long projectId, MeetingListQuery q, CancellationToken ct = default)
    {
        Validate(q.Type is null || ProjectMeetingTypes.All.Contains(q.Type), "type", "Invalid meeting type.");
        Validate(q.Status is null || ProjectMeetingStatuses.All.Contains(q.Status), "status", "Invalid meeting status.");
        Validate(q.From is null || q.To is null || q.From.Value.Date <= q.To.Value.Date, "to", "The end date must not be before the start date.");
        await using var c = await _db.OpenAsync(ct);
        await LoadForStaffAsync(c, projectId, edit: false);
        var p = new DynamicParameters(new { projectId });
        var where = new List<string> { "m.ProjectId = @projectId", "m.IsDeleted = 0" };
        if (q.Type is not null) { where.Add("m.MeetingType = @type"); p.Add("type", q.Type); }
        if (q.Status is not null) { where.Add("m.Status = @status"); p.Add("status", q.Status); }
        if (q.From is not null) { where.Add("m.StartAt >= @from"); p.Add("from", VietnamTime.StartOfDayUtc(q.From.Value.Date)); }
        if (q.To is not null) { where.Add("m.StartAt < @to"); p.Add("to", VietnamTime.StartOfDayUtc(q.To.Value.Date.AddDays(1))); }
        var rows = (await c.QueryAsync<ProjectMeetingDto>(new CommandDefinition(
            $"{SelectMeeting} WHERE {string.Join(" AND ", where)} ORDER BY m.StartAt DESC, m.Id DESC OFFSET 0 ROWS FETCH NEXT 500 ROWS ONLY", p, cancellationToken: ct))).ToList();
        await AttachAttendeesAsync(c, rows, ct);
        return rows;
    }

    public async Task<ProjectMeetingDto> GetAsync(long projectId, long meetingId, CancellationToken ct = default)
    {
        await using var c = await _db.OpenAsync(ct);
        await LoadForStaffAsync(c, projectId, edit: false);
        return await ReadAsync(c, projectId, meetingId, ct);
    }

    private async Task<ProjectMeetingDto> ReadAsync(SqlConnection c, long projectId, long meetingId, CancellationToken ct)
    {
        var m = await c.QuerySingleOrDefaultAsync<ProjectMeetingDto>(new CommandDefinition(
            $"{SelectMeeting} WHERE m.Id=@meetingId AND m.ProjectId=@projectId AND m.IsDeleted=0", new { meetingId, projectId }, cancellationToken: ct))
            ?? throw new NotFoundException("Meeting", meetingId);
        await AttachAttendeesAsync(c, new[] { m }, ct);
        return m;
    }

    private static async Task<List<MeetingAttendeeDto>> LoadAttendeesAsync(SqlConnection c, IReadOnlyCollection<long> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return new();
        return (await c.QueryAsync<MeetingAttendeeDto>(new CommandDefinition(@"
SELECT a.MeetingId, a.UserId, a.ContactId, COALESCE(u.FullName, ct.FullName) AS FullName, COALESCE(u.Email, ct.Email) AS Email,
       COALESCE(u.Title, ct.Title) AS Title, a.Attended
FROM prj.ProjectMeetingAttendees a LEFT JOIN sec.Users u ON u.Id = a.UserId LEFT JOIN crm.Contacts ct ON ct.Id = a.ContactId
WHERE a.MeetingId IN @ids ORDER BY a.MeetingId, COALESCE(u.FullName, ct.FullName)", new { ids }, cancellationToken: ct))).ToList();
    }

    private static async Task AttachAttendeesAsync(SqlConnection c, IReadOnlyCollection<ProjectMeetingDto> rows, CancellationToken ct)
    {
        foreach (var r in rows) r.RowVersion = ProjectService.HexToBase64(r.RowVersion);
        var all = await LoadAttendeesAsync(c, rows.Select(r => r.Id).ToList(), ct);
        var byMeeting = all.ToLookup(a => a.MeetingId);
        foreach (var r in rows)
        {
            r.StaffAttendees = byMeeting[r.Id].Where(a => a.UserId is not null).ToList();
            r.CustomerAttendees = byMeeting[r.Id].Where(a => a.ContactId is not null).ToList();
        }
    }

    // ------------------------------------------------------------------ commands
    public async Task<long> CreateAsync(long projectId, UpsertMeetingRequest r, CancellationToken ct = default)
    {
        var input = Normalize(r);
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var p = await LoadForStaffAsync(c, projectId, edit: true, tx);
        Validate(p.Status is not ("COMPLETED" or "CANCELLED"), "projectId", "Meetings cannot be scheduled on a completed or cancelled project.");
        await ValidateAttendeesAsync(c, tx, p, input);
        await EnsureNoDuplicateAsync(c, tx, projectId, null, input);
        var id = await c.ExecuteScalarAsync<long>(@"
INSERT INTO prj.ProjectMeetings (ProjectId, MeetingType, Title, Agenda, StartAt, EndAt, Location, OnlineUrl, IsCustomerVisible, CreatedBy)
OUTPUT INSERTED.Id VALUES (@projectId, @MeetingType, @Title, @Agenda, @StartAt, @EndAt, @Location, @OnlineUrl, @IsCustomerVisible, @uid)",
            new { projectId, input.MeetingType, input.Title, input.Agenda, input.StartAt, input.EndAt, input.Location, input.OnlineUrl, input.IsCustomerVisible, uid = _user.UserId }, tx);
        await InsertAttendeesAsync(c, tx, id, input.StaffUserIds, input.ContactIds);
        await _audit.WriteAsync(c, tx, "CREATE", EntityType, id, null, Snapshot(projectId, input), ct);
        await _events.PublishAsync(c, tx, new DomainEventMessage(ProjectMeetingEvents.Scheduled, "PROJECT", projectId, new
        {
            projectId, meetingId = id, meetingType = input.MeetingType, title = input.Title, startAt = input.StartAt, endAt = input.EndAt,
            customerId = p.CustomerId, input.IsCustomerVisible
        }), ct);
        await NotifyAsync(c, tx, p, id, input.StaffUserIds, ProjectMeetingNotifications.Scheduled, input, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("{Type} {MeetingId} scheduled on project {ProjectCode} at {StartAt:o}", input.MeetingType, id, p.Code, input.StartAt);
        return id;
    }

    public async Task UpdateAsync(long projectId, long meetingId, UpsertMeetingRequest r, CancellationToken ct = default)
    {
        Validate(!string.IsNullOrWhiteSpace(r.RowVersion), "rowVersion", "rowVersion is required.");
        var input = Normalize(r);
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var p = await LoadForStaffAsync(c, projectId, edit: true, tx);
        var old = await LoadRowAsync(c, tx, projectId, meetingId);
        if (old.Status != ProjectMeetingStatuses.Scheduled)
            throw new BusinessRuleException("meeting_not_scheduled", "Only scheduled meetings can be changed.");
        await ValidateAttendeesAsync(c, tx, p, input);
        await EnsureNoDuplicateAsync(c, tx, projectId, meetingId, input);
        var n = await c.ExecuteAsync(@"
UPDATE prj.ProjectMeetings SET MeetingType=@MeetingType, Title=@Title, Agenda=@Agenda, StartAt=@StartAt, EndAt=@EndAt, Location=@Location,
       OnlineUrl=@OnlineUrl, IsCustomerVisible=@IsCustomerVisible, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid
WHERE Id=@meetingId AND ProjectId=@projectId AND IsDeleted=0 AND Status='SCHEDULED' AND RowVersion=@rv",
            new
            {
                meetingId, projectId, input.MeetingType, input.Title, input.Agenda, input.StartAt, input.EndAt, input.Location, input.OnlineUrl,
                input.IsCustomerVisible, uid = _user.UserId, rv = ProjectService.Base64ToBytes(r.RowVersion!)
            }, tx);
        if (n == 0) throw new ConflictException("The meeting was modified by someone else. Reload and try again.");

        var oldStaff = (await c.QueryAsync<long>("SELECT UserId FROM prj.ProjectMeetingAttendees WHERE MeetingId=@meetingId AND UserId IS NOT NULL", new { meetingId }, tx)).ToHashSet();
        await c.ExecuteAsync("DELETE FROM prj.ProjectMeetingAttendees WHERE MeetingId=@meetingId", new { meetingId }, tx);
        await InsertAttendeesAsync(c, tx, meetingId, input.StaffUserIds, input.ContactIds);

        var rescheduled = old.StartAt != input.StartAt || old.EndAt != input.EndAt || old.Location != input.Location || old.OnlineUrl != input.OnlineUrl;
        var added = input.StaffUserIds.Where(u => !oldStaff.Contains(u)).ToList();
        var kept = input.StaffUserIds.Where(oldStaff.Contains).ToList();
        var removed = oldStaff.Where(u => !input.StaffUserIds.Contains(u)).ToList();
        await NotifyAsync(c, tx, p, meetingId, added, ProjectMeetingNotifications.Scheduled, input, ct);
        if (rescheduled) await NotifyAsync(c, tx, p, meetingId, kept, ProjectMeetingNotifications.Rescheduled, input, ct);
        await NotifyAsync(c, tx, p, meetingId, removed, ProjectMeetingNotifications.Cancelled, input, ct,
            "Bạn không còn trong danh sách tham dự / You were removed from the attendees.");
        await _audit.WriteAsync(c, tx, "UPDATE", EntityType, meetingId,
            new { old.Title, old.StartAt, old.EndAt, old.Location, old.OnlineUrl, staffUserIds = oldStaff }, Snapshot(projectId, input), ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Meeting {MeetingId} of project {ProjectCode} updated (rescheduled: {Rescheduled})", meetingId, p.Code, rescheduled);
    }

    public async Task CompleteAsync(long projectId, long meetingId, CompleteMeetingRequest r, CancellationToken ct = default)
    {
        var minutes = r.Minutes?.Trim();
        Validate(!string.IsNullOrEmpty(minutes), "minutes", "Minutes are required to complete a meeting.");
        Validate(minutes!.Length <= MaxMinutes, "minutes", $"Minutes must not exceed {MaxMinutes} characters.");
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var p = await LoadForStaffAsync(c, projectId, edit: true, tx);
        var m = await LoadRowAsync(c, tx, projectId, meetingId);
        if (m.Status != ProjectMeetingStatuses.Scheduled)
            throw new BusinessRuleException("meeting_not_scheduled", "Only scheduled meetings can be completed.");
        if (m.StartAt > _clock.UtcNow)
            throw new BusinessRuleException("meeting_not_started", "A meeting can only be completed once it has started.");
        if (r.MinutesFileId is not null)
        {
            var file = await c.QuerySingleOrDefaultAsync<(long Id, string ScanStatus)?>(
                "SELECT Id, ScanStatus FROM core.Files WHERE Id=@id AND EntityType=@et AND EntityId=@meetingId AND IsDeleted=0",
                new { id = r.MinutesFileId, et = EntityType, meetingId }, tx);
            if (file is null) throw ValidationException.For("minutesFileId", "The minutes file must be uploaded to this meeting.");
            if (file.Value.ScanStatus == "INFECTED") throw new BusinessRuleException("file_infected", "The minutes file is infected.");
        }
        var attendees = (await c.QueryAsync<(long? UserId, long? ContactId)>(
            "SELECT UserId, ContactId FROM prj.ProjectMeetingAttendees WHERE MeetingId=@meetingId", new { meetingId }, tx)).ToList();
        var staff = attendees.Where(a => a.UserId is not null).Select(a => a.UserId!.Value).ToHashSet();
        var contacts = attendees.Where(a => a.ContactId is not null).Select(a => a.ContactId!.Value).ToHashSet();
        if (m.MeetingType == ProjectMeetingTypes.Training && contacts.Count > 0 && r.AttendedContactIds is null)
            throw ValidationException.For("attendedContactIds", "Record which customer attendees attended the training.");
        Validate(r.AttendedUserIds is null || r.AttendedUserIds.All(staff.Contains), "attendedUserIds", "Attendance can only be recorded for invited staff.");
        Validate(r.AttendedContactIds is null || r.AttendedContactIds.All(contacts.Contains), "attendedContactIds", "Attendance can only be recorded for invited customer attendees.");

        var n = await c.ExecuteAsync(@"
UPDATE prj.ProjectMeetings SET Status='DONE', Minutes=@minutes, MinutesFileId=@MinutesFileId, CompletedAt=SYSUTCDATETIME(), CompletedBy=@uid,
       UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid
WHERE Id=@meetingId AND Status='SCHEDULED' AND (@rv IS NULL OR RowVersion=@rv)",
            new { meetingId, minutes, r.MinutesFileId, uid = _user.UserId, rv = RowVersionOrNull(r.RowVersion) }, tx);
        if (n == 0) throw new ConflictException("The meeting was modified by someone else. Reload and try again.");
        if (r.AttendedUserIds is not null)
            await c.ExecuteAsync("UPDATE prj.ProjectMeetingAttendees SET Attended = CASE WHEN UserId IN @ids THEN 1 ELSE 0 END WHERE MeetingId=@meetingId AND UserId IS NOT NULL",
                new { meetingId, ids = r.AttendedUserIds.Append(-1L).ToArray() }, tx);
        if (r.AttendedContactIds is not null)
            await c.ExecuteAsync("UPDATE prj.ProjectMeetingAttendees SET Attended = CASE WHEN ContactId IN @ids THEN 1 ELSE 0 END WHERE MeetingId=@meetingId AND ContactId IS NOT NULL",
                new { meetingId, ids = r.AttendedContactIds.Append(-1L).ToArray() }, tx);
        await _audit.WriteAsync(c, tx, "COMPLETE", EntityType, meetingId, new { m.Status },
            new { Status = ProjectMeetingStatuses.Done, minutesLength = minutes.Length, r.MinutesFileId, r.AttendedUserIds, r.AttendedContactIds }, ct);
        await _events.PublishAsync(c, tx, new DomainEventMessage(ProjectMeetingEvents.Completed, "PROJECT", projectId, new
        {
            projectId, meetingId, meetingType = m.MeetingType, title = m.Title, customerId = p.CustomerId,
            attendedContacts = r.AttendedContactIds?.Distinct().Count(), invitedContacts = contacts.Count
        }), ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("{Type} {MeetingId} of project {ProjectCode} completed", m.MeetingType, meetingId, p.Code);
    }

    public async Task CancelAsync(long projectId, long meetingId, CancelMeetingRequest r, CancellationToken ct = default)
    {
        var reason = r.Reason?.Trim();
        Validate(!string.IsNullOrEmpty(reason), "reason", "A cancellation reason is required.");
        Validate(reason!.Length <= 1000, "reason", "The reason must not exceed 1000 characters.");
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var p = await LoadForStaffAsync(c, projectId, edit: true, tx);
        var m = await LoadRowAsync(c, tx, projectId, meetingId);
        if (m.Status != ProjectMeetingStatuses.Scheduled)
            throw new BusinessRuleException("meeting_not_scheduled", "Only scheduled meetings can be cancelled.");
        var n = await c.ExecuteAsync(@"
UPDATE prj.ProjectMeetings SET Status='CANCELLED', CancelReason=@reason, CancelledAt=SYSUTCDATETIME(), CancelledBy=@uid, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid
WHERE Id=@meetingId AND Status='SCHEDULED' AND (@rv IS NULL OR RowVersion=@rv)", new { meetingId, reason, uid = _user.UserId, rv = RowVersionOrNull(r.RowVersion) }, tx);
        if (n == 0) throw new ConflictException("The meeting was modified by someone else. Reload and try again.");
        var staff = (await c.QueryAsync<long>("SELECT UserId FROM prj.ProjectMeetingAttendees WHERE MeetingId=@meetingId AND UserId IS NOT NULL", new { meetingId }, tx)).ToList();
        await NotifyAsync(c, tx, p, meetingId, staff, ProjectMeetingNotifications.Cancelled,
            new MeetingInput(m.MeetingType, m.Title, null, m.StartAt, m.EndAt, m.Location, m.OnlineUrl, false, Array.Empty<long>(), Array.Empty<long>()), ct,
            $"Lý do / Reason: {reason}");
        await _audit.WriteAsync(c, tx, "CANCEL", EntityType, meetingId, new { m.Status }, new { Status = ProjectMeetingStatuses.Cancelled, reason }, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Meeting {MeetingId} of project {ProjectCode} cancelled", meetingId, p.Code);
    }

    // ------------------------------------------------------------------ portal
    private const string SelectPortal = @"
SELECT m.Id, m.ProjectId, p.Code AS ProjectCode, p.Name AS ProjectName, m.MeetingType, m.Title, m.Agenda, m.StartAt, m.EndAt, m.Location, m.OnlineUrl,
       m.Status, CASE WHEN m.Status = 'DONE' THEN m.Minutes END AS Minutes,
       CASE WHEN m.Status = 'DONE' THEN f.Id END AS MinutesFileId, CASE WHEN m.Status = 'DONE' THEN f.FileName END AS MinutesFileName
FROM prj.ProjectMeetings m JOIN prj.Projects p ON p.Id = m.ProjectId
LEFT JOIN core.Files f ON f.Id = m.MinutesFileId AND f.IsDeleted = 0 AND f.IsCustomerVisible = 1 AND f.ScanStatus <> 'INFECTED'";

    private long RequireCustomer() =>
        _user.CustomerId is { } id && _user.Has(ProjectPermissions.PortalAccess) ? id
            : throw new ForbiddenException("Chỉ dành cho tài khoản khách hàng / Customer portal accounts only.");

    /// <summary>Customer-visible meetings and trainings of one project of the portal user's company (404 for another company's project).</summary>
    public async Task<IReadOnlyList<PortalMeetingDto>> ListForPortalAsync(long projectId, CancellationToken ct = default)
    {
        var customerId = RequireCustomer();
        await using var c = await _db.OpenAsync(ct);
        await LoadProjectAsync(c, projectId);
        var rows = (await c.QueryAsync<PortalMeetingDto>(new CommandDefinition($@"{SelectPortal}
WHERE m.ProjectId=@projectId AND p.CustomerId=@customerId AND m.IsDeleted=0 AND m.IsCustomerVisible=1
ORDER BY m.StartAt DESC, m.Id DESC OFFSET 0 ROWS FETCH NEXT 500 ROWS ONLY", new { projectId, customerId }, cancellationToken: ct))).ToList();
        await AttachPortalAttendeesAsync(c, rows, ct);
        return rows;
    }

    /// <summary>Upcoming (not yet ended) scheduled customer-visible meetings and trainings across the company's active projects.</summary>
    public async Task<IReadOnlyList<PortalMeetingDto>> UpcomingForPortalAsync(int take = 10, CancellationToken ct = default)
    {
        var customerId = RequireCustomer();
        await using var c = await _db.OpenAsync(ct);
        var rows = (await c.QueryAsync<PortalMeetingDto>(new CommandDefinition($@"{SelectPortal}
WHERE p.CustomerId=@customerId AND p.IsDeleted=0 AND p.Status <> 'CANCELLED' AND m.IsDeleted=0 AND m.IsCustomerVisible=1
  AND m.Status='SCHEDULED' AND m.EndAt >= @now
ORDER BY m.StartAt, m.Id OFFSET 0 ROWS FETCH NEXT @take ROWS ONLY", new { customerId, now = _clock.UtcNow, take = Math.Clamp(take, 1, 50) }, cancellationToken: ct))).ToList();
        await AttachPortalAttendeesAsync(c, rows, ct);
        return rows;
    }

    private static async Task AttachPortalAttendeesAsync(SqlConnection c, IReadOnlyCollection<PortalMeetingDto> rows, CancellationToken ct)
    {
        var byMeeting = (await LoadAttendeesAsync(c, rows.Select(r => r.Id).ToList(), ct)).ToLookup(a => a.MeetingId);
        foreach (var r in rows)
        {
            r.StaffAttendees = byMeeting[r.Id].Where(a => a.UserId is not null).Select(a => a.FullName).ToList();
            r.CustomerAttendees = byMeeting[r.Id].Where(a => a.ContactId is not null).Select(a => a.FullName).ToList();
        }
    }

    // ------------------------------------------------------------------ customer training history
    /// <summary>Completed training sessions across the customer's projects. The customer must be inside the caller's data scope (404 otherwise).</summary>
    public async Task<IReadOnlyList<CustomerTrainingDto>> TrainingHistoryAsync(long customerId, CancellationToken ct = default)
    {
        if (IsCustomer) throw new ForbiddenException();
        await using var c = await _db.OpenAsync(ct);
        var (scope, prm) = DataScopeFilter.For(_user, "c.OwnerUserId");
        prm.Add("customerId", customerId);
        if (await c.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(*) FROM crm.Customers c WHERE c.Id=@customerId AND c.IsDeleted=0 AND {scope}", prm, cancellationToken: ct)) == 0)
            throw new NotFoundException("Customer", customerId);
        var rows = (await c.QueryAsync<CustomerTrainingDto>(new CommandDefinition(@"
SELECT m.Id, m.ProjectId, p.Code AS ProjectCode, p.Name AS ProjectName, m.Title, m.StartAt, m.EndAt, m.Location, m.Minutes,
       f.Id AS MinutesFileId, f.FileName AS MinutesFileName, m.CompletedAt
FROM prj.ProjectMeetings m JOIN prj.Projects p ON p.Id = m.ProjectId
LEFT JOIN core.Files f ON f.Id = m.MinutesFileId AND f.IsDeleted = 0
WHERE p.CustomerId=@customerId AND p.IsDeleted=0 AND m.IsDeleted=0 AND m.MeetingType='TRAINING' AND m.Status='DONE'
ORDER BY m.StartAt DESC, m.Id DESC OFFSET 0 ROWS FETCH NEXT 500 ROWS ONLY", new { customerId }, cancellationToken: ct))).ToList();
        var byMeeting = (await LoadAttendeesAsync(c, rows.Select(r => r.Id).ToList(), ct)).ToLookup(a => a.MeetingId);
        foreach (var r in rows)
        {
            r.Trainers = byMeeting[r.Id].Where(a => a.UserId is not null).ToList();
            r.Trainees = byMeeting[r.Id].Where(a => a.ContactId is not null).ToList();
        }
        return rows;
    }

    // ------------------------------------------------------------------ helpers
    private sealed record MeetingInput(string MeetingType, string Title, string? Agenda, DateTime StartAt, DateTime EndAt, string? Location, string? OnlineUrl,
        bool IsCustomerVisible, long[] StaffUserIds, long[] ContactIds);

    private sealed record MeetingRow(long Id, string MeetingType, string Title, DateTime StartAt, DateTime EndAt, string? Location, string? OnlineUrl, string Status);

    private static async Task<MeetingRow> LoadRowAsync(SqlConnection c, IDbTransaction tx, long projectId, long meetingId) =>
        await c.QuerySingleOrDefaultAsync<MeetingRow>(@"SELECT Id, MeetingType, Title, StartAt, EndAt, Location, OnlineUrl, Status
FROM prj.ProjectMeetings WITH (UPDLOCK) WHERE Id=@meetingId AND ProjectId=@projectId AND IsDeleted=0", new { meetingId, projectId }, tx)
        ?? throw new NotFoundException("Meeting", meetingId);

    private static DateTime Utc(DateTime d) => d.Kind == DateTimeKind.Local ? d.ToUniversalTime() : DateTime.SpecifyKind(d, DateTimeKind.Unspecified);

    private static DateTime TrimSeconds(DateTime d) => new(d.Year, d.Month, d.Day, d.Hour, d.Minute, d.Second, DateTimeKind.Unspecified);

    private static MeetingInput Normalize(UpsertMeetingRequest r)
    {
        var type = r.MeetingType?.Trim().ToUpperInvariant() ?? "";
        Validate(ProjectMeetingTypes.All.Contains(type), "meetingType", "Meeting type must be MEETING or TRAINING.");
        var title = r.Title?.Trim() ?? "";
        Validate(title.Length is > 0 and <= 300, "title", "Title is required (max 300 characters).");
        var agenda = string.IsNullOrWhiteSpace(r.Agenda) ? null : r.Agenda.Trim();
        Validate(agenda is null || agenda.Length <= 4000, "agenda", "Agenda must not exceed 4000 characters.");
        Validate(r.StartAt != default, "startAt", "Start time is required.");
        Validate(r.EndAt != default, "endAt", "End time is required.");
        var start = TrimSeconds(Utc(r.StartAt));
        var end = TrimSeconds(Utc(r.EndAt));
        Validate(end > start, "endAt", "The end time must be after the start time.");
        var location = string.IsNullOrWhiteSpace(r.Location) ? null : r.Location.Trim();
        var link = string.IsNullOrWhiteSpace(r.OnlineUrl) ? null : r.OnlineUrl.Trim();
        Validate(location is not null || link is not null, "location", "A location or an online meeting link is required.");
        Validate(location is null || location.Length <= 300, "location", "Location must not exceed 300 characters.");
        Validate(link is null || link.Length <= 1000, "onlineUrl", "The link must not exceed 1000 characters.");
        Validate(ProjectMeetingRules.IsValidLink(link), "onlineUrl", "The online meeting link must be an http(s) URL.");
        var staff = (r.StaffUserIds ?? Array.Empty<long>()).Distinct().ToArray();
        var contacts = (r.ContactIds ?? Array.Empty<long>()).Distinct().ToArray();
        Validate(staff.Length + contacts.Length <= MaxAttendees, "staffUserIds", $"At most {MaxAttendees} attendees.");
        return new MeetingInput(type, title, agenda, start, end, location, link, r.IsCustomerVisible, staff, contacts);
    }

    private static async Task ValidateAttendeesAsync(SqlConnection c, IDbTransaction tx, ProjectRef p, MeetingInput m)
    {
        if (m.StaffUserIds.Length > 0)
        {
            var ok = await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sec.Users WHERE Id IN @ids AND UserType='STAFF' AND IsActive=1 AND IsDeleted=0",
                new { ids = m.StaffUserIds }, tx);
            if (ok != m.StaffUserIds.Length) throw ValidationException.For("staffUserIds", "Every staff attendee must be an active staff user.");
        }
        if (m.ContactIds.Length > 0)
        {
            var ok = await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM crm.Contacts WHERE Id IN @ids AND CustomerId=@customerId AND IsDeleted=0",
                new { ids = m.ContactIds, customerId = p.CustomerId }, tx);
            if (ok != m.ContactIds.Length) throw ValidationException.For("contactIds", "Customer attendees must be contacts of the project's customer.");
        }
    }

    /// <summary>A scheduled or held meeting of the same type and title whose time overlaps is a duplicate.</summary>
    private static async Task EnsureNoDuplicateAsync(SqlConnection c, IDbTransaction tx, long projectId, long? meetingId, MeetingInput m)
    {
        var dup = await c.ExecuteScalarAsync<long?>(@"
SELECT TOP 1 Id FROM prj.ProjectMeetings WITH (UPDLOCK, HOLDLOCK)
WHERE ProjectId=@projectId AND IsDeleted=0 AND Status <> 'CANCELLED' AND MeetingType=@MeetingType AND Title=@Title
  AND StartAt < @EndAt AND @StartAt < EndAt AND (@meetingId IS NULL OR Id <> @meetingId)",
            new { projectId, meetingId, m.MeetingType, m.Title, m.StartAt, m.EndAt }, tx);
        if (dup is not null)
            throw new BusinessRuleException("meeting_duplicate", "A meeting with the same title already overlaps this time slot.");
    }

    private static async Task InsertAttendeesAsync(SqlConnection c, IDbTransaction tx, long meetingId, long[] staff, long[] contacts)
    {
        foreach (var u in staff)
            await c.ExecuteAsync("INSERT INTO prj.ProjectMeetingAttendees (MeetingId, UserId) VALUES (@meetingId, @u)", new { meetingId, u }, tx);
        foreach (var ct in contacts)
            await c.ExecuteAsync("INSERT INTO prj.ProjectMeetingAttendees (MeetingId, ContactId) VALUES (@meetingId, @ct)", new { meetingId, ct }, tx);
    }

    private async Task NotifyAsync(SqlConnection c, IDbTransaction tx, ProjectRef p, long meetingId, IEnumerable<long> userIds, string type, MeetingInput m,
        CancellationToken ct, string? extra = null)
    {
        if (Notifier is not { } n) return;
        var kind = m.MeetingType == ProjectMeetingTypes.Training ? "Buổi đào tạo" : "Cuộc họp";
        var verb = type switch
        {
            ProjectMeetingNotifications.Rescheduled => "đã đổi lịch",
            ProjectMeetingNotifications.Cancelled => "đã hủy",
            _ => "mới",
        };
        var local = VietnamTime.ToLocal(m.StartAt);
        var localEnd = VietnamTime.ToLocal(m.EndAt);
        var where = string.Join(" · ", new[] { m.Location, m.OnlineUrl }.Where(x => x is not null));
        var title = $"{kind} {verb}: {m.Title} ({p.Code})";
        var body = $"{local:dd/MM/yyyy HH:mm} – {localEnd:HH:mm}{(where.Length > 0 ? $" · {where}" : "")}{(extra is null ? "" : $"\n{extra}")}";
        foreach (var uid in userIds.Distinct().Where(u => u != _user.UserId))
            await n.NotifyAsync(c, tx, uid, type, title, body, $"/projects/{p.Id}?tab=meetings", "PROJECT", p.Id, ct);
    }

    private static object Snapshot(long projectId, MeetingInput m) => new
    {
        projectId, m.MeetingType, m.Title, m.StartAt, m.EndAt, m.Location, m.OnlineUrl, m.IsCustomerVisible, staffUserIds = m.StaffUserIds, contactIds = m.ContactIds
    };

    private static byte[]? RowVersionOrNull(string? rv) => string.IsNullOrWhiteSpace(rv) ? null : ProjectService.Base64ToBytes(rv);

    private static void Validate(bool ok, string field, string message) { if (!ok) throw ValidationException.For(field, message); }
}
