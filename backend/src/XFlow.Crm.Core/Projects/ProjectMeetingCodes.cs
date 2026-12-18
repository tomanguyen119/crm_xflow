namespace XFlow.Crm.Core.Projects;

/// <summary>Project meetings and training sessions (prj.ProjectMeetings).</summary>
public static class ProjectMeetingTypes
{
    public const string Meeting = "MEETING", Training = "TRAINING";
    public static readonly string[] All = { Meeting, Training };
}

public static class ProjectMeetingStatuses
{
    public const string Scheduled = "SCHEDULED", Done = "DONE", Cancelled = "CANCELLED";
    public static readonly string[] All = { Scheduled, Done, Cancelled };
}

public static class ProjectMeetingEvents
{
    /// <summary>Outbox events (entity PROJECT, id = project id), exposed as automation triggers like the other project events.</summary>
    public const string Scheduled = "project.meeting_scheduled", Completed = "project.meeting_completed";
}

public static class ProjectMeetingNotifications
{
    public const string Scheduled = "PROJECT_MEETING_SCHEDULED", Rescheduled = "PROJECT_MEETING_RESCHEDULED", Cancelled = "PROJECT_MEETING_CANCELLED";
}

public static class ProjectMeetingRules
{
    /// <summary>An online meeting link must be an absolute http(s) URL.</summary>
    public static bool IsValidLink(string? url) =>
        url is null || (Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps) && !string.IsNullOrEmpty(u.Host));

    /// <summary>Two time ranges overlap when each starts before the other ends (touching ranges do not overlap).</summary>
    public static bool Overlaps(DateTime aStart, DateTime aEnd, DateTime bStart, DateTime bEnd) => aStart < bEnd && bStart < aEnd;
}
