using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Domain;

namespace XFlow.Crm.Core.Crm;

/// <summary>Allowed manual lead status transitions. CONVERTED is only reachable through the convert operation.</summary>
public static class LeadStatusRules
{
    private static readonly Dictionary<string, string[]> Allowed = new()
    {
        [LeadStatuses.New] = new[] { LeadStatuses.Contacted, LeadStatuses.Nurturing, LeadStatuses.Qualified, LeadStatuses.Unqualified },
        [LeadStatuses.Contacted] = new[] { LeadStatuses.Nurturing, LeadStatuses.Qualified, LeadStatuses.Unqualified },
        [LeadStatuses.Nurturing] = new[] { LeadStatuses.Contacted, LeadStatuses.Qualified, LeadStatuses.Unqualified },
        [LeadStatuses.Qualified] = new[] { LeadStatuses.Nurturing, LeadStatuses.Unqualified },
        [LeadStatuses.Unqualified] = new[] { LeadStatuses.Contacted, LeadStatuses.Nurturing },
        [LeadStatuses.Duplicate] = new[] { LeadStatuses.New, LeadStatuses.Unqualified },
        [LeadStatuses.Converted] = Array.Empty<string>(),
    };

    public static IReadOnlyList<string> NextStatuses(string from) => Allowed.TryGetValue(from, out var n) ? n : Array.Empty<string>();

    public static bool CanTransition(string from, string to) => NextStatuses(from).Contains(to);

    /// <summary>Throws when the transition is not allowed or a required reason is missing.</summary>
    public static void EnsureTransition(string from, string to, string? reason)
    {
        if (!LeadStatuses.All.Contains(to)) throw ValidationException.For("status", $"Unknown lead status '{to}'.");
        if (to == LeadStatuses.Converted)
            throw new BusinessRuleException("lead_convert_required", "Use the convert operation to convert a lead.");
        if (!CanTransition(from, to))
            throw new BusinessRuleException("invalid_status_transition", $"Lead status cannot change from {from} to {to}.");
        if (to == LeadStatuses.Unqualified && string.IsNullOrWhiteSpace(reason))
            throw ValidationException.For("reason", "A reason is required when marking a lead as UNQUALIFIED.");
    }
}
