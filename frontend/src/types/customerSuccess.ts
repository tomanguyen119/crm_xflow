/** Customer 360 / installed base / customer success (backend CustomerSuccessController). */

export type HealthBand = 'HEALTHY' | 'AT_RISK' | 'CRITICAL';
export type HealthFactorCode = 'OVERDUE_DEBT' | 'SLA_BREACHES' | 'OPEN_TICKETS' | 'LOW_CSAT' | 'LATE_PROJECTS' | 'INACTIVITY' | 'EXPIRING_SERVICES' | 'LOW_USAGE';
export type UpsellKind = 'MISSING_PRODUCT' | 'MISSING_MODULE' | 'NEAR_LICENCE_LIMIT';

export interface HealthFactor { code: HealthFactorCode; weight: number; penalty: number; severity: number; value: number | null }

export interface CustomerHealth {
  customerId: number;
  customerCode: string;
  customerName: string;
  customerStatus: string;
  ownerUserId: number | null;
  ownerName: string | null;
  score: number;
  band: HealthBand;
  previousScore: number | null;
  previousBand: HealthBand | null;
  bandChangedAt: string | null;
  overdueAmount: number;
  maxOverdueDays: number;
  openTickets: number;
  slaBreachedTickets: number;
  csatAverage: number | null;
  csatResponses: number;
  lateProjects: number;
  daysSinceLastContact: number;
  expiringServices: number;
  computedAt: string;
  factors: HealthFactor[];
  history?: { score: number; band: HealthBand; computedAt: string }[] | null;
}

export interface InstalledProduct {
  id: number;
  customerId: number;
  productId: number;
  productCode: string;
  productName: string;
  moduleId: number | null;
  moduleName: string | null;
  productLine: string;
  licenseType: string;
  itemType: string;
  quantity: number;
  unit: string;
  activeUsers: number | null;
  activeUsersUpdatedAt: string | null;
  /** Where the active-user count came from: the customer's system (integration API) or a staff entry. */
  activeUsersSource?: 'API' | 'MANUAL' | null;
  contractId: number;
  contractCode: string;
  contractStatus: string;
  startDate: string | null;
  endDate: string | null;
  goLiveDate: string | null;
  status: 'ACTIVE' | 'EXPIRED';
}

export interface Customer360 {
  customer: { id: number; code: string; name: string; status: string; ownerUserId: number | null; ownerName: string | null };
  health: CustomerHealth | null;
  sales: {
    quotationCount: number; openQuotationValue: number; contractCount: number; signedContractValue: number;
    quotations: { id: number; code: string; versionNo: number; title: string; status: string; issueDate: string; validUntil: string | null; totalAmount: number; currency: string }[];
    contracts: { id: number; code: string; contractNumber: string | null; title: string; contractType: string; status: string; totalAmount: number; paidAmount: number; currency: string; signedAt: string | null; startDate: string | null; endDate: string | null }[];
  } | null;
  finance: {
    totalReceivable: number; paid: number; remaining: number; overdueAmount: number; overdueCount: number;
    openInstallments: { id: number; contractId: number; contractCode: string; installmentNo: number; name: string; amount: number; paidAmount: number; remainingAmount: number; dueDate: string | null; status: string; isOverdue: boolean; daysOverdue: number | null }[];
    recentPayments: { id: number; code: string; contractId: number; contractCode: string; amount: number; refundedAmount: number; currency: string; paidAt: string; method: string; status: string }[];
  } | null;
  installedProducts: InstalledProduct[];
  services: { contractId: number; contractCode: string; contractTitle: string; kind: 'WARRANTY' | 'MAINTENANCE'; startDate: string | null; endDate: string; daysRemaining: number; state: 'ACTIVE' | 'EXPIRING' | 'EXPIRED' | 'UPCOMING' }[] | null;
  projects: {
    total: number; active: number; late: number;
    items: { id: number; code: string; name: string; status: string; progressPercent: number; healthStatus: string; plannedEndDate: string | null; actualEndDate: string | null; isLate: boolean; projectManagerName: string | null }[];
  } | null;
  tickets: {
    open: number; slaBreached: number; csatAverage: number | null; csatResponses: number;
    items: { id: number; code: string; title: string; ticketType: string; priority: string; status: string; createdAt: string; resolutionDueAt: string | null; slaState: 'BREACHED' | 'PAUSED' | 'ON_TRACK' | 'MET' | 'NONE'; satisfactionScore: number | null }[];
  } | null;
}

export interface UpsellSuggestion {
  kind: UpsellKind;
  customerId: number;
  customerCode: string;
  customerName: string;
  ownerUserId: number | null;
  ownerName: string | null;
  healthBand: HealthBand | null;
  productId: number;
  productCode: string;
  productName: string;
  productLine: string;
  moduleId: number | null;
  moduleName: string | null;
  installedProductId: number | null;
  quantity: number | null;
  unit: string | null;
  activeUsers: number | null;
  usagePercent: number | null;
}

export interface HealthSettings {
  weightOverdueDebt: number;
  weightSlaBreaches: number;
  weightOpenTickets: number;
  weightLowCsat: number;
  weightLateProjects: number;
  weightInactivity: number;
  weightExpiringServices: number;
  weightLowUsage: number;
  overdueDaysForFullPenalty: number;
  openTicketsForFullPenalty: number;
  slaBreachesForFullPenalty: number;
  slaLookbackDays: number;
  csatTarget: number;
  csatLookbackDays: number;
  inactivityWarnDays: number;
  inactivityFullDays: number;
  expiringWithinDays: number;
  healthyMinScore: number;
  atRiskMinScore: number;
  licenceUsageThresholdPercent: number;
  lowUsageThresholdPercent: number;
  usageLookbackDays: number;
}

export const HEALTH_WEIGHT_KEYS = [
  'weightOverdueDebt', 'weightSlaBreaches', 'weightOpenTickets', 'weightLowCsat', 'weightLateProjects', 'weightInactivity', 'weightExpiringServices', 'weightLowUsage',
] as const satisfies readonly (keyof HealthSettings)[];

export const HEALTH_THRESHOLD_KEYS = [
  'overdueDaysForFullPenalty', 'openTicketsForFullPenalty', 'slaBreachesForFullPenalty', 'slaLookbackDays', 'csatTarget', 'csatLookbackDays',
  'inactivityWarnDays', 'inactivityFullDays', 'expiringWithinDays', 'healthyMinScore', 'atRiskMinScore', 'licenceUsageThresholdPercent',
  'lowUsageThresholdPercent', 'usageLookbackDays',
] as const satisfies readonly (keyof HealthSettings)[];

/** Sum of the weights (must be 100 for the backend to accept the settings). */
export const totalWeight = (s: HealthSettings): number => HEALTH_WEIGHT_KEYS.reduce((a, k) => a + (Number(s[k]) || 0), 0);
