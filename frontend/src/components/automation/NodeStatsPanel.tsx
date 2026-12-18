import { useState } from 'react';
import { Link } from 'react-router-dom';
import { BarChart3, MessageCircleReply } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api, type Paged } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { canMarkReplied, outcomeShare, outcomeTone, type NodeRecipient, type NodeStat, type NodeStatsResult } from '@/lib/campaignNodes';
import { formatDateTime } from '@/lib/format';
import { normalizePaged, useApiMutation, useApiQuery } from '@/lib/hooks';
import { enumLabel, tx } from '@/lib/i18n-helpers';
import { P } from '@/lib/permissions';
import { Badge, StatusBadge } from '@/components/ui/Badge';
import { Button } from '@/components/ui/Button';
import { Card } from '@/components/ui/Card';
import { DataTable, Pagination } from '@/components/ui/DataTable';
import { Checkbox, Field, Input, Select } from '@/components/ui/form';
import { PromptDialog } from '@/components/ui/Modal';

const outcomeLabel = (code: string) => tx(`campaignX.outcome.${code}`, { defaultValue: code });

function OutcomeBadges({ stat, onPick }: { stat: NodeStat; onPick?: (code: string) => void }) {
  if (!stat.outcomes.length) return <span className="text-xs text-slate-400">—</span>;
  return (
    <div className="flex flex-wrap gap-1">
      {stat.outcomes.map((o) => (
        <button key={o.code} type="button" onClick={(e) => { e.stopPropagation(); onPick?.(o.code); }} className="focus:outline-none" title={`${outcomeShare(stat, o.code)}%`}>
          <Badge tone={outcomeTone(o.code)}>{outcomeLabel(o.code)}: {o.count}</Badge>
        </button>
      ))}
    </div>
  );
}

