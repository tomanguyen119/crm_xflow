import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { EXECUTION_ORIGINS, executionOrigin, resultLink, type ExecutionResult, type ExecutionRow } from '@/lib/automationX';
import { formatDateTime } from '@/lib/format';
import { tx } from '@/lib/i18n-helpers';
import { useApiQuery } from '@/lib/hooks';
import { normalizeTriggerEvents, triggerLabel } from '@/lib/workflow';
import { Badge, StatusBadge } from '@/components/ui/Badge';
import { Card } from '@/components/ui/Card';
import { DataTable } from '@/components/ui/DataTable';
import { FilterItem } from '@/components/ui/FilterBar';
import { Input, Select } from '@/components/ui/form';

/** Origin of an execution: domain event, test run or manual re-run. */
export function OriginBadge({ x }: { x: Pick<ExecutionRow, 'isTestRun' | 'rerunOfExecutionId'> }) {
  const o = executionOrigin(x);
  if (o === 'EVENT') return null;
  return <Badge tone={o === 'TEST' ? 'info' : 'warning'}>{tx(`automationX.origin.${o}`)}</Badge>;
}

/** Extra filters of the execution log (date range in Vietnam calendar days, origin, trigger). */
export function ExecutionFilterItems({ filters, setFilter }: { filters: Record<string, string>; setFilter: (k: string, v: string) => void }) {
  const { t } = useTranslation();
  const meta = useApiQuery<{ triggerEvents?: unknown }>(['automation/meta'], 'automation/meta');
  const triggers = normalizeTriggerEvents(meta.data?.triggerEvents);
  return (
    <>
      <FilterItem label={t('automationX.filters.origin')} className="w-36">
        <Select name="origin" value={filters.origin ?? ''} onChange={(e) => setFilter('origin', e.target.value)}>
          <option value="">{t('common.all')}</option>
          {EXECUTION_ORIGINS.map((o) => <option key={o} value={o}>{tx(`automationX.origin.${o}`)}</option>)}
        </Select>
      </FilterItem>
      <FilterItem label={t('automation.triggerEvent')} className="w-52">
        <Select name="triggerEvent" value={filters.triggerEvent ?? ''} onChange={(e) => setFilter('triggerEvent', e.target.value)}>
          <option value="">{t('common.all')}</option>
          {triggers.map((ev) => <option key={ev.code} value={ev.code}>{triggerLabel(ev)}</option>)}
        </Select>
      </FilterItem>
      <FilterItem label={t('common.from')} className="w-36"><Input type="date" name="from" value={filters.from ?? ''} onChange={(e) => setFilter('from', e.target.value)} /></FilterItem>
      <FilterItem label={t('common.to')} className="w-36"><Input type="date" name="to" value={filters.to ?? ''} onChange={(e) => setFilter('to', e.target.value)} /></FilterItem>
    </>
  );
}

/** Records created by the execution's actions, and the re-run chain. */
export function ExecutionResultsCard({ execution, results, reruns }: { execution: ExecutionRow; results?: ExecutionResult[] | null; reruns?: ExecutionRow[] | null }) {
  const { t } = useTranslation();
  if (!results?.length && !reruns?.length && !execution.rerunOfExecutionId) return null;
  return (
    <Card className="mt-4" title={t('automationX.results.title')} bodyClassName="p-0">
      {execution.rerunOfExecutionId && (
        <p className="border-b border-slate-100 px-4 py-2 text-sm">
          {t('automationX.results.rerunOf')} <Link className="text-brand-700 hover:underline" to={`/automation/executions/${execution.rerunOfExecutionId}`}>#{execution.rerunOfExecutionId}</Link>
        </p>
      )}
      {!!results?.length && (
        <DataTable<ExecutionResult> rows={results} columns={[
          { key: 'nodeId', header: t('automation.node'), render: (r) => <code className="text-xs">{r.nodeId}</code> },
          { key: 'resultType', header: t('common.type'), render: (r) => tx(`automationX.resultType.${r.resultType}`, { defaultValue: r.resultType }) },
          { key: 'summary', header: t('automation.message'), render: (r) => {
            const to = resultLink(r);
            return to ? <Link className="text-brand-700 hover:underline" to={to}>{r.summary ?? `#${r.resultId}`}</Link> : <span>{r.summary ?? `#${r.resultId}`}</span>;
          } },
          { key: 'createdAt', header: t('common.date'), render: (r) => formatDateTime(r.createdAt) },
        ]} />
      )}
      {!!reruns?.length && (
        <>
          <div className="border-t border-slate-100 px-4 py-2 text-xs font-semibold text-slate-600">{t('automationX.results.reruns')}</div>
          <DataTable<ExecutionRow> rows={reruns} columns={[
            { key: 'id', header: '#', render: (r) => <Link className="text-brand-700 hover:underline" to={`/automation/executions/${r.id}`}>#{r.id}</Link> },
            { key: 'status', header: t('common.status'), render: (r) => <StatusBadge group="executionStatus" code={r.status} /> },
            { key: 'versionNo', header: t('automation.version'), render: (r) => `v${r.versionNo}` },
            { key: 'startedAt', header: t('automation.startedAt'), render: (r) => formatDateTime(r.startedAt) },
            { key: 'error', header: t('integration.errorMessage'), render: (r) => <span className="line-clamp-1 text-red-700">{r.error}</span> },
          ]} />
        </>
      )}
    </Card>
  );
}
