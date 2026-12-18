import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { P } from '@/lib/permissions';
import { Input } from '@/components/ui/form';
import { PageHeader } from '@/components/ui/Card';
import { FilterItem } from '@/components/ui/FilterBar';
import { ErrorState, LoadingState } from '@/components/ui/states';
import { UserSelect } from '@/components/shared/pickers';
import { DashboardRenderer } from './DashboardRenderer';
import { MarketingEfficiencyTiles } from './MarketingEfficiencyTiles';
import type { MarketingEfficiency } from '@/types/analyticsReports';

type Kind = 'executive' | 'sales' | 'marketing';

export default function DashboardPage({ kind }: { kind: Kind }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const [from, setFrom] = useState('');
  const [to, setTo] = useState('');
  const [owner, setOwner] = useState<number | null>(null);
  const query = kind === 'executive' ? {} : { from: from || undefined, to: to || undefined, ownerUserId: kind === 'sales' ? owner ?? undefined : undefined };
  const q = useQuery({ queryKey: ['dashboard', kind, query], queryFn: () => api.get<unknown>(`dashboard/${kind}`, query) });
  const title = kind === 'executive' ? t('dashboard.executive') : kind === 'sales' ? t('dashboard.sales') : t('dashboard.marketing');
  return (
    <div>
      <PageHeader
        title={title}
        actions={kind !== 'executive' && (
          <div className="flex flex-wrap items-end gap-2">
            <FilterItem label={t('dashboard.from')}><Input type="date" value={from} onChange={(e) => setFrom(e.target.value)} /></FilterItem>
            <FilterItem label={t('dashboard.to')}><Input type="date" value={to} onChange={(e) => setTo(e.target.value)} /></FilterItem>
            {kind === 'sales' && can(P.UsersView) && <FilterItem label={t('dashboard.owner')} className="w-48"><UserSelect value={owner} onChange={setOwner} placeholder={t('common.all')} /></FilterItem>}
          </div>
        )}
      />
      {q.isLoading ? <LoadingState /> : q.error ? <ErrorState error={q.error} onRetry={() => void q.refetch()} /> : kind === 'marketing' ? (() => {
        // CPL / cost per won / open-click rates get their own tiles (linking to the marketing report) instead of a generic KPI group
        const { efficiency, ...rest } = (q.data ?? {}) as { efficiency?: MarketingEfficiency | null };
        return <><MarketingEfficiencyTiles data={efficiency} /><DashboardRenderer data={rest} /></>;
      })() : <DashboardRenderer data={q.data} />}
    </div>
  );
}
