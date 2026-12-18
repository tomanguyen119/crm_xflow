/**
 * Dashboard payload model (dashboard/executive|sales|marketing and report tables).
 * Scalars become KPI tiles grouped by their parent object; arrays of rows become charts.
 * Keys, groups and value kinds mirror backend XFlow.Crm.Infrastructure/Reporting/ReportingDtos.cs.
 */
import i18n from '@/i18n';
import { formatMoney, formatNumber, humanize, parseDate, toDateInput } from './format';
import { enumLabel, tx, type EnumGroup } from './i18n-helpers';

export type MetricKind = 'money' | 'count' | 'percent';
export type Row = Record<string, unknown>;

/** Money fields by key (any group) — VND amounts. */
const MONEY_KEYS = new Set([
  'pipelineValue', 'weightedValue', 'signedRevenue', 'collectedRevenue', 'outstanding', 'amount', 'value', 'wonValue', 'lostValue',
  'signedAmount', 'collectedAmount', 'cost', 'budget', 'actualCost', 'totalCost', 'estimatedValue', 'paidAmount', 'remainingAmount',
  'revenue', 'receivables', 'overdueAmount', 'contractValue', 'totalValue',
]);
/** Money fields that only are money inside a given group (`overdue` is an amount for receivables, a count for tasks). */
const MONEY_IN_GROUP = new Set(['receivables.overdue']);

export function metricKind(key: string, group?: string): MetricKind {
  if (group && MONEY_IN_GROUP.has(`${group}.${key}`)) return 'money';
  if (/Rate$|^rate$|Percent$|percent$/.test(key)) return 'percent';
  if (MONEY_KEYS.has(key)) return 'money';
  return 'count';
}

const lang = () => (i18n.language?.startsWith('en') ? 'en' : 'vi');
const locale = () => (lang() === 'en' ? 'en-US' : 'vi-VN');

/** Compact VND: "1,2 tỷ ₫" / "12,5 triệu ₫" (vi), "1.2B ₫" / "12.5M ₫" (en). Below 1,000 the full amount. */
export function formatMoneyCompact(value: number | null | undefined): string {
  if (value === null || value === undefined || Number.isNaN(value)) return '—';
  const abs = Math.abs(value);
  const units: [number, string][] = [[1e9, 'billion'], [1e6, 'million'], [1e3, 'thousand']];
  for (const [base, unit] of units) {
    if (abs >= base) {
      const n = new Intl.NumberFormat(locale(), { maximumFractionDigits: 1 }).format(value / base);
      const u = tx(`dashboard.units.${unit}`);
      return lang() === 'en' ? `${n}${u} ₫` : `${n} ${u} ₫`;
    }
  }
  return formatMoney(value);
}

/** Full value (tooltips, tables). Rates from the API are already percentages (0..100). */
export function formatKpi(kind: MetricKind, value: number | null | undefined): string {
  if (value === null || value === undefined || Number.isNaN(value)) return '—';
  if (kind === 'money') return formatMoney(value);
  if (kind === 'percent') return `${formatNumber(value)}%`;
  return formatNumber(value);
}

/** Short value for tiles and axes. */
export function formatKpiShort(kind: MetricKind, value: number | null | undefined): string {
  return kind === 'money' ? formatMoneyCompact(value) : formatKpi(kind, value);
}

/** Label of a metric: `dashboard.kpi.<group>.<key>`, then `dashboard.keys.<key>`, then the humanised key. */
export function metricLabel(key: string, group?: string): string {
  const fallback = tx(`dashboard.keys.${key}`, { defaultValue: humanize(key) });
  return group ? tx(`dashboard.kpi.${group}.${key}`, { defaultValue: fallback }) : fallback;
}

export function groupLabel(group: string): string {
  return tx(`dashboard.groups.${group}`, { defaultValue: tx(`dashboard.keys.${group}`, { defaultValue: humanize(group) }) });
}

/** "03/2026" for a month start. */
export function formatMonth(value: unknown): string {
  if (typeof value !== 'string' && !(value instanceof Date)) return String(value ?? '—');
  if (typeof value === 'string' && /^\d{4}-\d{2}$/.test(value)) return `${value.slice(5)}/${value.slice(0, 4)}`;
  const d = parseDate(value);
  if (!d) return String(value);
  const [y, m] = toDateInput(d).split('-');
  return `${m}/${y}`;
}

