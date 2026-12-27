import { useState } from 'react';
import { Link, useNavigate, useParams } from 'react-router-dom';
import { ArrowRightLeft, Copy, GitMerge, Pencil, RefreshCw, Trash2, UserPlus, Workflow } from 'lucide-react';
import clsx from 'clsx';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { formatDateTime, formatMoney } from '@/lib/format';
import { useApiMutation, useApiQuery } from '@/lib/hooks';
import { tx, useEnumLabel } from '@/lib/i18n-helpers';
import { canConvertLead } from '@/lib/leads';
import { P } from '@/lib/permissions';
import type { Lead, ScoreReason } from '@/types/models';
import { Button } from '@/components/ui/Button';
import { Card, InfoGrid, PageHeader } from '@/components/ui/Card';
import { GradeBadge, StatusBadge } from '@/components/ui/Badge';
import { ConfirmDialog } from '@/components/ui/Modal';
import { QueryView } from '@/components/ui/states';
import { ActivityTimeline } from '@/components/shared/ActivityTimeline';
import { TasksPanel } from '@/components/shared/TasksPanel';
import { FilesPanel } from '@/components/shared/FilesPanel';
import { TrialsPanel } from '@/components/integrationX/TrialsPanel';
import { useUserName } from '@/components/shared/pickers';
import { LeadFormDialog } from './LeadFormDialog';
import { QualificationBadge } from './LeadQualification';
import { CurrentTags } from '../marketing/TagsPage';
import { AssignDialog, ConvertDialog, DuplicatesDialog, StatusDialog } from './LeadActions';
import { LeadEnrichmentCard, LeadMergeDialog, LeadNurturePanel } from '@/pages/nurture/LeadNurturePanels';
import { LeadNurturePerms } from '@/lib/permissions';

function parseReasons(lead: Lead & { scoreReasonsJson?: string | null }): ScoreReason[] {
  if (lead.scoreReasons?.length) return lead.scoreReasons;
  if (lead.scoreReasonsJson) {
    try {
      return JSON.parse(lead.scoreReasonsJson) as ScoreReason[];
    } catch {
      return [];
    }
  }
  return [];
}

function ScoreCard({ lead }: { lead: Lead }) {
  const { t } = useTranslation();
  const reasons = parseReasons(lead);
  const score = lead.score ?? null;
  const color = lead.grade === 'HOT' ? 'text-red-600' : lead.grade === 'WARM' ? 'text-amber-600' : 'text-sky-700';
  return (
    <Card title={t('leads.score')}>
      {score === null ? <p className="text-sm text-slate-500">{t('leads.noScore')}</p> : (
        <>
          <div className="flex items-end gap-3">
            <span className={clsx('text-4xl font-bold tabular-nums', color)}>{score}</span>
            <span className="pb-1 text-sm text-slate-400">/ 100</span>
            <span className="pb-1.5"><GradeBadge grade={lead.grade} /></span>
            <span className="pb-1.5" data-testid="lead-qualification"><QualificationBadge value={lead.qualification} /></span>
          </div>
          <div className="mt-2 h-2 rounded-full bg-slate-100"><div className="h-2 rounded-full bg-brand-600" style={{ width: `${Math.min(100, Math.max(0, score))}%` }} /></div>
          {lead.scoredAt && <p className="mt-1 text-xs text-slate-500">{t('leads.scoredAt', { date: formatDateTime(lead.scoredAt) })}</p>}
          {reasons.length > 0 && (
            <div className="mt-4">
              <div className="mb-1 text-xs font-semibold uppercase text-slate-500">{t('leads.scoreReasons')}</div>
              <ul className="space-y-2">
                {reasons.map((r, i) => (
                  <li key={i} className="text-sm">
                    <div className="flex justify-between gap-2"><span className="font-medium text-slate-700">{tx(`leads.criteria.${r.criterion}`, { defaultValue: r.criterion })}</span><span className="tabular-nums text-slate-600">{r.points}/{r.maxPoints}</span></div>
                    <div className="mt-0.5 h-1 rounded bg-slate-100"><div className="h-1 rounded bg-accent-500" style={{ width: `${r.maxPoints ? (100 * r.points) / r.maxPoints : 0}%` }} /></div>
                    <div className="text-xs text-slate-500">{r.explanation}</div>
                  </li>
                ))}
              </ul>
            </div>
          )}
        </>
      )}
    </Card>
  );
}

