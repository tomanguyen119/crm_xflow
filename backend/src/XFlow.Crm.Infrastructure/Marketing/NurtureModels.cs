namespace XFlow.Crm.Infrastructure.Marketing;

public sealed class NurtureStepInput
{
    public long? Id { get; set; }
    public string? Name { get; set; }
    public string? Channel { get; set; }
    public long? TemplateId { get; set; }
    public int DelayDays { get; set; }
    public int DelayHours { get; set; }
}

public sealed class NurtureSequenceInput
{
    public string? Name { get; set; }
    public string? Description { get; set; }
    public string? Language { get; set; }
    public bool AutoEnroll { get; set; }
    public List<string>? AutoStatuses { get; set; }
    public int? AutoMinScore { get; set; }
    public int? AutoMaxScore { get; set; }
    public List<string>? AutoGrades { get; set; }
    public List<string>? AutoProductLines { get; set; }
    public bool ExitOnReply { get; set; } = true;
    public bool ExitOnConverted { get; set; } = true;
    public bool ExitOnUnsubscribe { get; set; } = true;
    public bool ExitOnOpportunity { get; set; } = true;
    public bool ExitOnDisqualified { get; set; } = true;
    public int SendWindowStartHour { get; set; } = 8;
    public int SendWindowEndHour { get; set; } = 17;
    public string? SendDays { get; set; }
    public bool SkipHolidays { get; set; } = true;
    public List<NurtureStepInput>? Steps { get; set; }
    public string? RowVersion { get; set; }
}

public sealed class NurtureStepDto
{
    public long Id { get; set; }
    public int SortOrder { get; set; }
    public string? Name { get; set; }
    public string Channel { get; set; } = "";
    public long TemplateId { get; set; }
    public string? TemplateCode { get; set; }
    public string? TemplateName { get; set; }
    public string? TemplatePurpose { get; set; }
    public int DelayDays { get; set; }
    public int DelayHours { get; set; }
}

public sealed class NurtureSequenceListItem
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public string Status { get; set; } = "";
    public bool AutoEnroll { get; set; }
    public int StepCount { get; set; }
    public int ActiveCount { get; set; }
    public int CompletedCount { get; set; }
    public int ExitedCount { get; set; }
    public int SentCount { get; set; }
    public long? OwnerUserId { get; set; }
    public string? OwnerName { get; set; }
    public DateTime? ActivatedAt { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed class NurtureSequenceDto
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public string Language { get; set; } = "vi";
    public string Status { get; set; } = "";
    public bool AutoEnroll { get; set; }
    public IReadOnlyList<string> AutoStatuses { get; set; } = Array.Empty<string>();
    public int? AutoMinScore { get; set; }
    public int? AutoMaxScore { get; set; }
    public IReadOnlyList<string> AutoGrades { get; set; } = Array.Empty<string>();
    public IReadOnlyList<string> AutoProductLines { get; set; } = Array.Empty<string>();
    public bool ExitOnReply { get; set; }
    public bool ExitOnConverted { get; set; }
    public bool ExitOnUnsubscribe { get; set; }
    public bool ExitOnOpportunity { get; set; }
    public bool ExitOnDisqualified { get; set; }
    public int SendWindowStartHour { get; set; }
    public int SendWindowEndHour { get; set; }
    public string SendDays { get; set; } = "";
    public bool SkipHolidays { get; set; }
    public DateTime? ActivatedAt { get; set; }
    public long? OwnerUserId { get; set; }
    public string? OwnerName { get; set; }
    public DateTime CreatedAt { get; set; }
    public IReadOnlyList<NurtureStepDto> Steps { get; set; } = Array.Empty<NurtureStepDto>();
    public IReadOnlyList<string> AllowedActions { get; set; } = Array.Empty<string>();
    public string? RowVersion { get; set; }
}

