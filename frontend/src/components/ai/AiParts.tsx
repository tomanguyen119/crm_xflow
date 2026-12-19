import { useState, type ReactNode } from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { AlertTriangle, Ban, Check, CheckCircle2, ChevronDown, ChevronRight, CircleAlert, ExternalLink, ShieldAlert, Wrench, X, XCircle } from 'lucide-react';
import clsx from 'clsx';
import { api, ApiError } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { actionPreview, AI_ERROR_CODES, budgetUsed, citationLabel, orgBudgetUsed, parseAnswer, recordRoute, type PreviewRow } from '@/lib/ai';
import type { TurnProgress } from '@/lib/aiStream';
import { errorMessage } from '@/lib/errors';
import { formatDate, formatDateTime, formatNumber } from '@/lib/format';
import { useApiMutation } from '@/lib/hooks';
import { enumLabel, tx, useEnumLabel, type EnumGroup } from '@/lib/i18n-helpers';
import { P } from '@/lib/permissions';
import { useToast } from '@/lib/toast';
import type { AgentAction, AiBudget, RecordRef, ToolCall } from '@/types/ai';
import { Badge, StatusBadge } from '@/components/ui/Badge';
import { Button } from '@/components/ui/Button';
import { PromptDialog } from '@/components/ui/Modal';
import { Spinner } from '@/components/ui/states';

/** Localised message for an AI endpoint error (business codes, 409 busy), falling back to the generic mapping. */
export function aiErrorMessage(err: unknown): string {
  if (err instanceof ApiError) {
    if (err.code && (AI_ERROR_CODES as readonly string[]).includes(err.code)) return tx(`ai.errors.${err.code}`);
    if (err.status === 409) return tx('ai.errors.busy');
  }
  return errorMessage(err);
}

export function RecordLink({ entityType, id, label }: { entityType: string; id: number; label?: string | null }) {
  const to = recordRoute(entityType, id);
  const text = label || `${entityType}#${id}`;
  const title = `${enumLabel('entityType', entityType)} ${text}`;
  return to
    ? <Link to={to} title={title} className="inline-flex items-center gap-0.5 rounded bg-brand-50 px-1 font-medium text-brand-700 hover:underline">{text}</Link>
    : <span title={title} className="rounded bg-slate-100 px-1 text-slate-700">{text}</span>;
}

/** Answer text with `[TYPE#id]` citations rendered as links to verified records and flagged when unverified. */
export function AnswerText({ text, citations }: { text: string | null | undefined; citations: RecordRef[] }) {
  const { t } = useTranslation();
  const segs = parseAnswer(text, citations);
  return (
    <div className="whitespace-pre-wrap break-words text-sm leading-relaxed text-slate-800" data-testid="ai-answer">
      {segs.map((s, i) => {
        if (s.kind === 'text') return <span key={i}>{s.text}</span>;
        if (!s.verified) {
          return (
            <span key={i} title={t('ai.citationUnverified')} data-testid="citation-unverified"
              className="inline-flex items-center gap-0.5 rounded bg-amber-100 px-1 font-mono text-xs text-amber-900">
              <AlertTriangle className="h-3 w-3" />{s.raw}
            </span>
          );
        }
        const label = citationLabel(s);
        const title = [enumLabel('entityType', s.entityType), s.ref?.code, s.ref?.label].filter(Boolean).join(' · ');
        return s.to
          ? <Link key={i} to={s.to} title={title} data-testid="citation-link" className="inline-flex items-center gap-0.5 rounded bg-brand-50 px-1 font-medium text-brand-700 hover:underline">{label}<ExternalLink className="h-3 w-3" /></Link>
          : <span key={i} title={title} className="rounded bg-slate-100 px-1 font-medium text-slate-700">{label}</span>;
      })}
    </div>
  );
}

