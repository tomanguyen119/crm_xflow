import { Area, AreaChart, Bar, BarChart, CartesianGrid, Cell, Legend, Line, ComposedChart, Pie, PieChart, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts';
import { useTranslation } from 'react-i18next';
import { formatMoney, formatNumber, humanize } from '@/lib/format';
import { enumLabel, tx, type EnumGroup } from '@/lib/i18n-helpers';
import { Card } from '@/components/ui/Card';
import { EmptyState } from '@/components/ui/states';

/** Restrained brand palette for charts: indigo shades + one teal accent + neutral. */
export const CHART_COLORS = ['#4338ca', '#0d9488', '#818cf8', '#312e81', '#5eead4', '#a5b4fc', '#94a3b8', '#6366f1', '#0f766e', '#c7d2fe', '#64748b', '#1e1b4b'];

const MONEY = /(amount|value|revenue|receivable|price|budget|paid|remaining|sales|total$|^total(?!leads|customers|count|deals|tasks))/i;
const PERCENT = /(rate|percent|ratio|probability)/i;
const COUNT = /(count|number|qty|quantity|leads|customers|deals|tasks|messages|sent|contracts|opportunities)$/i;

const enumKeys: Record<string, EnumGroup> = {
  stage: 'stage', productLine: 'productLine', status: 'leadStatus', leadStatus: 'leadStatus', grade: 'grade', sourceChannel: 'sourceChannel',
  requestType: 'requestType', channel: 'channel', itemType: 'itemType', contractStatus: 'contractStatus', quotationStatus: 'quotationStatus',
};

export function isMoneyKey(key: string) {
  return MONEY.test(key) && !COUNT.test(key) && !PERCENT.test(key);
}

export function formatMetric(key: string, value: unknown): string {
  if (typeof value !== 'number') return value === null || value === undefined ? '—' : String(value);
  if (PERCENT.test(key)) return `${formatNumber(value <= 1 && value >= 0 && !Number.isInteger(value) ? value * 100 : value)}%`;
  if (isMoneyKey(key)) return formatMoney(value);
  return formatNumber(value);
}

export function metricLabel(key: string): string {
  return tx(`dashboard.keys.${key}`, { defaultValue: humanize(key) });
}

type Row = Record<string, unknown>;

function categoryKey(rows: Row[]): string | undefined {
  const keys = Object.keys(rows[0] ?? {});
  return keys.find((k) => rows.some((r) => typeof r[k] === 'string')) ?? keys.find((k) => /month|year|period|date|name|label|key/i.test(k));
}

function numericKeys(rows: Row[], exclude?: string): string[] {
  const keys = Object.keys(rows[0] ?? {}).filter((k) => k !== exclude && !/id$/i.test(k));
  return keys.filter((k) => rows.some((r) => typeof r[k] === 'number'));
}

function categoryLabel(key: string, value: unknown): string {
  const g = enumKeys[key];
  return g && typeof value === 'string' ? enumLabel(g, value) : String(value ?? '—');
}

function ChartCard({ name, rows }: { name: string; rows: Row[] }) {
  const cat = categoryKey(rows);
  const nums = numericKeys(rows, cat);
  if (!cat || nums.length === 0) return null;
  const money = nums.filter(isMoneyKey);
  const primary = money[0] ?? nums[0];
  const secondary = nums.find((k) => k !== primary && (isMoneyKey(primary) ? !isMoneyKey(k) : true));
  const data = rows.map((r) => ({ ...r, __label: categoryLabel(cat, r[cat]) }));
  const timeSeries = /month|period|date|week|year/i.test(cat);
  const tooltip = <Tooltip formatter={(v: number, k: string) => [formatMetric(k, v), metricLabel(k)]} />;
  const yTick = (k: string) => (v: number) => (isMoneyKey(k) ? new Intl.NumberFormat('vi-VN', { notation: 'compact' }).format(v) : formatNumber(v));

  let chart;
  if (!secondary && rows.length <= 6 && !timeSeries) {
    chart = (
      <PieChart>
        <Pie data={data} dataKey={primary} nameKey="__label" innerRadius={55} outerRadius={90} paddingAngle={2}>
          {data.map((_, i) => <Cell key={i} fill={CHART_COLORS[i % CHART_COLORS.length]} />)}
        </Pie>
        <Tooltip formatter={(v: number) => formatMetric(primary, v)} />
        <Legend />
      </PieChart>
    );
  } else if (timeSeries && !secondary) {
    chart = (
      <AreaChart data={data}>
        <CartesianGrid strokeDasharray="3 3" stroke="#e2e8f0" />
        <XAxis dataKey="__label" tick={{ fontSize: 11 }} />
        <YAxis tickFormatter={yTick(primary)} tick={{ fontSize: 11 }} width={60} />
        {tooltip}
        <Area type="monotone" dataKey={primary} stroke={CHART_COLORS[0]} fill={CHART_COLORS[0]} fillOpacity={0.15} name={primary} />
      </AreaChart>
    );
  } else {
    chart = (
      <ComposedChart data={data}>
        <CartesianGrid strokeDasharray="3 3" stroke="#e2e8f0" />
        <XAxis dataKey="__label" tick={{ fontSize: 11 }} interval={0} angle={rows.length > 6 ? -30 : 0} textAnchor={rows.length > 6 ? 'end' : 'middle'} height={rows.length > 6 ? 70 : 30} />
        <YAxis yAxisId="l" tickFormatter={yTick(primary)} tick={{ fontSize: 11 }} width={60} />
        {secondary && <YAxis yAxisId="r" orientation="right" tickFormatter={yTick(secondary)} tick={{ fontSize: 11 }} width={40} />}
        {tooltip}
        <Legend formatter={(k: string) => metricLabel(k)} />
        <Bar yAxisId="l" dataKey={primary} fill={CHART_COLORS[0]} radius={[4, 4, 0, 0]} name={primary} />
        {secondary && <Line yAxisId="r" dataKey={secondary} stroke={CHART_COLORS[1]} strokeWidth={2} dot name={secondary} />}
      </ComposedChart>
    );
  }
  return (
    <Card title={metricLabel(name)}>
      <div className="h-72">
        <ResponsiveContainer width="100%" height="100%">{chart}</ResponsiveContainer>
      </div>
    </Card>
  );
}

function SimpleBar({ name, data }: { name: string; data: Record<string, number> }) {
  const g = enumKeys[name.replace(/^.*By/, '').replace(/^./, (c) => c.toLowerCase())];
  const rows = Object.entries(data).map(([k, v]) => ({ __label: g ? enumLabel(g, k) : k, value: v }));
  return (
    <Card title={metricLabel(name)}>
      <div className="h-72">
        <ResponsiveContainer width="100%" height="100%">
          <BarChart data={rows}>
            <CartesianGrid strokeDasharray="3 3" stroke="#e2e8f0" />
            <XAxis dataKey="__label" tick={{ fontSize: 11 }} />
            <YAxis tick={{ fontSize: 11 }} />
            <Tooltip formatter={(v: number) => formatMetric(name, v)} />
            <Bar dataKey="value" fill={CHART_COLORS[0]} radius={[4, 4, 0, 0]} name={metricLabel(name)} />
          </BarChart>
        </ResponsiveContainer>
      </div>
    </Card>
  );
}

/**
 * Renders any dashboard payload: numeric fields (top level or under `kpis`/`summary`) become KPI cards,
 * arrays of objects become charts, maps of numbers become bar charts. Nothing is hardcoded.
 */
export function DashboardRenderer({ data }: { data: unknown }) {
  const { t } = useTranslation();
  if (!data || typeof data !== 'object') return <EmptyState message={t('dashboard.noData')} />;
  const root = data as Row;
  const kpis: [string, number][] = [];
  const charts: [string, Row[]][] = [];
  const maps: [string, Record<string, number>][] = [];
  const visit = (obj: Row, nested: boolean) => {
    for (const [k, v] of Object.entries(obj)) {
      if (typeof v === 'number') kpis.push([k, v]);
      else if (Array.isArray(v) && v.length > 0 && typeof v[0] === 'object' && v[0] !== null) charts.push([k, v as Row[]]);
      else if (v && typeof v === 'object' && !Array.isArray(v)) {
        const vals = Object.values(v as Row);
        if (!nested && vals.length && vals.every((x) => typeof x !== 'object' || x === null)) {
          if (vals.every((x) => typeof x === 'number') && !/kpi|summary|totals|metrics/i.test(k)) maps.push([k, v as Record<string, number>]);
          else visit(v as Row, true);
        } else if (!nested) visit(v as Row, true);
      }
    }
  };
  visit(root, false);
  if (!kpis.length && !charts.length && !maps.length) return <EmptyState message={t('dashboard.noData')} />;
  return (
    <div className="space-y-4">
      {kpis.length > 0 && (
        <div className="grid grid-cols-2 gap-3 md:grid-cols-3 xl:grid-cols-4" aria-label={t('dashboard.kpis')}>
          {kpis.map(([k, v]) => (
            <div key={k} className="rounded-xl border border-slate-200 bg-white p-4 shadow-sm">
              <div className="text-xs font-medium uppercase tracking-wide text-slate-500">{metricLabel(k)}</div>
              <div className={`mt-1 text-xl font-semibold tabular-nums ${/overdue/i.test(k) && v > 0 ? 'text-red-600' : 'text-slate-900'}`}>{formatMetric(k, v)}</div>
            </div>
          ))}
        </div>
      )}
      <div className="grid grid-cols-1 gap-4 xl:grid-cols-2">
        {charts.map(([k, rows]) => <ChartCard key={k} name={k} rows={rows} />)}
        {maps.map(([k, m]) => <SimpleBar key={k} name={k} data={m} />)}
      </div>
    </div>
  );
}
