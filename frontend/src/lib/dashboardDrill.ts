/**
 * Drill-down of the executive / sales / marketing dashboards: which record list (GET /api/v1/dashboard/drill, backend
 * Reporting/ReportingService.Drill.cs) is behind a KPI tile (group + key of the payload) or a chart bar (section + row).
 * The list is recomputed server-side with the dashboard filters and the caller's data scope, so a figure and its list agree.
 */
import type { ReportDrill } from '@/types/analyticsReports';

/** Drill value meaning "not set" (a row whose grouping column is empty). */
export const NONE = '_NONE';
const key = (v: unknown): string => (v === null || v === undefined || v === '' ? NONE : String(v));
const d = (kind: string, params: Record<string, string> = {}): ReportDrill => ({ kind, params });

const leadsInPeriod = { inPeriod: '1' };

/** KPI tiles: payload group → field → drill. Rates and averages have no list behind them. */
const KPI: Record<string, Record<string, ReportDrill>> = {
  leads: { total: d('leads'), newInPeriod: d('leads', leadsInPeriod), qualified: d('leads', { segment: 'qualified' }), hot: d('leads', { segment: 'hot' }) },
  customers: { total: d('customers'), active: d('customers', { segment: 'active' }) },
  opportunities: { openCount: d('opportunities'), pipelineValue: d('opportunities'), weightedValue: d('opportunities') },
  revenue: { signedContracts: d('contracts'), signedRevenue: d('contracts'), collectedRevenue: d('payments') },
  receivables: { outstanding: d('receivables'), overdue: d('receivables', { segment: 'overdue' }), overdueInstallments: d('receivables', { segment: 'overdue' }) },
  quotationsAwaitingResponse: { count: d('quotations'), amount: d('quotations') },
  contractsAwaitingSignature: { count: d('contracts', { segment: 'pendingSignature' }), amount: d('contracts', { segment: 'pendingSignature' }) },
  tasks: { open: d('tasks'), overdue: d('tasks', { segment: 'overdue' }) },
  delivery: { projectsInProgress: d('projects'), lateProjects: d('projects', { segment: 'late' }), openTickets: d('tickets') },
  overview: { contractsUpForRenewal: d('renewal-terms'), renewalTermsExpiringIn90Days: d('renewal-terms'), totalLeads: d('leads', leadsInPeriod) },
  conversion: {
    leadsCreated: d('leads', leadsInPeriod), leadsConverted: d('leads', { ...leadsInPeriod, segment: 'converted' }),
    opportunitiesCreated: d('opportunities', { segment: 'created' }), opportunitiesWon: d('opportunities', { segment: 'created', stage: 'WON' }),
  },
  winLoss: { wonCount: d('opportunities', { segment: 'won' }), wonValue: d('opportunities', { segment: 'won' }), lostCount: d('opportunities', { segment: 'lost' }), lostValue: d('opportunities', { segment: 'lost' }) },
};

export function kpiDrill(group: string, field: string): ReportDrill | null {
  return KPI[group]?.[field] ?? null;
}

type Row = Record<string, unknown>;
const source = (r: Row) => d('leads', { ...leadsInPeriod, sourceChannel: key(r.sourceChannel), sourceWebsite: key(r.sourceWebsite) });

/** Chart bars: dataset key → row → drill. */
const CHART: Record<string, (r: Row) => ReportDrill> = {
  revenueByOwner: (r) => d('contracts', { rowOwner: key(r.ownerUserId) }),
  revenueByProduct: (r) => d('contracts', { productId: key(r.productId) }),
  revenueByMonth: (r) => d('contracts', { month: String(r.month ?? '') }),
  pipelineByStage: (r) => d('opportunities', { stage: String(r.stage) }),
  quotations: (r) => d('quotations', { segment: 'issued', status: String(r.status) }),
  leadSourceEffectiveness: source,
  bySource: source,
  byWebsite: (r) => d('leads', { ...leadsInPeriod, sourceWebsite: key(r.key) }),
  byRequestType: (r) => d('leads', { ...leadsInPeriod, requestType: key(r.key) }),
  byProductLine: (r) => d('leads', { ...leadsInPeriod, lineKey: key(r.key) }),
  byUtmCampaign: (r) => d('leads', { ...leadsInPeriod, utmSource: key(r.utmSource), utmMedium: key(r.utmMedium), utmCampaign: key(r.utmCampaign) }),
  messageDelivery: (r) => d('messages', { channel: String(r.channel), status: String(r.status) }),
};

export function chartDrill(dataset: string, row: Row): ReportDrill | null {
  const f = CHART[dataset];
  return f ? f(row) : null;
}

export const hasChartDrill = (dataset: string) => dataset in CHART;