// ---------------------------------------------------------------- KPI tiles

export interface KpiTile { key: string; value: number; kind: MetricKind; alert: boolean }
export interface KpiGroup { key: string; tiles: KpiTile[] }

const ALERT = new Set(['receivables.overdue', 'receivables.overdueInstallments', 'tasks.overdue', 'delivery.lateProjects']);

// ---------------------------------------------------------------- charts

export interface ChartSpec {
  /** Category field(s): the first one that has a value is used. */
  category: string[];
  /** Enum group used to translate category codes. */
  enumGroup?: EnumGroup;
  /** Second category part joined with " · " (e.g. channel · status). */
  subCategory?: { key: string; enumGroup?: EnumGroup };
  /** Plotted measures — all of the same kind (one axis). */
  series: string[];
  /** Extra fields shown in the tooltip only. */
  extras?: string[];
  /** Category is a month: formatted MM/yyyy, drawn in time order. */
  month?: boolean;
}

/** Known datasets (dashboard DTOs and report names converted to camelCase). */
export const CHART_SPECS: Record<string, ChartSpec> = {
  revenueByMonth: { category: ['monthStart', 'month'], month: true, series: ['signedAmount', 'collectedAmount'], extras: ['contractCount'] },
  revenueByOwner: { category: ['ownerName'], series: ['signedAmount', 'collectedAmount'], extras: ['contractCount', 'openOpportunities', 'pipelineValue'] },
  salesByOwner: { category: ['ownerName'], series: ['signedAmount', 'collectedAmount'], extras: ['contractCount', 'openOpportunities', 'pipelineValue'] },
  revenueByProduct: { category: ['productName', 'productCode'], series: ['amount'], extras: ['contractCount', 'quantity'] },
  salesByProduct: { category: ['productName', 'productCode'], series: ['amount'], extras: ['contractCount', 'quantity'] },
  pipelineByStage: { category: ['stage'], enumGroup: 'stage', series: ['value', 'weightedValue'], extras: ['count'] },
  quotations: { category: ['status'], enumGroup: 'quotationStatus', series: ['count'], extras: ['amount'] },
  leadSourceEffectiveness: { category: ['sourceChannel'], enumGroup: 'sourceChannel', subCategory: { key: 'sourceWebsite' }, series: ['leads', 'converted'], extras: ['qualified', 'conversionRate', 'wonValue'] },
  bySource: { category: ['sourceChannel'], enumGroup: 'sourceChannel', subCategory: { key: 'sourceWebsite' }, series: ['leads', 'converted'], extras: ['qualified', 'conversionRate', 'wonValue'] },
  leadsBySource: { category: ['sourceChannel'], enumGroup: 'sourceChannel', subCategory: { key: 'sourceWebsite' }, series: ['leads', 'converted'], extras: ['qualified', 'conversionRate', 'wonValue'] },
  byWebsite: { category: ['key'], series: ['leads', 'converted'], extras: ['conversionRate'] },
  byRequestType: { category: ['key'], enumGroup: 'requestType', series: ['leads', 'converted'], extras: ['conversionRate'] },
  byProductLine: { category: ['key'], enumGroup: 'productLine', series: ['leads', 'converted'], extras: ['conversionRate'] },
  byUtmCampaign: { category: ['utmCampaign', 'utmSource'], series: ['leads', 'converted'], extras: ['conversionRate'] },
  messageDelivery: { category: ['channel'], enumGroup: 'channel', subCategory: { key: 'status', enumGroup: 'messageStatus' }, series: ['count'], extras: ['cost'] },
  pipeline: { category: ['stage'], enumGroup: 'stage', series: ['estimatedValue', 'weightedValue'] },
};

const CATEGORY_GUESS = /month|period|date|name|label|key|stage|status|channel/i;