/** Notice for a non-COMPLETED turn outcome. */
export function OutcomeNotice({ outcome, refusalCategory }: { outcome?: string | null; refusalCategory?: string | null }) {
  const { t } = useTranslation();
  if (!outcome || outcome === 'COMPLETED') return null;
  const danger = outcome === 'REFUSED' || outcome === 'ERROR';
  return (
    <div role="alert" data-testid="ai-outcome" className={clsx('mt-2 flex items-start gap-2 rounded-md border p-2 text-sm',
      danger ? 'border-red-200 bg-red-50 text-red-800' : 'border-amber-200 bg-amber-50 text-amber-900')}>
      {danger ? <Ban className="mt-0.5 h-4 w-4 shrink-0" /> : <CircleAlert className="mt-0.5 h-4 w-4 shrink-0" />}
      <div>
        <div className="font-semibold">{enumLabel('aiOutcome', outcome)}</div>
        <div>{tx(`ai.outcome.${outcome}`, { defaultValue: '' })}</div>
        {refusalCategory && <div className="text-xs opacity-80">{t('ai.refusalCategory', { category: refusalCategory })}</div>}
      </div>
    </div>
  );
}

export function GroundingWarnings({ numbers, citations }: { numbers: string[]; citations: string[] }) {
  const { t } = useTranslation();
  if (!numbers.length && !citations.length) return null;
  return (
    <div className="mt-2 space-y-1 rounded-md border border-amber-200 bg-amber-50 p-2 text-xs text-amber-900" data-testid="ai-unverified">
      {numbers.length > 0 && <div className="flex gap-1.5"><AlertTriangle className="h-3.5 w-3.5 shrink-0" />{t('ai.unverifiedNumbers', { list: numbers.join(', ') })}</div>}
      {citations.length > 0 && <div className="flex gap-1.5"><AlertTriangle className="h-3.5 w-3.5 shrink-0" />{t('ai.unverifiedCitations', { list: citations.join(', ') })}</div>}
    </div>
  );
}

/**
 * Answer withheld by the BLOCK grounding mode: the notice (the message's display text), the figures / citations the data did not
 * support and, for admins with AI settings permission only (the API sends `withheldText` to them alone), the original answer.
 */
export function WithheldAnswer({ notice, numbers, citations, original, originalCitations }: {
  notice: string | null | undefined; numbers: string[]; citations: string[]; original?: string | null; originalCitations: RecordRef[];
}) {
  const { t } = useTranslation();
  const [open, setOpen] = useState(false);
  return (
    <div role="alert" data-testid="ai-withheld" className="space-y-2 text-sm text-amber-950">
      <div className="flex items-center gap-2 font-semibold"><ShieldAlert className="h-4 w-4 shrink-0 text-amber-700" />{t('ai.withheldTitle')}</div>
      {notice && <p className="whitespace-pre-wrap break-words">{notice}</p>}
      {(numbers.length > 0 || citations.length > 0) && (
        <ul className="space-y-1 rounded-md bg-amber-100/70 p-2 text-xs" data-testid="ai-withheld-list">
          {numbers.length > 0 && <li className="flex gap-1.5"><AlertTriangle className="h-3.5 w-3.5 shrink-0" />{t('ai.withheldNumbers', { list: numbers.join(', ') })}</li>}
          {citations.length > 0 && <li className="flex gap-1.5"><AlertTriangle className="h-3.5 w-3.5 shrink-0" />{t('ai.withheldCitations', { list: citations.join(', ') })}</li>}
        </ul>
      )}
      {original != null && (
        <div className="text-xs">
          <button type="button" onClick={() => setOpen((o) => !o)} aria-expanded={open} className="inline-flex items-center gap-1 font-medium text-amber-800 hover:text-amber-950">
            {open ? <ChevronDown className="h-3.5 w-3.5" /> : <ChevronRight className="h-3.5 w-3.5" />}{t('ai.originalAnswer')}
          </button>
          {open && <div className="mt-1 rounded-md border border-dashed border-amber-300 bg-white p-2" data-testid="ai-withheld-original"><AnswerText text={original} citations={originalCitations} /></div>}
        </div>
      )}
    </div>
  );
}