export default function LeadDetailPage() {
  const { id } = useParams();
  const leadId = Number(id);
  const { t } = useTranslation();
  const label = useEnumLabel();
  const { can } = useAuth();
  const nav = useNavigate();
  const userName = useUserName();
  const q = useApiQuery<Lead>(['leads', leadId], `leads/${leadId}`);
  const [dialog, setDialog] = useState<null | 'edit' | 'assign' | 'status' | 'convert' | 'dups' | 'delete' | 'merge'>(null);
  const rescore = useApiMutation({ fn: () => api.post<Lead | { score: number }>(`leads/${leadId}/rescore`), invalidate: [['leads']], success: (r) => t('leads.rescored', { score: (r as { score?: number })?.score ?? '' }) });
  const remove = useApiMutation({ fn: () => api.del(`leads/${leadId}`), invalidate: [['leads']], success: t('common.deleted'), onSuccess: () => nav('/leads') });
  const close = () => setDialog(null);

  return (
    <QueryView query={q}>
      {(lead) => (
        <div>
          <PageHeader
            backTo="/leads"
            title={<span className="flex flex-wrap items-center gap-2">{lead.fullName || lead.companyName || lead.code}<StatusBadge group="leadStatus" code={lead.status} /><GradeBadge score={lead.score} grade={lead.grade} /></span>}
            subtitle={[lead.code, lead.companyName].filter(Boolean).join(' · ')}
            actions={<>
              {can(P.LeadsUpdate) && <Button variant="secondary" icon={<Pencil className="h-4 w-4" />} onClick={() => setDialog('edit')}>{t('common.edit')}</Button>}
              {can(P.LeadsAssign) && <Button variant="secondary" icon={<UserPlus className="h-4 w-4" />} onClick={() => setDialog('assign')}>{t('leads.assign')}</Button>}
              {can(P.LeadsUpdate) && <Button variant="secondary" icon={<Workflow className="h-4 w-4" />} onClick={() => setDialog('status')} disabled={lead.status === 'CONVERTED'}>{t('leads.changeStatus')}</Button>}
              {can(P.LeadsUpdate) && <Button variant="secondary" icon={<RefreshCw className="h-4 w-4" />} loading={rescore.isPending} onClick={() => rescore.mutate()}>{t('leads.rescore')}</Button>}
              <Button variant="secondary" icon={<Copy className="h-4 w-4" />} onClick={() => setDialog('dups')}>{t('leads.duplicates')}</Button>
              {can(LeadNurturePerms.LeadsMerge) && !lead.mergedIntoLeadId && <Button variant="secondary" icon={<GitMerge className="h-4 w-4" />} onClick={() => setDialog('merge')}>{t('leadNurture.merge')}</Button>}
              {can(P.LeadsConvert) && canConvertLead(lead.status) && <Button icon={<ArrowRightLeft className="h-4 w-4" />} onClick={() => setDialog('convert')}>{t('leads.convert')}</Button>}
              {can(P.LeadsDelete) && <Button variant="ghost" icon={<Trash2 className="h-4 w-4 text-red-500" />} onClick={() => setDialog('delete')} aria-label={t('common.delete')} />}
            </>}
          />
          {lead.mergedIntoLeadId && <p className="mb-4 rounded-md bg-amber-50 p-3 text-sm text-amber-800">{t('leadNurture.mergedInto')} <Link className="font-medium underline" to={`/leads/${lead.mergedIntoLeadId}`}>#{lead.mergedIntoLeadId}</Link></p>}
          <div className="grid grid-cols-1 gap-4 xl:grid-cols-3">
            <div className="space-y-4 xl:col-span-2">
              <Card title={t('leads.info')}>
                <InfoGrid cols={3} items={[
                  { label: t('leads.fullName'), value: lead.fullName },
                  { label: t('common.phone'), value: lead.phone },
                  { label: t('common.email'), value: lead.email },
                  { label: t('leads.jobTitle'), value: lead.jobTitle },
                  { label: t('leads.companyName'), value: lead.companyName },
                  { label: t('leads.taxCode'), value: lead.taxCode },
                  { label: t('leads.industry'), value: lead.industry },
                  { label: t('leads.companySize'), value: lead.companySize },
                  { label: t('leads.employeeCount'), value: lead.employeeCount },
                  { label: t('leads.province'), value: lead.province },
                  { label: t('common.address'), value: lead.address },
                  { label: t('leads.website'), value: lead.website },
                  ...(lead.companyDomain ? [{ label: t('leadNurture.companyDomain'), value: lead.companyDomain }] : []),
                  { label: t('leads.productLine'), value: label('productLine', lead.productLine) },
                  { label: t('leads.product'), value: lead.productName ?? (lead.productId ? `#${lead.productId}` : null) },
                  { label: t('leads.budget'), value: lead.budget ? formatMoney(lead.budget) : null },
                  { label: t('leads.requestType'), value: label('requestType', lead.requestType) },
                  { label: t('leads.priority'), value: <StatusBadge group="priority" code={lead.priority} /> },
                  { label: t('leads.owner'), value: lead.ownerUserId ? userName(lead.ownerUserId, lead.ownerName) : t('common.unassigned') },
                  { label: t('leads.hasDecisionMaker'), value: lead.hasDecisionMaker === null || lead.hasDecisionMaker === undefined ? null : lead.hasDecisionMaker ? t('common.yes') : t('common.no') },
                  { label: t('leads.marketingConsent'), value: lead.marketingConsent ? t('common.yes') : t('common.no') },
                  { label: t('leads.registeredAt'), value: formatDateTime(lead.registeredAt ?? lead.createdAt) },
                  { label: t('leads.lastActivityAt'), value: formatDateTime(lead.lastActivityAt) },
                  ...(lead.unqualifiedReason ? [{ label: t('leads.unqualifiedReason'), value: lead.unqualifiedReason, full: true }] : []),
                  ...(lead.duplicateOfLeadId ? [{ label: t('leads.duplicateOf'), value: <Link className="text-brand-700 hover:underline" to={`/leads/${lead.duplicateOfLeadId}`}>#{lead.duplicateOfLeadId}</Link> }] : []),
                  ...(lead.customerId ? [{ label: t('customers.title'), value: <Link className="text-brand-700 hover:underline" to={`/customers/${lead.customerId}`}>{t('leads.openCustomer')}</Link> }] : []),
                  ...(lead.convertedOpportunityId ? [{ label: t('opportunities.title'), value: <Link className="text-brand-700 hover:underline" to={`/opportunities/${lead.convertedOpportunityId}`}>{t('leads.openOpportunity')}</Link> }] : []),
                  { label: t('leads.needs'), value: lead.needs, full: true },
                  { label: t('leads.message'), value: lead.message && <span className="whitespace-pre-wrap">{lead.message}</span>, full: true },
                ]} />
              </Card>
              <ActivityTimeline entityType="LEAD" entityId={lead.id} customerId={lead.customerId} />
              <TasksPanel entityType="LEAD" entityId={lead.id} />
              <TrialsPanel leadId={lead.id} />
              <FilesPanel entityType="LEAD" entityId={lead.id} canUpload={can(P.LeadsUpdate)} />
            </div>
            <div className="space-y-4">
              <ScoreCard lead={lead} />
              {can(LeadNurturePerms.NurtureView) && <LeadNurturePanel leadId={lead.id} />}
              <LeadEnrichmentCard leadId={lead.id} />
              <Card title={t('leads.utm')}>
                <InfoGrid cols={1} items={[
                  { label: t('leads.sourceChannel'), value: label('sourceChannel', lead.sourceChannel) },
                  { label: t('leads.sourceWebsite'), value: lead.sourceWebsite },
                  ...(can(P.CampaignsView) ? [{ label: t('leads.tags'), value: <CurrentTags entityType="LEAD" id={lead.id} /> }] : []),
                  { label: t('leads.landingPage'), value: lead.landingPage },
                  { label: t('leads.referrer'), value: lead.referrer },
                  { label: 'utm_source', value: lead.utmSource },
                  { label: 'utm_medium', value: lead.utmMedium },
                  { label: 'utm_campaign', value: lead.utmCampaign },
                  { label: 'utm_content', value: lead.utmContent },
                  { label: 'utm_term', value: lead.utmTerm },
                ]} />
              </Card>
            </div>
          </div>
          <LeadFormDialog open={dialog === 'edit'} onClose={close} lead={lead} />
          <AssignDialog open={dialog === 'assign'} onClose={close} lead={lead} />
          <StatusDialog open={dialog === 'status'} onClose={close} lead={lead} />
          <ConvertDialog open={dialog === 'convert'} onClose={close} lead={lead} />
          <DuplicatesDialog open={dialog === 'dups'} onClose={close} lead={lead} />
          <LeadMergeDialog open={dialog === 'merge'} onClose={close} lead={lead} />
          <ConfirmDialog open={dialog === 'delete'} onClose={close} danger loading={remove.isPending} onConfirm={() => remove.mutate()} />
        </div>
      )}
    </QueryView>
  );
}