function Recipients({ workflowId, node, outcome, includeTestRuns }: { workflowId: number; node: NodeStat; outcome: string; includeTestRuns: boolean }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const [page, setPage] = useState(1);
  const [marking, setMarking] = useState<NodeRecipient | null>(null);
  const q = useApiQuery<Paged<NodeRecipient>>(['workflows', workflowId, 'node-stats', node.nodeId, 'recipients', outcome, includeTestRuns, page],
    `workflows/${workflowId}/node-stats/${encodeURIComponent(node.nodeId)}/recipients`, { outcome: outcome || undefined, includeTestRuns, page, pageSize: 20 });
  const data = q.data ? normalizePaged(q.data) : undefined;
  const mark = useApiMutation({
    fn: ({ waitId, note }: { waitId: number; note: string }) => api.post(`reply-waits/${waitId}/mark-replied`, { note: note || null }),
    invalidate: [['workflows', workflowId, 'node-stats']],
    success: t('campaignX.stats.markedReplied'),
    onSuccess: () => setMarking(null),
  });
  return (
    <div className="border-t border-slate-100" data-testid="node-recipients">
      <DataTable<NodeRecipient> rows={data?.items} loading={q.isLoading} error={q.error} onRetry={() => void q.refetch()} rowKey={(r) => r.id}
        empty={<div className="py-4 text-center text-sm text-slate-500">{t('campaignX.stats.noRecipients')}</div>} columns={[
          { key: 'recipient', header: t('campaignX.stats.recipient'), render: (r) => (
            <span>{r.recipientName ?? '—'}<span className="block text-[11px] text-slate-500">{r.recipientType ? enumLabel('entityType', r.recipientType) : ''} {r.recipientId ? `#${r.recipientId}` : ''}</span></span>
          ) },
          { key: 'outcome', header: t('campaignX.stats.outcome'), render: (r) => <span className="flex items-center gap-1"><Badge tone={outcomeTone(r.outcome)}>{outcomeLabel(r.outcome)}</Badge>{r.isTestRun && <Badge tone="neutral">{t('campaignX.stats.testRun')}</Badge>}</span> },
          { key: 'detail', header: t('campaignX.stats.detail'), render: (r) => <span className="text-xs text-slate-600">{r.detail}{r.waitDeadlineAt && r.waitStatus === 'WAITING' ? <span className="block text-[11px] text-slate-500">{t('campaignX.stats.deadline', { at: formatDateTime(r.waitDeadlineAt) })}</span> : null}</span> },
          { key: 'executionId', header: t('campaignX.stats.execution'), render: (r) => <span className="flex items-center gap-1"><Link className="text-brand-700 hover:underline" to={`/automation/executions/${r.executionId}`}>#{r.executionId}</Link><StatusBadge group="executionStatus" code={r.executionStatus} /></span> },
          { key: 'createdAt', header: t('common.date'), render: (r) => formatDateTime(r.createdAt) },
          { key: 'actions', header: '', align: 'right', render: (r) => can(P.AutomationManage) && canMarkReplied(r) && (
            <Button size="sm" variant="secondary" icon={<MessageCircleReply className="h-4 w-4" />} onClick={() => setMarking(r)}>{t('campaignX.stats.markReplied')}</Button>
          ) },
        ]} />
      {data && data.total > 20 && <Pagination page={page} pageSize={20} total={data.total} onPage={setPage} />}
      <PromptDialog open={!!marking} onClose={() => setMarking(null)} loading={mark.isPending} title={t('campaignX.stats.markRepliedTitle', { name: marking?.recipientName ?? '' })}
        label={t('campaignX.stats.markRepliedNote')} confirmLabel={t('campaignX.stats.markReplied')}
        onSubmit={(note) => marking?.waitId && mark.mutate({ waitId: marking.waitId, note })}>
        <p className="mb-2 text-sm text-slate-600">{t('campaignX.stats.markRepliedHint')}</p>
      </PromptDialog>
    </div>
  );
}

/** Per-node statistics of a workflow (visits, executions, per-recipient outcomes of the campaign nodes, recipients waiting for a reply). */
export function NodeStatsPanel({ workflowId }: { workflowId: number }) {
  const { t } = useTranslation();
  const [from, setFrom] = useState('');
  const [to, setTo] = useState('');
  const [includeTestRuns, setIncludeTestRuns] = useState(false);
  const [selected, setSelected] = useState<{ nodeId: string; outcome: string } | null>(null);
  const q = useApiQuery<NodeStatsResult>(['workflows', workflowId, 'node-stats', from, to, includeTestRuns], `workflows/${workflowId}/node-stats`,
    { from: from || undefined, to: to || undefined, includeTestRuns });
  const nodes = q.data?.nodes;
  const selectedNode = nodes?.find((n) => n.nodeId === selected?.nodeId);
  return (
    <Card className="mt-3" title={<span className="flex items-center gap-1.5"><BarChart3 className="h-4 w-4" />{t('campaignX.stats.title')}</span>} bodyClassName="p-0">
      <div className="flex flex-wrap items-end gap-3 px-4 pt-3">
        <Field label={t('common.from')}><Input type="date" name="statsFrom" value={from} onChange={(e) => setFrom(e.target.value)} /></Field>
        <Field label={t('common.to')}><Input type="date" name="statsTo" value={to} onChange={(e) => setTo(e.target.value)} /></Field>
        <div className="pb-2"><Checkbox label={t('campaignX.stats.includeTestRuns')} checked={includeTestRuns} onChange={(e) => setIncludeTestRuns(e.target.checked)} /></div>
      </div>
      <DataTable<NodeStat> rows={nodes} loading={q.isLoading} error={q.error} onRetry={() => void q.refetch()} rowKey={(n) => n.nodeId}
        onRowClick={(n) => setSelected({ nodeId: n.nodeId, outcome: '' })} rowClassName={(n) => (n.nodeId === selected?.nodeId ? 'bg-brand-50' : undefined)}
        empty={<div className="py-4 text-center text-sm text-slate-500">{t('campaignX.stats.empty')}</div>} columns={[
          { key: 'nodeId', header: t('campaignX.stats.node'), render: (n) => <span><span className="font-medium">{enumLabel('nodeType', n.nodeType)}</span> <span className="font-mono text-[11px] text-slate-400">{n.nodeId}</span></span> },
          { key: 'executions', header: t('campaignX.stats.executions'), align: 'right' },
          { key: 'visits', header: t('campaignX.stats.visits'), align: 'right' },
          { key: 'logStatuses', header: t('campaignX.stats.steps'), render: (n) => <span className="flex flex-wrap gap-1">{n.logStatuses.map((s) => <Badge key={s.code} tone={s.code === 'FAILED' ? 'danger' : s.code === 'OK' ? 'success' : 'neutral'}>{s.code}: {s.count}</Badge>)}</span> },
          { key: 'outcomes', header: t('campaignX.stats.outcomes'), render: (n) => <OutcomeBadges stat={n} onPick={(code) => setSelected({ nodeId: n.nodeId, outcome: code })} /> },
          { key: 'waitingNow', header: t('campaignX.stats.waitingNow'), align: 'right', render: (n) => (n.waitingNow ? <Badge tone="info">{n.waitingNow}</Badge> : '—') },
        ]} />
      {selectedNode && (
        <div>
          <div className="flex flex-wrap items-end gap-3 border-t border-slate-100 px-4 pt-3">
            <span className="pb-2 text-sm font-semibold">{t('campaignX.stats.recipientsOf', { node: `${enumLabel('nodeType', selectedNode.nodeType)} (${selectedNode.nodeId})` })}</span>
            <Field label={t('campaignX.stats.outcome')}>
              <Select name="outcomeFilter" value={selected?.outcome ?? ''} onChange={(e) => setSelected({ nodeId: selectedNode.nodeId, outcome: e.target.value })}>
                <option value="">{t('common.all')}</option>
                {selectedNode.outcomes.map((o) => <option key={o.code} value={o.code}>{outcomeLabel(o.code)}</option>)}
              </Select>
            </Field>
          </div>
          <Recipients key={`${selectedNode.nodeId}-${selected?.outcome}`} workflowId={workflowId} node={selectedNode} outcome={selected?.outcome ?? ''} includeTestRuns={includeTestRuns} />
        </div>
      )}
    </Card>
  );
}
