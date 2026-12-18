namespace XFlow.Crm.Infrastructure.Delivery;

/// <summary>A person who can be @mentioned in a project discussion or ticket conversation (shown in the mention picker).</summary>
/// <param name="Role">Project role (PM, CONSULTANT, ...) or, for tickets, ASSIGNEE / SUPPORT.</param>
public sealed record MentionableUser(long UserId, string FullName, string? Role);