/** Localised label of an agent tool (falls back to the tool name). */
export function toolLabel(tool: string): string {
  return tx(`ai.toolLabel.${tool}`, { defaultValue: tool });
}

/** Live progress of a running turn (from the event stream): current phase and the tool steps with their record counts. */
export function TurnProgressView({ progress }: { progress: TurnProgress }) {
  const { t } = useTranslation();
  const phase = progress.phase === 'tool' && progress.tool ? t('ai.progress.tool', { tool: toolLabel(progress.tool) }) : tx(`ai.progress.${progress.phase}`);
  return (
    <div className="space-y-1.5 text-sm text-slate-600" data-testid="ai-progress" aria-live="polite">
      <div className="flex items-center gap-2"><Spinner className="h-4 w-4" /><span data-testid="ai-phase">{phase}</span></div>
      {progress.steps.length > 0 && (
        <ol className="ml-2 space-y-0.5 border-l-2 border-slate-200 pl-3 text-xs" data-testid="ai-steps">
          {progress.steps.map((s, i) => (
            <li key={i} className="flex items-center gap-1.5">
              {s.state === 'running' ? <Spinner className="h-3 w-3" /> : s.state === 'error' ? <XCircle className="h-3.5 w-3.5 text-red-500" /> : <CheckCircle2 className="h-3.5 w-3.5 text-accent-600" />}
              <span className="text-slate-700">{toolLabel(s.tool)}</span>
              <span className={clsx(s.state === 'error' ? 'text-red-600' : 'text-slate-400')}>
                {s.state === 'running' ? t('ai.stepRunning') : s.state === 'error' ? t('ai.toolError') : s.recordCount != null ? t('ai.stepRecords', { count: s.recordCount, formatted: formatNumber(s.recordCount) }) : ''}
              </span>
            </li>
          ))}
        </ol>
      )}
    </div>
  );
}

/** Collapsible list of the tool calls of a turn. */
export function ToolTrace({ calls }: { calls: ToolCall[] }) {
  const { t } = useTranslation();
  const [open, setOpen] = useState(false);
  const [expanded, setExpanded] = useState<number | null>(null);
  if (!calls.length) return null;
  const errors = calls.filter((c) => c.isError).length;
  return (
    <div className="mt-2 text-xs" data-testid="tool-trace">
      <button type="button" onClick={() => setOpen((o) => !o)} aria-expanded={open} className="inline-flex items-center gap-1 text-slate-500 hover:text-slate-800">
        {open ? <ChevronDown className="h-3.5 w-3.5" /> : <ChevronRight className="h-3.5 w-3.5" />}
        <Wrench className="h-3.5 w-3.5" />{t('ai.toolTrace', { count: calls.length })}
        {errors > 0 && <Badge tone="danger">{t('ai.toolError')}: {errors}</Badge>}
      </button>
      {open && (
        <ol className="mt-1 space-y-1 border-l-2 border-slate-200 pl-3">
          {calls.map((c) => (
            <li key={c.id} className={clsx('rounded-md border p-2', c.isError ? 'border-red-200 bg-red-50' : 'border-slate-200 bg-slate-50')}>
              <button type="button" className="flex w-full items-center gap-2 text-left" onClick={() => setExpanded(expanded === c.id ? null : c.id)}>
                <span className="font-mono font-semibold text-slate-800">{c.toolName}</span>
                {c.isError && <Badge tone="danger">{t('ai.toolError')}</Badge>}
                <span className="ml-auto tabular-nums text-slate-500">{t('ai.duration', { ms: formatNumber(c.durationMs) })}</span>
              </button>
              {c.resultSummary && <div className="mt-1 text-slate-700">{c.resultSummary}</div>}
              {expanded === c.id && (
                <div className="mt-1 space-y-1">
                  <div className="text-slate-500">{t('ai.arguments')}</div>
                  <pre className="max-h-48 overflow-auto rounded bg-white p-2 font-mono text-[11px] text-slate-700">{JSON.stringify(c.arguments, null, 2)}</pre>
                  {c.records.length > 0 && (
                    <div className="flex flex-wrap items-center gap-1"><span className="text-slate-500">{t('ai.records')}:</span>
                      {c.records.map((r) => <RecordLink key={`${r.entityType}#${r.id}`} entityType={r.entityType} id={r.id} label={r.code || r.label} />)}
                    </div>
                  )}
                </div>
              )}
            </li>
          ))}
        </ol>
      )}
    </div>
  );
}

