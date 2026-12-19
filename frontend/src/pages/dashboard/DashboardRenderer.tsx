import { Bar, BarChart, CartesianGrid, Legend, ResponsiveContainer, Tooltip, XAxis, YAxis, type TooltipProps } from 'recharts';
import { AlertTriangle } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { buildDashboard, categoryOf, formatKpi, formatKpiShort, groupLabel, metricKind, metricLabel, type ChartSection, type KpiGroup, type Row } from '@/lib/dashboard';
import { formatDate } from '@/lib/format';
import { chartDrill, hasChartDrill, kpiDrill } from '@/lib/dashboardDrill';
import type { ReportDrill } from '@/types/analyticsReports';
import { Card } from '@/components/ui/Card';
import { EmptyState } from '@/components/ui/states';

/** Categorical slots in fixed order (indigo then teal pass the CVD checks on white); series take slots by position, never by rank. */
export const CHART_COLORS = ['#4338ca', '#0d9488', '#818cf8', '#312e81', '#5eead4', '#a5b4fc', '#94a3b8', '#6366f1', '#0f766e', '#c7d2fe', '#64748b', '#1e1b4b'];

/** Opens the drill-down list of a figure (label = what was clicked). */
export type OnDashboardDrill = (drill: ReportDrill, label: string) => void;

function KpiGroupCard({ group, onDrill }: { group: KpiGroup; onDrill?: OnDashboardDrill }) {
  return (
    <section className="rounded-xl border border-slate-200 bg-white p-4 shadow-sm" aria-label={groupLabel(group.key)} data-testid={`kpi-${group.key}`}>
      <h3 className="mb-2 text-xs font-semibold uppercase tracking-wide text-slate-500">{groupLabel(group.key)}</h3>
      <dl className="grid grid-cols-2 gap-x-4 gap-y-3">
        {group.tiles.map((tile) => {
          const label = metricLabel(tile.key, group.key);
          const drill = onDrill ? kpiDrill(group.key, tile.key) : null;
          const value = (
            <>
              {tile.alert && <AlertTriangle className="h-4 w-4 shrink-0" aria-hidden />}
              {formatKpiShort(tile.kind, tile.value)}
            </>
          );
          return (
            <div key={tile.key} className="min-w-0">
              <dt className="text-xs leading-snug text-slate-500">{label}</dt>
              <dd className={`flex items-center gap-1 text-lg font-semibold tabular-nums ${tile.alert ? 'text-red-600' : 'text-slate-900'}`} title={formatKpi(tile.kind, tile.value)}>
                {drill && onDrill ? (
                  <button type="button" data-testid={`drill-${group.key}-${tile.key}`} onClick={() => onDrill(drill, `${groupLabel(group.key)} · ${label}`)}
                    className="flex items-center gap-1 underline decoration-dotted decoration-slate-300 underline-offset-4 hover:text-brand-700 hover:decoration-brand-400">
                    {value}
                  </button>
                ) : value}
              </dd>
            </div>
          );
        })}
      </dl>
    </section>
  );
}

function ChartTooltip({ active, payload, label, section }: TooltipProps<number, string> & { section: ChartSection }) {
  if (!active || !payload?.length) return null;
  const row = payload[0]?.payload as Row | undefined;
  const fields = [...section.spec.series, ...(section.spec.extras ?? [])];
  return (
    <div className="rounded-md border border-slate-200 bg-white px-3 py-2 text-xs shadow-md">
      <div className="mb-1 font-semibold text-slate-800">{label}</div>
      {fields.map((f, i) => {
        const v = row?.[f];
        if (typeof v !== 'number') return null;
        return (
          <div key={f} className="flex items-center gap-2 text-slate-700">
            {i < section.spec.series.length && <span className="inline-block h-2 w-2 rounded-sm" style={{ background: CHART_COLORS[i] }} />}
            <span>{metricLabel(f)}</span>
            <span className="ml-auto pl-3 font-medium tabular-nums">{formatKpi(metricKind(f), v)}</span>
          </div>
        );
      })}
    </div>
  );
}

