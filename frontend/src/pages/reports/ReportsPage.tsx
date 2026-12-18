import { useState } from 'react';
import { useSearchParams } from 'react-router-dom';
import { useQuery } from '@tanstack/react-query';
import { FileSpreadsheet } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { ReportNames } from '@/lib/codes';
import { errorMessage } from '@/lib/errors';
import { formatDate, formatMoney, humanize } from '@/lib/format';
import { useToast } from '@/lib/toast';
import { useAuth } from '@/lib/auth';
import { P } from '@/lib/permissions';
import { AnalyticsReports } from '@/lib/analyticsReports';
import type { AnalyticsReportName } from '@/types/analyticsReports';
import { Tabs } from '@/components/ui/Tabs';
import { AnalyticsReportTab } from './analytics/AnalyticsReportTab';
import { Button } from '@/components/ui/Button';
import { Card, PageHeader } from '@/components/ui/Card';
import { DataTable } from '@/components/ui/DataTable';
import { FilterBar, FilterItem } from '@/components/ui/FilterBar';
import { EnumSelect, Input } from '@/components/ui/form';
import { DashboardRenderer } from '@/pages/dashboard/DashboardRenderer';
import { formatMetric, metricLabel } from '@/lib/dashboard';

type Row = Record<string, unknown>;
/** Backend shape (docs/modules/reporting.md): { name, title, from, to, columns:[{key,title,type}], rows, totals }. */
interface ReportResult { title?: string; columns?: { key: string; title?: string; type?: string }[]; rows?: Row[]; items?: Row[]; totals?: Row }

/** Analytics report tabs and the permission that opens each one (same as the API). */
const TAB_PERM: Record<AnalyticsReportName, string> = { marketing: P.DashboardView, projects: P.ProjectsView, tickets: P.TicketsView, renewals: P.ContractsView };

/** Reports: tabular reports (sales, receivables...) and the analytics reports (marketing, projects, tickets, renewals); ?tab= selects one. */
export default function ReportsPage() {
  const { t } = useTranslation();
  const { can } = useAuth();
  const [params, setParams] = useSearchParams();
  const tabs = [
    { key: 'tables', label: t('reportsX.tabs.tables'), hidden: !can({ anyOf: [P.DashboardView, P.ReceivablesView] }) },
    ...AnalyticsReports.map((r) => ({ key: r, label: t(`reportsX.tabs.${r}`), hidden: !can(TAB_PERM[r]) })),
  ];
  const visible = tabs.filter((x) => !x.hidden);
  const requested = params.get('tab');
  const active = visible.find((x) => x.key === requested)?.key ?? visible[0]?.key ?? 'tables';
  return (
    <div>
      <PageHeader title={t('reports.title')} />
      <Tabs tabs={tabs} active={active} onChange={(k) => setParams({ tab: k }, { replace: true })} />
      {active === 'tables' ? <TableReports /> : <AnalyticsReportTab key={active} report={active as AnalyticsReportName} />}
    </div>
  );
}

function TableReports() {
  const { t } = useTranslation();
  const toast = useToast();
  const [name, setName] = useState<string>(ReportNames[0]);
  const [from, setFrom] = useState('');
  const [to, setTo] = useState('');
  const query = { from: from || undefined, to: to || undefined, format: 'json' };
  const q = useQuery({ queryKey: ['reports', name, from, to], queryFn: () => api.get<Row[] | ReportResult>(`reports/${name}`, query) });
  const rows: Row[] = Array.isArray(q.data) ? q.data : q.data?.rows ?? q.data?.items ?? [];
  const meta = Array.isArray(q.data) ? undefined : q.data;
  const cols = meta?.columns?.length ? meta.columns : (rows.length ? Object.keys(rows[0]).filter((k) => !/json$/i.test(k)) : []).map((key) => ({ key, title: undefined, type: undefined }));
  const totals = meta?.totals;
  const cell = (k: string, v: unknown, type?: string) => (typeof v === 'number' ? (type === 'money' ? formatMoney(v) : formatMetric(k, v)) : type === 'date' ? formatDate(v as string) : String(v ?? '—'));
  return (
    <div>
      <Card bodyClassName="p-0" className="mb-4">
        <FilterBar>
          <FilterItem label={t('reports.report')} className="w-60"><EnumSelect group="report" codes={ReportNames} placeholder={false} value={name} onChange={(e) => setName(e.target.value)} /></FilterItem>
          <FilterItem label={t('common.from')} className="w-36"><Input type="date" value={from} onChange={(e) => setFrom(e.target.value)} /></FilterItem>
          <FilterItem label={t('common.to')} className="w-36"><Input type="date" value={to} onChange={(e) => setTo(e.target.value)} /></FilterItem>
          <div className="ml-auto">
            <Button variant="secondary" icon={<FileSpreadsheet className="h-4 w-4" />} onClick={() => api.download(`reports/${name}`, `${name}.xlsx`, { ...query, format: 'xlsx' }).catch((e) => toast.error(errorMessage(e)))}>{t('reports.downloadXlsx')}</Button>
          </div>
        </FilterBar>
        <DataTable<Row> rows={rows} loading={q.isLoading} error={q.error} onRetry={() => void q.refetch()} rowKey={(_, i) => i}
          footer={totals ? <tfoot><tr className="bg-slate-50 font-semibold">{cols.map((c, i) => <td key={c.key} className="px-3 py-2 text-right text-sm">{c.key in totals ? cell(c.key, totals[c.key], c.type) : i === 0 ? t('common.total') : ''}</td>)}</tr></tfoot> : undefined}
          columns={cols.map((c) => ({ key: c.key, header: c.title || metricLabel(c.key) || humanize(c.key), align: rows.some((r) => typeof r[c.key] === 'number') ? 'right' as const : 'left' as const, render: (r: Row) => cell(c.key, r[c.key], c.type) }))} />
      </Card>
      {rows.length > 0 && <DashboardRenderer data={{ [name.replace(/-([a-z])/g, (_, c: string) => c.toUpperCase())]: rows }} />}
    </div>
  );
}
