import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { FileSpreadsheet, FileText } from 'lucide-react';
import clsx from 'clsx';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { columnLabel, emptyFilters, filterQuery, formatCell, formatValue, isNumericType, kpiLabel, sectionLabel } from '@/lib/analyticsReports';
import { useAuth } from '@/lib/auth';
import { ProductLines } from '@/lib/codes';
import { errorMessage } from '@/lib/errors';
import { formatDate } from '@/lib/format';
import { P } from '@/lib/permissions';
import { useToast } from '@/lib/toast';
import type { AnalyticsReportName, ReportBook, ReportDrill, ReportFilters, ReportRow, ReportSection } from '@/types/analyticsReports';
import { Button } from '@/components/ui/Button';
import { Card } from '@/components/ui/Card';
import { DataTable } from '@/components/ui/DataTable';
import { FilterBar, FilterItem } from '@/components/ui/FilterBar';
import { EnumSelect, Input } from '@/components/ui/form';
import { EmptyState, ErrorState, LoadingState } from '@/components/ui/states';
import { CustomerSelect, UserSelect } from '@/components/shared/pickers';
import { ReportDrillDialog } from './ReportDrillDialog';

type OpenDrill = { drill: ReportDrill; label: string };

/** A figure that opens its drill-down list. */
function DrillValue({ text, label, drill, onDrill }: { text: string; label: string; drill?: ReportDrill; onDrill: (d: OpenDrill) => void }) {
  if (!drill) return <>{text}</>;
  return (
    <button type="button" className="font-medium text-brand-700 underline decoration-dotted underline-offset-2 hover:decoration-solid" onClick={() => onDrill({ drill, label })}>
      {text}
    </button>
  );
}

function SectionTable({ section, onDrill }: { section: ReportSection; onDrill: (d: OpenDrill) => void }) {
  const { t } = useTranslation();
  const title = sectionLabel(section.key, section.title);
  const totals = section.totals ?? {};
  const hasTotals = section.columns.slice(1).some((c) => c.key in totals);
  const rowLabel = (r: ReportRow) => formatCell(r[section.columns[0]?.key], section.columns[0]?.type ?? 'text', section.columns[0]?.key ?? '', section.key);
  return (
    <Card title={title} bodyClassName="p-0">
      <div data-testid={`section-${section.key}`}>
        <DataTable<ReportRow> rows={section.rows} rowKey={(_, i) => i} empty={t('reportsX.noData')}
          footer={hasTotals && section.rows.length > 0 ? (
            <tfoot><tr className="bg-slate-50 font-semibold">
              {section.columns.map((c, i) => (
                <td key={c.key} className={clsx('px-3 py-2 text-sm', isNumericType(c.type) ? 'text-right' : 'text-left')}>
                  {i === 0 ? t('reportsX.total') : c.key in totals ? formatCell(totals[c.key], c.type, c.key, section.key) : ''}
                </td>
              ))}
            </tr></tfoot>
          ) : undefined}
          columns={section.columns.map((c, i) => ({
            key: c.key, header: columnLabel(c.key, c.title), align: isNumericType(c.type) ? 'right' as const : 'left' as const,
            render: (r: ReportRow) => {
              const text = formatCell(r[c.key], c.type, c.key, section.key);
              if (i === 0 && r._link) return <Link to={r._link} className="font-medium text-slate-900 hover:text-brand-700">{text}</Link>;
              return <DrillValue text={text} drill={r._drill?.[c.key]} label={`${title} · ${rowLabel(r)} · ${columnLabel(c.key, c.title)}`} onDrill={onDrill} />;
            },
          }))} />
      </div>
    </Card>
  );
}

/**
 * One analytics report (marketing / projects / tickets / renewals): filters, KPI tiles, sections. Every figure with a drill-down opens
 * the list of its records (links to their detail pages); the report and the lists export to Excel and PDF.
 */
