import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { FileSpreadsheet } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { ReportNames } from '@/lib/codes';
import { errorMessage } from '@/lib/errors';
import { humanize } from '@/lib/format';
import { useToast } from '@/lib/toast';
import { Button } from '@/components/ui/Button';
import { Card, PageHeader } from '@/components/ui/Card';
import { DataTable } from '@/components/ui/DataTable';
import { FilterBar, FilterItem } from '@/components/ui/FilterBar';
import { EnumSelect, Input } from '@/components/ui/form';
import { DashboardRenderer, formatMetric, metricLabel } from '@/pages/dashboard/DashboardRenderer';

type Row = Record<string, unknown>;

export default function ReportsPage() {
  const { t } = useTranslation();
  const toast = useToast();
  const [name, setName] = useState<string>(ReportNames[0]);
  const [from, setFrom] = useState('');
  const [to, setTo] = useState('');
  const query = { from: from || undefined, to: to || undefined, format: 'json' };
  const q = useQuery({ queryKey: ['reports', name, from, to], queryFn: () => api.get<Row[] | { rows?: Row[]; items?: Row[]; totals?: Row }>(`reports/${name}`, query) });
  const rows: Row[] = Array.isArray(q.data) ? q.data : q.data?.rows ?? q.data?.items ?? [];
  const keys = rows.length ? Object.keys(rows[0]).filter((k) => !/json$/i.test(k)) : [];
  return (
    <div>
      <PageHeader title={t('reports.title')} actions={
        <Button variant="secondary" icon={<FileSpreadsheet className="h-4 w-4" />} onClick={() => api.download(`reports/${name}`, `${name}.xlsx`, { ...query, format: 'xlsx' }).catch((e) => toast.error(errorMessage(e)))}>{t('reports.downloadXlsx')}</Button>
      } />
      <Card bodyClassName="p-0" className="mb-4">
        <FilterBar>
          <FilterItem label={t('reports.report')} className="w-60"><EnumSelect group="report" codes={ReportNames} placeholder={false} value={name} onChange={(e) => setName(e.target.value)} /></FilterItem>
          <FilterItem label={t('common.from')} className="w-36"><Input type="date" value={from} onChange={(e) => setFrom(e.target.value)} /></FilterItem>
          <FilterItem label={t('common.to')} className="w-36"><Input type="date" value={to} onChange={(e) => setTo(e.target.value)} /></FilterItem>
        </FilterBar>
        <DataTable<Row> rows={rows} loading={q.isLoading} error={q.error} onRetry={() => void q.refetch()} rowKey={(_, i) => i}
          columns={keys.map((k) => ({ key: k, header: metricLabel(k) || humanize(k), align: rows.some((r) => typeof r[k] === 'number') ? 'right' as const : 'left' as const, render: (r: Row) => (typeof r[k] === 'number' ? formatMetric(k, r[k]) : String(r[k] ?? '—')) }))} />
      </Card>
      {rows.length > 0 && <DashboardRenderer data={{ [name.replace(/-([a-z])/g, (_, c: string) => c.toUpperCase())]: rows }} />}
    </div>
  );
}