/** Spec for a dataset: the known one, else a guess (first text field; numeric fields of the first field's kind). */
export function resolveSpec(name: string, rows: Row[]): ChartSpec | null {
  const known = CHART_SPECS[name];
  if (known) return known;
  const keys = Object.keys(rows[0] ?? {});
  const category = keys.find((k) => rows.some((r) => typeof r[k] === 'string') && !/id$/i.test(k)) ?? keys.find((k) => CATEGORY_GUESS.test(k));
  const nums = keys.filter((k) => k !== category && !/id$/i.test(k) && rows.some((r) => typeof r[k] === 'number'));
  if (!category || !nums.length) return null;
  const kind = metricKind(nums.find((k) => metricKind(k) === 'money') ?? nums[0]);
  const series = nums.filter((k) => metricKind(k) === kind).slice(0, 2);
  return { category: [category], series, extras: nums.filter((k) => !series.includes(k)).slice(0, 3), month: /month/i.test(category), enumGroup: enumGroupOf(category) };
}

function enumGroupOf(key: string): EnumGroup | undefined {
  const m: Record<string, EnumGroup> = { stage: 'stage', productLine: 'productLine', sourceChannel: 'sourceChannel', requestType: 'requestType', channel: 'channel', grade: 'grade' };
  return m[key];
}

/** Category label of one row (translated enum, formatted month, or "—" for a missing value). */
export function categoryOf(spec: ChartSpec, row: Row): string {
  const key = spec.category.find((k) => row[k] !== null && row[k] !== undefined && row[k] !== '');
  const raw = key ? row[key] : null;
  let label: string;
  if (raw === null || raw === undefined) label = tx('dashboard.unassigned');
  else if (spec.month) label = formatMonth(raw);
  else if (spec.enumGroup && typeof raw === 'string') label = enumLabel(spec.enumGroup, raw);
  else label = String(raw);
  const sub = spec.subCategory ? row[spec.subCategory.key] : null;
  if (sub !== null && sub !== undefined && sub !== '') {
    label += ` · ${spec.subCategory?.enumGroup && typeof sub === 'string' ? enumLabel(spec.subCategory.enumGroup, sub) : String(sub)}`;
  }
  return label;
}

export interface ChartSection { key: string; spec: ChartSpec; rows: Row[] }

export interface DashboardModel {
  period: { from: string; to: string } | null;
  kpiGroups: KpiGroup[];
  charts: ChartSection[];
}

const isScalarObject = (v: unknown): v is Row =>
  !!v && typeof v === 'object' && !Array.isArray(v) && Object.values(v as Row).every((x) => x === null || typeof x !== 'object');

/**
 * Splits a dashboard payload into KPI groups (top-level numbers go to `overview`, numbers of a nested object to a group
 * named after it) and charts (arrays of rows). `period` is pulled out. Null groups (no permission) are skipped.
 */
export function buildDashboard(data: unknown): DashboardModel {
  const model: DashboardModel = { period: null, kpiGroups: [], charts: [] };
  if (!data || typeof data !== 'object' || Array.isArray(data)) return model;
  const overview: KpiTile[] = [];
  for (const [k, v] of Object.entries(data as Row)) {
    if (k === 'period' && v && typeof v === 'object') {
      const p = v as Row;
      if (typeof p.from === 'string' && typeof p.to === 'string') model.period = { from: p.from, to: p.to };
      continue;
    }
    if (typeof v === 'number') overview.push({ key: k, value: v, kind: metricKind(k, 'overview'), alert: false });
    else if (Array.isArray(v)) {
      const rows = v.filter((r): r is Row => !!r && typeof r === 'object');
      if (rows.length === 0 && v.length > 0) continue;
      const spec = rows.length ? resolveSpec(k, rows) : CHART_SPECS[k] ?? null;
      if (spec) model.charts.push({ key: k, spec, rows });
    } else if (isScalarObject(v)) {
      const tiles = Object.entries(v)
        .filter((e): e is [string, number] => typeof e[1] === 'number')
        .map(([key, value]) => ({ key, value, kind: metricKind(key, k), alert: ALERT.has(`${k}.${key}`) && value > 0 }));
      if (tiles.length) model.kpiGroups.push({ key: k, tiles });
    }
  }
  if (overview.length) model.kpiGroups.unshift({ key: 'overview', tiles: overview });
  return model;
}

/** Report cells and other single values keyed by field name. */
export function formatMetric(key: string, value: unknown): string {
  if (typeof value !== 'number') return value === null || value === undefined ? '—' : String(value);
  return formatKpi(metricKind(key), value);
}