public sealed class NurtureStepStats
{
    public long StepId { get; set; }
    public int SortOrder { get; set; }
    public string? Name { get; set; }
    public string Channel { get; set; } = "";
    public bool IsDeleted { get; set; }
    public int Sent { get; set; }
    public int Skipped { get; set; }
    public int Failed { get; set; }
    public int Opened { get; set; }
    public int Clicked { get; set; }
    public int Replied { get; set; }
    public int Pending { get; set; }
}

public sealed class NurtureStats
{
    public int Active { get; set; }
    public int Completed { get; set; }
    public int Exited { get; set; }
    public IReadOnlyList<NurtureReasonCount> ExitReasons { get; set; } = Array.Empty<NurtureReasonCount>();
    public IReadOnlyList<NurtureStepStats> Steps { get; set; } = Array.Empty<NurtureStepStats>();
}

public sealed record NurtureReasonCount(string Reason, int Count);

public sealed class NurtureEnrollmentDto
{
    public long Id { get; set; }
    public long SequenceId { get; set; }
    public string SequenceName { get; set; } = "";
    public string SequenceStatus { get; set; } = "";
    public long LeadId { get; set; }
    public string? LeadCode { get; set; }
    public string? LeadName { get; set; }
    public string? CompanyName { get; set; }
    public string Status { get; set; } = "";
    public string Source { get; set; } = "";
    public long? NextStepId { get; set; }
    public string? NextStepName { get; set; }
    public int? NextStepOrder { get; set; }
    public string? NextStepChannel { get; set; }
    public DateTime? NextDueAt { get; set; }
    public int StepsSent { get; set; }
    public int StepCount { get; set; }
    public DateTime? LastSentAt { get; set; }
    public DateTime? RepliedAt { get; set; }
    public string? ExitReason { get; set; }
    public string? ExitNote { get; set; }
    public DateTime? ExitedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public DateTime EnrolledAt { get; set; }
    public long? EnrolledBy { get; set; }
}

public sealed class NurtureEventDto
{
    public long Id { get; set; }
    public string EventType { get; set; } = "";
    public long? StepId { get; set; }
    public string? StepName { get; set; }
    public int? StepOrder { get; set; }
    public string? Detail { get; set; }
    public long? UserId { get; set; }
    public string? UserName { get; set; }
    public DateTime OccurredAt { get; set; }
}

public sealed class NurtureStepRunDto
{
    public long Id { get; set; }
    public long StepId { get; set; }
    public int StepOrder { get; set; }
    public string? StepName { get; set; }
    public string Channel { get; set; } = "";
    public string? Recipient { get; set; }
    public string Status { get; set; } = "";
    public string? SkipReason { get; set; }
    public string? Error { get; set; }
    public long? DeliveryLogId { get; set; }
    public DateTime ProcessedAt { get; set; }
    public DateTime? FirstOpenedAt { get; set; }
    public int OpenCount { get; set; }
    public DateTime? FirstClickedAt { get; set; }
    public int ClickCount { get; set; }
    public DateTime? RepliedAt { get; set; }
}

public sealed class NurtureTimelineDto
{
    public NurtureEnrollmentDto Enrollment { get; set; } = new();
    public IReadOnlyList<NurtureEventDto> Events { get; set; } = Array.Empty<NurtureEventDto>();
    public IReadOnlyList<NurtureStepRunDto> Runs { get; set; } = Array.Empty<NurtureStepRunDto>();
}

public sealed class NurtureEnrollInput
{
    public List<long>? LeadIds { get; set; }
    public long? SegmentId { get; set; }
}

public sealed record NurtureEnrollSkip(long LeadId, string Reason);

public sealed record NurtureEnrollResult(int Enrolled, IReadOnlyList<long> EnrollmentIds, IReadOnlyList<NurtureEnrollSkip> Skipped);

public sealed class NurtureNoteInput
{
    public string? Note { get; set; }
}

public sealed record NurtureRunResult(int AutoEnrolled, int Processed, int Sent, int Skipped, int Failed, int Deferred, int Exited, int Completed);
