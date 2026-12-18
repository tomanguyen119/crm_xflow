import { useState } from 'react';
import { Link, useNavigate, useParams } from 'react-router-dom';
import { ArrowRight, FileText, Pencil, Trash2, Workflow } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { OpportunityStages } from '@/lib/codes';
import { formatDate, formatDateTime, formatMoney } from '@/lib/format';
import { useApiMutation, useApiQuery, usePaged } from '@/lib/hooks';
import { enumLabel } from '@/lib/i18n-helpers';
import { P } from '@/lib/permissions';
import type { Opportunity, Quotation } from '@/types/models';
import { Button } from '@/components/ui/Button';
import { Card, InfoGrid, PageHeader } from '@/components/ui/Card';
import { StatusBadge } from '@/components/ui/Badge';
import { ConfirmDialog } from '@/components/ui/Modal';
import { QueryView } from '@/components/ui/states';
import { DataTable } from '@/components/ui/DataTable';
import { ActivityTimeline } from '@/components/shared/ActivityTimeline';
import { TasksPanel } from '@/components/shared/TasksPanel';
import { FilesPanel } from '@/components/shared/FilesPanel';
import { useUserName } from '@/components/shared/pickers';
import { OpportunityFormDialog } from './OpportunityFormDialog';
import { StageDialog, type StageChange } from './StageDialog';
import { OpportunitySourceTickets } from '@/pages/support/sla/SupportSlaComponents';
import clsx from 'clsx';
import { AskAiButton } from '@/components/ai/AskAiButton';

function StageBar({ stage }: { stage: string }) {
  const idx = OpportunityStages.indexOf(stage as (typeof OpportunityStages)[number]);
  const open = OpportunityStages.filter((s) => s !== 'WON' && s !== 'LOST');
  return (
    <div className="mb-4 flex overflow-x-auto rounded-lg border border-slate-200 bg-white">
      {open.map((s, i) => (
        <div key={s} className={clsx('flex-1 whitespace-nowrap border-r border-slate-100 px-2 py-2 text-center text-xs last:border-r-0', stage === 'LOST' ? 'text-slate-400' : i < idx || stage === 'WON' ? 'bg-brand-50 text-brand-800' : i === idx ? 'bg-brand-700 font-semibold text-white' : 'text-slate-500')}>
          {enumLabel('stage', s)}
        </div>
      ))}
      <div className={clsx('whitespace-nowrap px-3 py-2 text-xs font-semibold', stage === 'WON' ? 'bg-accent-600 text-white' : stage === 'LOST' ? 'bg-slate-600 text-white' : 'text-slate-400')}>
        {stage === 'LOST' ? enumLabel('stage', 'LOST') : enumLabel('stage', 'WON')}
      </div>
    </div>
  );
}

