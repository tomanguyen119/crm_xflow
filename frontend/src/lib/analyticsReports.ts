/** Helpers of the analytics reports (marketing / projects / tickets / renewals): filters → query, drill query, labels and cell formatting. */
import type { QueryParams } from './api';
import { formatMonth } from './dashboard';
import { formatDate, formatMoney, formatNumber } from './format';
import { enumLabel, tx, type EnumGroup } from './i18n-helpers';
import type { ReportDrill, ReportFilters } from '@/types/analyticsReports';

export const AnalyticsReports = ['marketing', 'projects', 'tickets', 'renewals'] as const;
export const ProjectCostCategories = ['LABOR', 'TRAVEL', 'LICENSE', 'OUTSOURCING', 'HARDWARE', 'OTHER'] as const;
/** Drill-down lists are capped server-side (AnalyticsReportService.MaxDrillRows). */
export const MAX_DRILL_ROWS = 5000;

export const emptyFilters = (): ReportFilters => ({ from: '', to: '', ownerUserId: null, productLine: '', customerId: null });

export function filterQuery(f: ReportFilters): QueryParams {
  return { from: f.from || undefined, to: f.to || undefined, ownerUserId: f.ownerUserId ?? undefined, productLine: f.productLine || undefined, customerId: f.customerId ?? undefined };
}

/** Query of a drill-down: the report filters + kind + the drill parameters. */
export function drillQuery(d: ReportDrill, f: ReportFilters): QueryParams {
  return { ...filterQuery(f), ...d.params, kind: d.kind };
}

export const kpiLabel = (key: string, fallback: string) => tx(`reportsX.kpi.${key}`, { defaultValue: fallback });
export const columnLabel = (key: string, fallback: string) => tx(`reportsX.col.${key}`, { defaultValue: fallback });
export const sectionLabel = (key: string, fallback: string) => tx(`reportsX.section.${key}`, { defaultValue: fallback });

/** Status columns mean different things per section / drill kind. */
const STATUS_GROUP: Record<string, EnumGroup> = {
  byCampaign: 'campaignStatus', leads: 'leadStatus', 'campaign-leads': 'leadStatus', byStatus: 'projectStatus', projects: 'projectStatus',
  'overdue-tasks': 'projectTaskStatus', acceptance: 'approvalStatus', tickets: 'ticketStatus', messages: 'messageStatus',
  // dashboard drill-down kinds (lib/dashboardDrill.ts)
  customers: 'customerStatus', opportunities: 'stage', contracts: 'contractStatus', payments: 'paymentStatus', quotations: 'quotationStatus', tasks: 'taskStatus',
};
const COLUMN_GROUP: Record<string, EnumGroup> = {
  sourceChannel: 'sourceChannel', channel: 'channel', productLine: 'productLine', ticketType: 'ticketType', priority: 'ticketPriority',
  approvalType: 'approvalType', entityType: 'entityType', grade: 'grade',
};
/** Codes translated in the reportsX namespace. */
const LOCAL_GROUP: Record<string, string> = { stage: 'stage', outcome: 'outcome', kind: 'serviceKind', category: 'costCategory', slaBreached: 'yesNo' };

/** Text of a cell: enum codes translated, numbers by column type, dates, months. `context` = section key or drill kind. */
export function formatCell(value: unknown, type: string, column: string, context: string): string {
  if (value === null || value === undefined || value === '') return '—';
  if (typeof value === 'number') return formatValue(value, type);
  const s = String(value);
  if (type === 'date') return formatDate(s);
  if (column === 'month' && /^\d{4}-\d{2}$/.test(s)) return formatMonth(s);
  if (column === 'status' && STATUS_GROUP[context]) return enumLabel(STATUS_GROUP[context], s);
  if (COLUMN_GROUP[column]) return enumLabel(COLUMN_GROUP[column], s);
  if (LOCAL_GROUP[column]) return tx(`reportsX.${LOCAL_GROUP[column]}.${s}`, { defaultValue: s });
  if (column === 'termType') return tx(`renewals.termType.${s}`, { defaultValue: s });
  return s;
}

/** Number by KPI / column type. */
export function formatValue(value: number | null | undefined, type: string): string {
  if (value === null || value === undefined || Number.isNaN(value)) return '—';
  switch (type) {
    case 'money': return formatMoney(value);
    case 'percent': return `${formatNumber(value)}%`;
    case 'days': return tx('reportsX.units.days', { value: formatNumber(value) });
    case 'hours': return tx('reportsX.units.hours', { value: formatNumber(value) });
    case 'score': return `${formatNumber(value)}/5`;
    default: return formatNumber(value);
  }
}

/** Text columns are left-aligned, figures right-aligned. */
export const isNumericType = (type: string) => type !== 'text' && type !== 'date';