export function AnalyticsReportTab({ report }: { report: AnalyticsReportName }) {
  const { t } = useTranslation();
  const toast = useToast();
  const { can } = useAuth();
  const [filters, setFilters] = useState<ReportFilters>(emptyFilters);
  const [drill, setDrill] = useState<OpenDrill | null>(null);
  const [busy, setBusy] = useState<'xlsx' | 'pdf' | null>(null);
  const set = (patch: Partial<ReportFilters>) => setFilters((f) => ({ ...f, ...patch }));
  const path = `reports/analytics/${report}`;
  const q = useQuery({ queryKey: ['reports', 'analytics', report, filters], queryFn: () => api.get<ReportBook>(path, filterQuery(filters)) });
  const exportAs = (format: 'xlsx' | 'pdf') => {
    setBusy(format);
    api.download(path, `${report}.${format}`, { ...filterQuery(filters), format }).catch((e) => toast.error(errorMessage(e))).finally(() => setBusy(null));
  };
  const book = q.data;
  return (
    <div className="space-y-4" data-testid={`analytics-${report}`}>
      <Card bodyClassName="p-0">
        <FilterBar onReset={() => setFilters(emptyFilters())}>
          <FilterItem label={t('common.from')} className="w-36"><Input type="date" value={filters.from} onChange={(e) => set({ from: e.target.value })} aria-label={t('common.from')} /></FilterItem>
          <FilterItem label={t('common.to')} className="w-36"><Input type="date" value={filters.to} onChange={(e) => set({ to: e.target.value })} aria-label={t('common.to')} /></FilterItem>
          {can(P.UsersView) && (
            <FilterItem label={t(`reportsX.owner.${report}`)} className="w-48">
              <UserSelect value={filters.ownerUserId} onChange={(v) => set({ ownerUserId: v })} placeholder={t('common.all')} />
            </FilterItem>
          )}
          <FilterItem label={t('reportsX.productLine')} className="w-40">
            <EnumSelect group="productLine" codes={ProductLines} placeholder={t('common.all')} value={filters.productLine} onChange={(e) => set({ productLine: e.target.value })} />
          </FilterItem>
          {can(P.CustomersView) && (
            <FilterItem label={t('reportsX.customer')} className="w-60">
              <CustomerSelect value={filters.customerId} onChange={(id) => set({ customerId: id })} />
            </FilterItem>
          )}
          <div className="ml-auto flex gap-2">
            <Button variant="secondary" loading={busy === 'xlsx'} icon={<FileSpreadsheet className="h-4 w-4" />} onClick={() => exportAs('xlsx')}>{t('reportsX.exportXlsx')}</Button>
            <Button variant="secondary" loading={busy === 'pdf'} icon={<FileText className="h-4 w-4" />} onClick={() => exportAs('pdf')}>{t('reportsX.exportPdf')}</Button>
          </div>
        </FilterBar>
      </Card>

      {q.isLoading ? <LoadingState /> : q.error || !book ? <ErrorState error={q.error} onRetry={() => void q.refetch()} /> : (
        <>
          <p className="text-xs text-slate-500" data-testid="report-period">
            {t('reportsX.period', { from: formatDate(book.from), to: formatDate(new Date(new Date(book.to).getTime() - 1)) })} · {t('reportsX.clickHint')}
          </p>
          <div className="grid grid-cols-2 gap-3 md:grid-cols-3 xl:grid-cols-5">
            {book.kpis.map((k) => {
              const label = kpiLabel(k.key, k.title);
              const value = formatValue(k.value, k.type);
              const body = (
                <>
                  <div className="text-xs leading-snug text-slate-500">{label}</div>
                  <div className="mt-1 text-xl font-semibold tabular-nums text-slate-900">{value}</div>
                </>
              );
              return k.drill ? (
                <button key={k.key} type="button" data-testid={`kpi-${k.key}`} onClick={() => setDrill({ drill: k.drill!, label })}
                  className="h-full rounded-xl border border-slate-200 bg-white p-4 text-left shadow-sm transition hover:border-brand-300 hover:shadow">{body}</button>
              ) : (
                <div key={k.key} data-testid={`kpi-${k.key}`} className="h-full rounded-xl border border-slate-200 bg-white p-4 shadow-sm">{body}</div>
              );
            })}
          </div>
          {book.sections.length === 0 ? <EmptyState message={t('reportsX.noData')} /> : book.sections.map((s) => <SectionTable key={s.key} section={s} onDrill={setDrill} />)}
          <Card title={t('reportsX.definitions')}>
            <p className="text-sm text-slate-600">{t(`reportsX.definitionText.${report}`)}</p>
          </Card>
        </>
      )}
      <ReportDrillDialog report={report} drill={drill?.drill ?? null} label={drill?.label ?? ''} filters={filters} onClose={() => setDrill(null)} />
    </div>
  );
}
