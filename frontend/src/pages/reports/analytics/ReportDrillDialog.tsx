import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { ExternalLink, FileSpreadsheet, FileText } from 'lucide-react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { columnLabel, drillQuery, formatCell, isNumericType, MAX_DRILL_ROWS } from '@/lib/analyticsReports';
import { errorMessage } from '@/lib/errors';
import { formatNumber } from '@/lib/format';
import { useToast } from '@/lib/toast';
import type { AnalyticsReportName, ReportDrill, ReportFilters, ReportRow, ReportTableResult } from '@/types/analyticsReports';
import { Button } from '@/components/ui/Button';
import { DataTable } from '@/components/ui/DataTable';
import { Modal } from '@/components/ui/Modal';

/**
 * Drill-down: the records behind a figure, recomputed by the API with the report filters and the caller's data scope.
 * Each record opens its detail page; the list can be exported to Excel / PDF.
 * `report` = analytics report (reports/analytics/{report}/drill); `path` overrides the endpoint (dashboards: dashboard/drill).
 */
export function ReportDrillDialog({ report, path: endpoint, drill, label, filters, onClose }: {
  report?: AnalyticsReportName; path?: string; drill: ReportDrill | null; label: string; filters: ReportFilters; onClose: () => void;
}) {
  const { t } = useTranslation();
  const toast = useToast();
  const [busy, setBusy] = useState<'xlsx' | 'pdf' | null>(null);
  const path = endpoint ?? `reports/analytics/${report}/drill`;
  const prefix = report ?? 'dashboard';
  const q = useQuery({
    queryKey: ['reports', 'drill', path, drill, filters],
    queryFn: () => api.get<ReportTableResult>(path, drillQuery(drill!, filters)),
    enabled: !!drill,
  });
  const exportAs = (format: 'xlsx' | 'pdf') => {
    if (!drill) return;
    setBusy(format);
    api.download(path, `${prefix}-${drill.kind}.${format}`, { ...drillQuery(drill, filters), format })
      .catch((e) => toast.error(errorMessage(e))).finally(() => setBusy(null));
  };
  const data = q.data;
  const count = typeof data?.totals?.count === 'number' ? data.totals.count : data?.rows.length ?? 0;
  const context = drill?.kind ?? '';
  return (
    <Modal open={!!drill} onClose={onClose} size="xl" title={t('reportsX.drillTitle', { label })}
      footer={<Button variant="secondary" onClick={onClose}>{t('common.close')}</Button>}>
      <div className="mb-3 flex flex-wrap items-center justify-between gap-2">
        <span className="text-sm text-slate-600" data-testid="drill-count">{t('reportsX.drillCount', { count })}</span>
        <div className="flex gap-2">
          <Button size="sm" variant="secondary" loading={busy === 'xlsx'} icon={<FileSpreadsheet className="h-4 w-4" />} onClick={() => exportAs('xlsx')}>{t('reportsX.exportXlsx')}</Button>
          <Button size="sm" variant="secondary" loading={busy === 'pdf'} icon={<FileText className="h-4 w-4" />} onClick={() => exportAs('pdf')}>{t('reportsX.exportPdf')}</Button>
        </div>
      </div>
      {count > MAX_DRILL_ROWS && <p className="mb-2 text-xs text-amber-700">{t('reportsX.drillTruncated', { max: formatNumber(MAX_DRILL_ROWS) })}</p>}
      <div className="max-h-[60vh] overflow-y-auto rounded border border-slate-200">
        <DataTable<ReportRow> rows={data?.rows} loading={q.isLoading} error={q.error} onRetry={() => void q.refetch()} rowKey={(_, i) => i} empty={t('reportsX.noData')}
          columns={[
            ...(data?.columns ?? []).map((c, i) => ({
              key: c.key, header: columnLabel(c.key, c.title), align: isNumericType(c.type) ? 'right' as const : 'left' as const,
              render: (r: ReportRow) => {
                const text = formatCell(r[c.key], c.type, c.key, context);
                return i === 0 && r._link ? <Link to={r._link} className="font-medium text-brand-700 hover:underline">{text}</Link> : text;
              },
            })),
            {
              key: '_open', header: '', align: 'right' as const,
              render: (r: ReportRow) => r._link && (
                <Link to={r._link} className="inline-flex items-center text-slate-400 hover:text-brand-700" title={t('reportsX.openRecord')} aria-label={t('reportsX.openRecord')}>
                  <ExternalLink className="h-4 w-4" />
                </Link>
              ),
            },
          ]} />
      </div>
    </Modal>
  );
}
