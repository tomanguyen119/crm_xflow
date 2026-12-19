import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { FileSpreadsheet, FileText } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { P } from '@/lib/permissions';
import { ProductLines } from '@/lib/codes';
import { errorMessage } from '@/lib/errors';
import { useToast } from '@/lib/toast';
import { emptyFilters, filterQuery } from '@/lib/analyticsReports';
import { Button } from '@/components/ui/Button';
import { EnumSelect, Input } from '@/components/ui/form';
import { Card, PageHeader } from '@/components/ui/Card';
import { FilterBar, FilterItem } from '@/components/ui/FilterBar';
import { ErrorState, LoadingState } from '@/components/ui/states';
import { UserSelect } from '@/components/shared/pickers';
import { ReportDrillDialog } from '@/pages/reports/analytics/ReportDrillDialog';
import { DashboardRenderer } from './DashboardRenderer';
import { MarketingEfficiencyTiles } from './MarketingEfficiencyTiles';
import type { MarketingEfficiency, ReportDrill, ReportFilters } from '@/types/analyticsReports';

type Kind = 'executive' | 'sales' | 'marketing';

/**
 * Executive / sales / marketing dashboard: filters (period, owner, product line), KPI tiles and charts whose figures open the records
 * behind them (GET dashboard/drill), and export of the whole dashboard to Excel / PDF (GET dashboard/{kind}/export).
 */
export default function DashboardPage({ kind }: { kind: Kind }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const toast = useToast();
  const [filters, setFilters] = useState<ReportFilters>(emptyFilters);
  const [drill, setDrill] = useState<{ drill: ReportDrill; label: string } | null>(null);
  const [busy, setBusy] = useState<'xlsx' | 'pdf' | null>(null);
  const set = (patch: Partial<ReportFilters>) => setFilters((f) => ({ ...f, ...patch }));
  const query = { ...filterQuery(filters), customerId: undefined };
  const q = useQuery({ queryKey: ['dashboard', kind, query], queryFn: () => api.get<unknown>(`dashboard/${kind}`, query) });
  const title = kind === 'executive' ? t('dashboard.executive') : kind === 'sales' ? t('dashboard.sales') : t('dashboard.marketing');
  const exportAs = (format: 'xlsx' | 'pdf') => {
    setBusy(format);
    api.download(`dashboard/${kind}/export`, `dashboard-${kind}.${format}`, { ...query, format })
      .catch((e) => toast.error(errorMessage(e))).finally(() => setBusy(null));
  };
  const onDrill = (d: ReportDrill, label: string) => setDrill({ drill: d, label });
  return (
    <div>
      <PageHeader
        title={title}
        actions={(
          <div className="flex gap-2">
            <Button variant="secondary" loading={busy === 'xlsx'} icon={<FileSpreadsheet className="h-4 w-4" />} onClick={() => exportAs('xlsx')}>{t('reportsMenuX.exportXlsx')}</Button>
            <Button variant="secondary" loading={busy === 'pdf'} icon={<FileText className="h-4 w-4" />} onClick={() => exportAs('pdf')}>{t('reportsMenuX.exportPdf')}</Button>
          </div>
        )}
      />
      <Card bodyClassName="p-0" className="mb-4">
        <FilterBar onReset={() => setFilters(emptyFilters())}>
          <FilterItem label={t('dashboard.from')} className="w-36"><Input type="date" aria-label={t('dashboard.from')} value={filters.from} onChange={(e) => set({ from: e.target.value })} /></FilterItem>
          <FilterItem label={t('dashboard.to')} className="w-36"><Input type="date" aria-label={t('dashboard.to')} value={filters.to} onChange={(e) => set({ to: e.target.value })} /></FilterItem>
          {can(P.UsersView) && (
            <FilterItem label={t('dashboard.owner')} className="w-48"><UserSelect value={filters.ownerUserId} onChange={(v) => set({ ownerUserId: v })} placeholder={t('common.all')} /></FilterItem>
          )}
          <FilterItem label={t('reportsMenuX.productLine')} className="w-40">
            <EnumSelect group="productLine" codes={ProductLines} placeholder={t('common.all')} value={filters.productLine} onChange={(e) => set({ productLine: e.target.value })} />
          </FilterItem>
        </FilterBar>
      </Card>
      {q.isLoading ? <LoadingState /> : q.error ? <ErrorState error={q.error} onRetry={() => void q.refetch()} /> : (
        <>
          <p className="mb-2 text-xs text-slate-500">{t('reportsMenuX.drillHint')}</p>
          {kind === 'marketing' ? (() => {
            // CPL / cost per won / open-click rates get their own tiles (linking to the marketing report) instead of a generic KPI group
            const { efficiency, ...rest } = (q.data ?? {}) as { efficiency?: MarketingEfficiency | null };
            return <><MarketingEfficiencyTiles data={efficiency} /><DashboardRenderer data={rest} onDrill={onDrill} /></>;
          })() : <DashboardRenderer data={q.data} onDrill={onDrill} />}
        </>
      )}
      <ReportDrillDialog path="dashboard/drill" drill={drill?.drill ?? null} label={drill?.label ?? ''} filters={{ ...filters, customerId: null }} onClose={() => setDrill(null)} />
    </div>
  );
}