function ChartCard({ section, onDrill }: { section: ChartSection; onDrill?: OnDashboardDrill }) {
  const { t } = useTranslation();
  const clickable = !!onDrill && hasChartDrill(section.key);
  const open = (entry: unknown) => {
    const row = (entry as { payload?: Row } | undefined)?.payload;
    const drill = row && onDrill ? chartDrill(section.key, row) : null;
    if (drill && row && onDrill) onDrill(drill, `${metricLabel(section.key)} · ${categoryOf(section.spec, row)}`);
  };
  const { spec, rows } = section;
  const kind = metricKind(spec.series[0] ?? '');
  const data = rows.map((r) => ({ ...r, __label: categoryOf(spec, r) }));
  const horizontal = !spec.month && (rows.length > 8 || data.some((d) => d.__label.length > 18));
  const tick = (v: number) => formatKpiShort(kind, v);
  const title = metricLabel(section.key);
  return (
    <Card title={title} actions={clickable && rows.length > 0 ? <span className="text-xs text-slate-400">{t('reportsMenuX.chartClickHint')}</span> : undefined}>
      {rows.length === 0 ? <EmptyState message={t('dashboard.noData')} /> : (
        <div style={{ height: horizontal ? Math.max(240, rows.length * 34 + 60) : 288 }} role="img" aria-label={title}>
          <ResponsiveContainer width="100%" height="100%">
            <BarChart data={data} layout={horizontal ? 'vertical' : 'horizontal'} barGap={2} margin={{ top: 8, right: 16, bottom: 4, left: 4 }}>
              <CartesianGrid strokeDasharray="3 3" stroke="#e2e8f0" horizontal={!horizontal} vertical={horizontal} />
              {horizontal ? (
                <>
                  <XAxis type="number" tickFormatter={tick} tick={{ fontSize: 11, fill: '#64748b' }} axisLine={false} tickLine={false} allowDecimals={kind !== 'count'} />
                  <YAxis type="category" dataKey="__label" width={160} tick={{ fontSize: 11, fill: '#334155' }} axisLine={false} tickLine={false} />
                </>
              ) : (
                <>
                  <XAxis dataKey="__label" tick={{ fontSize: 11, fill: '#334155' }} interval={0} angle={rows.length > 6 ? -30 : 0} textAnchor={rows.length > 6 ? 'end' : 'middle'} height={rows.length > 6 ? 70 : 30} tickLine={false} />
                  <YAxis tickFormatter={tick} tick={{ fontSize: 11, fill: '#64748b' }} width={84} axisLine={false} tickLine={false} allowDecimals={kind !== 'count'} />
                </>
              )}
              <Tooltip cursor={{ fill: '#f1f5f9' }} content={<ChartTooltip section={section} />} />
              {spec.series.length > 1 && <Legend formatter={(k: string) => <span className="text-xs text-slate-700">{metricLabel(k)}</span>} />}
              {spec.series.map((s, i) => (
                <Bar key={s} dataKey={s} name={s} fill={CHART_COLORS[i]} radius={horizontal ? [0, 4, 4, 0] : [4, 4, 0, 0]} maxBarSize={36}
                  cursor={clickable ? 'pointer' : undefined} onClick={clickable ? open : undefined} />
              ))}
            </BarChart>
          </ResponsiveContainer>
        </div>
      )}
    </Card>
  );
}

/**
 * Renders a dashboard payload: numbers become KPI tiles grouped by their parent object (translated labels,
 * compact VND for money), arrays of rows become bar charts on a single value axis. Nothing is hardcoded.
 */
export function DashboardRenderer({ data, onDrill }: { data: unknown; onDrill?: OnDashboardDrill }) {
  const { t } = useTranslation();
  const model = buildDashboard(data);
  if (!model.kpiGroups.length && !model.charts.length) return <EmptyState message={t('dashboard.noData')} />;
  return (
    <div className="space-y-4">
      {model.period && <p className="text-xs text-slate-500" data-testid="dashboard-period">{t('dashboard.period', { from: formatDate(model.period.from), to: formatDate(model.period.to) })}</p>}
      {model.kpiGroups.length > 0 && (
        <div className="grid grid-cols-1 gap-3 sm:grid-cols-2 xl:grid-cols-4" aria-label={t('dashboard.kpis')}>
          {model.kpiGroups.map((g) => <KpiGroupCard key={g.key} group={g} onDrill={onDrill} />)}
        </div>
      )}
      {model.charts.length > 0 && (
        <div className="grid grid-cols-1 gap-4 xl:grid-cols-2">
          {model.charts.map((c) => <ChartCard key={c.key} section={c} onDrill={onDrill} />)}
        </div>
      )}
    </div>
  );
}