export function UsageMeter({ budget }: { budget: AiBudget | undefined }) {
  const { t } = useTranslation();
  if (!budget) return null;
  const used = budgetUsed(budget);
  return (
    <div className="space-y-1 text-xs text-slate-600" data-testid="ai-usage">
      <div className="font-medium text-slate-700">{t('ai.usage')}</div>
      <div className="h-2 overflow-hidden rounded-full bg-slate-200">
        <div className={clsx('h-full', used >= 0.9 ? 'bg-red-500' : used >= 0.7 ? 'bg-amber-500' : 'bg-accent-500')} style={{ width: `${used * 100}%` }} />
      </div>
      <div>{t('ai.usedOf', { used: formatNumber(budget.usedToday), budget: formatNumber(budget.dailyBudget) })}</div>
      <div className={clsx(budget.remaining <= 0 && 'font-semibold text-red-600')}>{t('ai.remaining', { count: Math.max(0, budget.remaining), formatted: formatNumber(Math.max(0, budget.remaining)) })}</div>
      {budget.orgLimit > 0 && <OrgUsage budget={budget} />}
      <div className="text-slate-400">{t('ai.maxIterations', { count: budget.maxToolIterations })}</div>
    </div>
  );
}

function OrgUsage({ budget }: { budget: AiBudget }) {
  const { t } = useTranslation();
  const used = orgBudgetUsed(budget);
  const left = Math.max(0, budget.orgRemaining ?? budget.orgLimit - budget.orgUsed);
  return (
    <div className="space-y-1 border-t border-slate-100 pt-2" data-testid="ai-usage-org">
      <div className="font-medium text-slate-700">{t('ai.usageOrg')}</div>
      <div className="h-2 overflow-hidden rounded-full bg-slate-200">
        <div className={clsx('h-full', used >= 0.9 ? 'bg-red-500' : used >= 0.7 ? 'bg-amber-500' : 'bg-brand-500')} style={{ width: `${used * 100}%` }} />
      </div>
      <div>{t('ai.orgUsedOf', { used: formatNumber(budget.orgUsed), budget: formatNumber(budget.orgLimit) })}</div>
      <div className={clsx(left <= 0 && 'font-semibold text-red-600')}>{t('ai.orgRemaining', { formatted: formatNumber(left) })}</div>
    </div>
  );
}

const VALUE_GROUPS: Record<string, EnumGroup> = {
  status: 'leadStatus', priority: 'priority', activityType: 'activityType', channel: 'channel', quotationType: 'quotationType', purpose: 'purpose',
  ticketType: 'ticketType', ticketPriority: 'ticketPriority', ticketImpact: 'ticketPriority',
};

function PreviewValue({ row, value }: { row: PreviewRow; value: unknown }) {
  const { t } = useTranslation();
  const label = useEnumLabel();
  if (value === null || value === undefined || value === '') {
    return <span className="text-slate-400">{row.label === 'assignee' ? t('ai.assigneeDefault') : '—'}</span>;
  }
  if (row.label === 'owner' && typeof value === 'number') return <>{t('ai.userId', { id: value })}</>;
  if (VALUE_GROUPS[row.label]) return <>{label(VALUE_GROUPS[row.label], String(value))}</>;
  if (row.label === 'visibility') return <>{tx(`aiX.visibility.${String(value)}`, { defaultValue: String(value) })}</>;
  if (row.label === 'validUntil' && typeof value === 'string') return <>{formatDate(value)}</>;
  if (row.label === 'taskType') return <>{tx(`enums.taskType.${String(value)}`, { defaultValue: String(value) })}</>;
  if ((row.label === 'dueAt' || row.label === 'activityAt') && typeof value === 'string') return <>{formatDateTime(value)}</>;
  return row.multiline ? <div className="whitespace-pre-wrap break-words">{String(value)}</div> : <>{String(value)}</>;
}

