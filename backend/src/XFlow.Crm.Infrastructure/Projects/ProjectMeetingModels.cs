namespace XFlow.Crm.Infrastructure.Projects;

/// <summary>Filters of the project meeting list. <see cref="From"/>/<see cref="To"/> are Vietnam calendar days (inclusive) of the start time.</summary>
public sealed record MeetingListQuery(string? Type = null, string? Status = null, DateTime? From = null, DateTime? To = null);

/// <summary>Create / update a meeting or training session. Times are UTC instants. RowVersion is required on update.</summary>
public sealed record UpsertMeetingRequest(string MeetingType, string Title, string? Agenda, DateTime StartAt, DateTime EndAt, string? Location,
    string? OnlineUrl, bool IsCustomerVisible, long[]? StaffUserIds, long[]? ContactIds, string? RowVersion = null);

/// <summary>Marks a meeting DONE. Minutes (meeting minutes / training content) are required. Attendance lists are the attendees who
/// actually attended; for a TRAINING with customer attendees <see cref="AttendedContactIds"/> is required.</summary>
public sealed record CompleteMeetingRequest(string Minutes, long? MinutesFileId, long[]? AttendedUserIds, long[]? AttendedContactIds, string? RowVersion = null);

public sealed record CancelMeetingRequest(string Reason, string? RowVersion = null);

public sealed class MeetingAttendeeDto
{
    public long MeetingId { get; set; }
    public long? UserId { get; set; }
    public long? ContactId { get; set; }
    public string FullName { get; set; } = "";
    public string? Email { get; set; }
    public string? Title { get; set; }
    public bool? Attended { get; set; }
}

/// <summary>Staff view of a meeting.</summary>
public sealed class ProjectMeetingDto
{
    public long Id { get; set; }
    public long ProjectId { get; set; }
    public string MeetingType { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Agenda { get; set; }
    public DateTime StartAt { get; set; }
    public DateTime EndAt { get; set; }
    public string? Location { get; set; }
    public string? OnlineUrl { get; set; }
    public string Status { get; set; } = "";
    public bool IsCustomerVisible { get; set; }
    public string? Minutes { get; set; }
    public long? MinutesFileId { get; set; }
    public string? MinutesFileName { get; set; }
    public DateTime? CompletedAt { get; set; }
    public string? CompletedByName { get; set; }
    public string? CancelReason { get; set; }
    public DateTime? CancelledAt { get; set; }
    public string? CancelledByName { get; set; }
    public DateTime CreatedAt { get; set; }
    public string? CreatedByName { get; set; }
    public string RowVersion { get; set; } = "";
    public IReadOnlyList<MeetingAttendeeDto> StaffAttendees { get; set; } = Array.Empty<MeetingAttendeeDto>();
    public IReadOnlyList<MeetingAttendeeDto> CustomerAttendees { get; set; } = Array.Empty<MeetingAttendeeDto>();
}

/// <summary>Customer portal view: customer-visible meetings only, no internal fields (audit, cancel reason, staff e-mails, flags).</summary>
public sealed class PortalMeetingDto
{
    public long Id { get; set; }
    public long ProjectId { get; set; }
    public string ProjectCode { get; set; } = "";
    public string ProjectName { get; set; } = "";
    public string MeetingType { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Agenda { get; set; }
    public DateTime StartAt { get; set; }
    public DateTime EndAt { get; set; }
    public string? Location { get; set; }
    public string? OnlineUrl { get; set; }
    public string Status { get; set; } = "";
    public string? Minutes { get; set; }
    public long? MinutesFileId { get; set; }
    public string? MinutesFileName { get; set; }
    public IReadOnlyList<string> StaffAttendees { get; set; } = Array.Empty<string>();
    public IReadOnlyList<string> CustomerAttendees { get; set; } = Array.Empty<string>();
}

/// <summary>One completed training session in a customer's training history (Customer Success).</summary>
public sealed class CustomerTrainingDto
{
    public long Id { get; set; }
    public long ProjectId { get; set; }
    public string ProjectCode { get; set; } = "";
    public string ProjectName { get; set; } = "";
    public string Title { get; set; } = "";
    public DateTime StartAt { get; set; }
    public DateTime EndAt { get; set; }
    public string? Location { get; set; }
    public string? Minutes { get; set; }
    public long? MinutesFileId { get; set; }
    public string? MinutesFileName { get; set; }
    public DateTime? CompletedAt { get; set; }
    public IReadOnlyList<MeetingAttendeeDto> Trainers { get; set; } = Array.Empty<MeetingAttendeeDto>();
    public IReadOnlyList<MeetingAttendeeDto> Trainees { get; set; } = Array.Empty<MeetingAttendeeDto>();
}