export default function OpportunityDetailPage() {
  const { id } = useParams();
  const oppId = Number(id);
  const { t } = useTranslation();
  const { can } = useAuth();
  const nav = useNavigate();
  const userName = useUserName();
  const [dialog, setDialog] = useState<null | 'edit' | 'stage' | 'delete'>(null);
  const q = useApiQuery<Opportunity>(['opportunities', oppId], `opportunities/${oppId}`);
  const quotes = usePaged<Quotation>('quotations', { opportunityId: oppId, page: 1, pageSize: 50 }, can(P.QuotationsView));
  const stage = useApiMutation({ fn: (c: StageChange) => api.post(`opportunities/${oppId}/stage`, c), invalidate: [['opportunities']], success: t('opportunities.stageChanged'), onSuccess: () => setDialog(null) });
  const remove = useApiMutation({ fn: () => api.del(`opportunities/${oppId}`), invalidate: [['opportunities']], success: t('common.deleted'), onSuccess: () => nav('/opportunities') });
  return (
    <QueryView query={q}>
      {(o) => (
        <div>
          <PageHeader
            backTo="/opportunities"
            title={<span className="flex items-center gap-2">{o.name}<StatusBadge group="stage" code={o.stage} /></span>}
            subtitle={<>{o.code} · <Link className="text-brand-700 hover:underline" to={`/customers/${o.customerId}`}>{o.customerName ?? `#${o.customerId}`}</Link></>}
            actions={<>
              <AskAiButton entityType="OPPORTUNITY" id={o.id} label={o.code} />
              {can(P.OpportunitiesUpdate) && <Button variant="secondary" icon={<Pencil className="h-4 w-4" />} onClick={() => setDialog('edit')}>{t('common.edit')}</Button>}
              {can(P.OpportunitiesUpdate) && <Button variant="secondary" icon={<Workflow className="h-4 w-4" />} onClick={() => setDialog('stage')}>{t('opportunities.changeStage')}</Button>}
              {can(P.QuotationsCreate) && <Button icon={<FileText className="h-4 w-4" />} onClick={() => nav(`/quotations/new?customerId=${o.customerId}&opportunityId=${o.id}`)}>{t('quotations.create')}</Button>}
              {can(P.OpportunitiesDelete) && <Button variant="ghost" icon={<Trash2 className="h-4 w-4 text-red-500" />} onClick={() => setDialog('delete')} aria-label={t('common.delete')} />}
            </>}
          />
          <StageBar stage={o.stage} />
          <div className="grid grid-cols-1 gap-4 xl:grid-cols-3">
            <div className="space-y-4 xl:col-span-2">
              <Card title={t('common.details')}>
                <InfoGrid cols={3} items={[
                  { label: t('opportunities.estimatedValue'), value: formatMoney(o.estimatedValue, o.currency) },
                  { label: t('opportunities.probability'), value: `${o.probability ?? 0}%` },
                  { label: t('opportunities.weighted'), value: formatMoney(((o.estimatedValue ?? 0) * (o.probability ?? 0)) / 100, o.currency) },
                  { label: t('opportunities.expectedCloseDate'), value: formatDate(o.expectedCloseDate) },
                  { label: t('opportunities.product'), value: o.productName ?? (o.productId ? `#${o.productId}` : null) },
                  { label: t('opportunities.contact'), value: o.contactName ?? (o.contactId ? `#${o.contactId}` : null) },
                  { label: t('common.owner'), value: userName(o.ownerUserId, o.ownerName) },
                  { label: t('opportunities.lead'), value: o.leadId ? <Link className="text-brand-700 hover:underline" to={`/leads/${o.leadId}`}>#{o.leadId}</Link> : null },
                  { label: t('opportunities.closedAt'), value: formatDateTime(o.closedAt) },
                  { label: t('opportunities.needs'), value: o.needs, full: true },
                  { label: t('opportunities.competitors'), value: o.competitors, full: true },
                  ...(o.winLossReason ? [{ label: t('opportunities.winLossReason'), value: o.winLossReason, full: true }] : []),
                ]} />
              </Card>
              {can(P.QuotationsView) && (
                <Card title={t('quotations.title')} bodyClassName="p-0">
                  <DataTable<Quotation> rows={quotes.data?.items} loading={quotes.isLoading} error={quotes.error} onRowClick={(x) => nav(`/quotations/${x.id}`)} columns={[
                    { key: 'code', header: t('common.code'), render: (x) => <span className="font-mono text-xs">{x.code} v{x.versionNo}</span> },
                    { key: 'title', header: t('quotations.titleField') },
                    { key: 'status', header: t('common.status'), render: (x) => <StatusBadge group="quotationStatus" code={x.status} /> },
                    { key: 'totalAmount', header: t('quotations.totalAmount'), align: 'right', render: (x) => formatMoney(x.totalAmount, x.currency) },
                  ]} />
                </Card>
              )}
              <ActivityTimeline entityType="OPPORTUNITY" entityId={o.id} customerId={o.customerId} />
              <FilesPanel entityType="OPPORTUNITY" entityId={o.id} canUpload={can(P.OpportunitiesUpdate)} />
            </div>
            <div className="space-y-4">
              <OpportunitySourceTickets opportunityId={o.id} />
              <Card title={t('opportunities.stageHistory')}>
                {(o.stageHistory ?? []).length === 0 ? <p className="text-sm text-slate-500">{t('common.empty')}</p> : (
                  <ol className="space-y-3">
                    {[...(o.stageHistory ?? [])].sort((a, b) => b.changedAt.localeCompare(a.changedAt)).map((h) => (
                      <li key={h.id} className="text-sm">
                        <div className="flex flex-wrap items-center gap-1">
                          {h.fromStage ? <StatusBadge group="stage" code={h.fromStage} /> : <span className="text-xs text-slate-400">—</span>}
                          <ArrowRight className="h-3 w-3 text-slate-400" />
                          <StatusBadge group="stage" code={h.toStage} />
                        </div>
                        <div className="mt-0.5 text-xs text-slate-500">{formatDateTime(h.changedAt)} · {h.changedByName ?? userName(h.changedBy)}</div>
                        {h.note && <div className="text-xs text-slate-600">{h.note}</div>}
                      </li>
                    ))}
                  </ol>
                )}
              </Card>
              <TasksPanel entityType="OPPORTUNITY" entityId={o.id} />
            </div>
          </div>
          <OpportunityFormDialog open={dialog === 'edit'} onClose={() => setDialog(null)} opportunity={o} />
          <StageDialog open={dialog === 'stage'} onClose={() => setDialog(null)} currentStage={o.stage} canReopen={can(P.OpportunitiesReopen)} loading={stage.isPending} onSubmit={(c) => stage.mutate(c)} />
          <ConfirmDialog open={dialog === 'delete'} onClose={() => setDialog(null)} danger loading={remove.isPending} onConfirm={() => remove.mutate()} />
        </div>
      )}
    </QueryView>
  );
}