/** What the action will do: label/value rows, with "current → proposed" when it changes a value. */
export function ActionPreview({ action }: { action: AgentAction }) {
  const { t } = useTranslation();
  const rows = actionPreview(action);
  return (
    <dl className="grid grid-cols-[minmax(7rem,auto)_1fr] gap-x-3 gap-y-1 text-sm" data-testid="action-preview">
      {rows.map((r) => (
        <div key={r.label} className="contents">
          <dt className="text-slate-500">{tx(`ai.preview.${r.label}`, { defaultValue: tx(`aiX.preview.${r.label}`, { defaultValue: tx(`supportX.aiPreview.${r.label}`, { defaultValue: r.label }) }) })}</dt>
          <dd className="min-w-0 text-slate-800">
            {'from' in r ? (
              r.multiline ? (
                <div className="grid gap-2 md:grid-cols-2">
                  <div className="rounded border border-red-200 bg-red-50 p-2"><div className="mb-0.5 text-xs text-red-700">{t('ai.current')}</div><PreviewValue row={r} value={r.from} /></div>
                  <div className="rounded border border-emerald-200 bg-emerald-50 p-2"><div className="mb-0.5 text-xs text-emerald-700">{t('ai.proposed')}</div><PreviewValue row={r} value={r.to} /></div>
                </div>
              ) : (
                <span className="inline-flex flex-wrap items-center gap-1.5">
                  <span className="text-slate-500 line-through"><PreviewValue row={r} value={r.from} /></span>→<b><PreviewValue row={r} value={r.to} /></b>
                </span>
              )
            ) : <PreviewValue row={r} value={r.to} />}
          </dd>
        </div>
      ))}
    </dl>
  );
}

/** Confirm/reject with meaningful 403/404/409 messages. */
function useActionDecision(action: AgentAction, onDone?: () => void) {
  const { t } = useTranslation();
  const toast = useToast();
  const invalidate = [['ai/actions'], ['ai', 'conversation'], ['ai', 'action']];
  const onError = (err: unknown) => {
    if (err instanceof ApiError) {
      if (err.status === 409) toast.error(t('ai.alreadyDecided'));
      else if (err.status === 404) toast.error(t('ai.actionNotFound'));
      else if (err.status === 403) toast.error(t('ai.actionForbidden', { detail: err.problem?.detail || err.message }));
      else return false;
      onDone?.();
      return true;
    }
    return false;
  };
  const confirm = useApiMutation({
    fn: (note: string) => api.post<AgentAction>(`ai/actions/${action.id}/confirm`, { note: note || null }),
    success: false, invalidate, onError: (e) => { const r = onError(e); return r; },
    onSuccess: (r) => {
      if (r.status === 'FAILED') toast.error(r.error || enumLabel('aiActionStatus', 'FAILED'));
      else toast.success(r.status === 'CONFIRMED' ? t('ai.messageQueued') : t('ai.executed'));
      onDone?.();
    },
  });
  const reject = useApiMutation({
    fn: (note: string) => api.post<AgentAction>(`ai/actions/${action.id}/reject`, { note: note || null }),
    success: t('ai.rejected'), invalidate, onError, onSuccess: () => onDone?.(),
  });
  return { confirm, reject };
}

