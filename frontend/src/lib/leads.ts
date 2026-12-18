/** Lead rules mirrored from backend LeadService.ConvertAsync and Core/Crm/LeadStatusRules.cs. */

/** Statuses the convert operation refuses (422 lead_not_convertible). */
export const NON_CONVERTIBLE_LEAD_STATUSES = ['CONVERTED', 'DUPLICATE', 'UNQUALIFIED'] as const;

export function canConvertLead(status: string | null | undefined): boolean {
  return !!status && !(NON_CONVERTIBLE_LEAD_STATUSES as readonly string[]).includes(status);
}

const NEXT: Record<string, string[]> = {
  NEW: ['CONTACTED', 'NURTURING', 'QUALIFIED', 'UNQUALIFIED'],
  CONTACTED: ['NURTURING', 'QUALIFIED', 'UNQUALIFIED'],
  NURTURING: ['CONTACTED', 'QUALIFIED', 'UNQUALIFIED'],
  QUALIFIED: ['NURTURING', 'UNQUALIFIED'],
  UNQUALIFIED: ['CONTACTED', 'NURTURING'],
  DUPLICATE: ['NEW', 'UNQUALIFIED'],
  CONVERTED: [],
};

/** Manual status changes allowed from a status (CONVERTED only through convert). */
export function nextLeadStatuses(status: string | null | undefined): string[] {
  return (status && NEXT[status]) || [];
}