export function ActionCard({ action, showConversation, compact }: { action: AgentAction; showConversation?: boolean; compact?: boolean }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const [mode, setMode] = useState<'confirm' | 'reject' | null>(null);
  const { confirm, reject } = useActionDecision(action, () => setMode(null));
  const pending = action.status === 'PROPOSED';
  const mayDecide = pending && can(P.AiActionsConfirm);
  let footer: ReactNode = null;
  if (mayDecide) {
    footer = (
      <div className="flex flex-wrap items-center gap-2">
        <Button size="sm" icon={<Check className="h-4 w-4" />} disabled={!action.canConfirm} onClick={() => setMode('confirm')}>{t('ai.confirm')}</Button>
        <Button size="sm" variant="secondary" icon={<X className="h-4 w-4" />} onClick={() => setMode('reject')}>{t('ai.reject')}</Button>
        {!action.canConfirm && <span className="text-xs text-amber-700">{t('ai.noConfirmPermission')}: <span className="font-mono">{action.requiredPermissions.join(', ')}</span></span>}
      </div>
    );
  }
  return (
    <div className={clsx('rounded-lg border bg-white shadow-sm', pending ? 'border-amber-300' : 'border-slate-200', compact ? 'p-3' : 'p-4')} data-testid="ai-action">
      <div className="mb-2 flex flex-wrap items-center gap-2">
        <Badge tone="brand">{enumLabel('aiActionType', action.actionType)}</Badge>
        <StatusBadge group="aiActionStatus" code={action.status} />
        <span className="font-semibold text-slate-900">{action.title}</span>
        <span className="ml-auto font-mono text-xs text-slate-400">{action.code}</span>
      </div>
      <div className="mb-2 flex flex-wrap items-center gap-x-4 gap-y-1 text-xs text-slate-500">
        <span>{t('ai.entity')}: <RecordLink entityType={action.entityType} id={action.entityId} label={action.entityCode} /></span>
        <span>{enumLabel('aiAgent', action.agentType)}</span>
        {action.proposedByName && <span>{t('ai.proposedBy')}: {action.proposedByName}</span>}
        <span>{formatDateTime(action.createdAt)}</span>
        {showConversation && <Link className="text-brand-700 hover:underline" to={`/ai/c/${action.conversationId}`}>{t('ai.openConversation')}</Link>}
      </div>
      {action.reason && <p className="mb-2 text-sm italic text-slate-600">“{action.reason}”</p>}
      <ActionPreview action={action} />
      {!pending && (action.decidedByName || action.error || action.executedAt) && (
        <div className="mt-2 space-y-0.5 text-xs text-slate-500">
          {action.decidedByName && <div>{enumLabel('aiActionStatus', action.status)}: {t('ai.decidedBy', { name: action.decidedByName, at: formatDateTime(action.decidedAt) })}{action.decisionNote ? ` — “${action.decisionNote}”` : ''}</div>}
          {action.executedAt && <div>{t('ai.executedAt')}: {formatDateTime(action.executedAt)}</div>}
          {action.error && <div className="text-red-600">{action.error}</div>}
        </div>
      )}
      {footer && <div className="mt-3 border-t border-slate-100 pt-3">{footer}</div>}
      <PromptDialog open={mode === 'confirm'} onClose={() => setMode(null)} title={t('ai.confirm')} label={t('ai.confirmNote')} loading={confirm.isPending}
        confirmLabel={t('ai.confirm')} onSubmit={(n) => confirm.mutate(n)}>
        <p className="mb-2 text-sm text-slate-600">{t('ai.confirmHelp')}</p>
        <div className="mb-3 rounded-md border border-slate-200 p-3"><div className="mb-2 font-semibold">{action.title}</div><ActionPreview action={action} /></div>
      </PromptDialog>
      <PromptDialog open={mode === 'reject'} onClose={() => setMode(null)} title={t('ai.reject')} label={t('ai.rejectNote')} danger loading={reject.isPending}
        confirmLabel={t('ai.reject')} onSubmit={(n) => reject.mutate(n)} />
    </div>
  );
}
