import type { ConfigField, ValidationIssue, WfNode } from './workflow';

/**
 * Automation engine extensions (backend XFlow.Crm.Core.Automation.AutomationExtensions): record-creating / AI actions,
 * scheduled triggers, re-runs and immutable workflow versions.
 */
export const EXT_NODE_TYPES = ['create_quotation', 'create_contract', 'create_project', 'create_project_task', 'create_ticket', 'create_reminder', 'run_ai_agent'];

export const TRIGGER_INACTIVE = 'customer.inactive';
export const TRIGGER_SCHEDULE = 'schedule.fired';
export const SCHEDULE_FREQUENCIES = ['DAILY', 'WEEKLY', 'MONTHLY'] as const;
export const AGENT_TYPES = ['SALES', 'MARKETING', 'PROJECT', 'SUPPORT', 'MANAGEMENT'];
export const TICKET_TYPES = ['BUG', 'BUSINESS_ERROR', 'SUPPORT', 'HOWTO', 'CHANGE_REQUEST', 'FEATURE_REQUEST', 'INTEGRATION', 'UPGRADE', 'MAINTENANCE'];
export const TICKET_LEVELS = ['CRITICAL', 'HIGH', 'MEDIUM', 'LOW'];
export const EXECUTION_ORIGINS = ['EVENT', 'TEST', 'RERUN'];
const MAX_DELAY_DAYS = 365;
const MAX_INSTALLMENTS = 12;
export const MAX_INACTIVE_DAYS = 3650;

/** Settings of the triggers that need them (wf.Workflows.TriggerConfigJson). */
export interface TriggerSettings {
  inactiveDays?: number | null;
  frequency?: string | null;
  time?: string | null;
  /** 1 = Monday … 7 = Sunday */
  dayOfWeek?: number | null;
  dayOfMonth?: number | null;
}

export const hasTriggerSettings = (trigger: string | null | undefined) => trigger === TRIGGER_INACTIVE || trigger === TRIGGER_SCHEDULE;

export function defaultTriggerSettings(trigger: string): TriggerSettings | null {
  if (trigger === TRIGGER_INACTIVE) return { inactiveDays: 30 };
  if (trigger === TRIGGER_SCHEDULE) return { frequency: 'DAILY', time: '08:00' };
  return null;
}

/** Only the keys the trigger uses (mirrors TriggerConfig.Serialize); null for triggers without settings. */
export function normalizeTriggerSettings(trigger: string, s: TriggerSettings | null | undefined): TriggerSettings | null {
  if (!s) return hasTriggerSettings(trigger) ? {} : null;
  if (trigger === TRIGGER_INACTIVE) return { inactiveDays: s.inactiveDays ?? null };
  if (trigger !== TRIGGER_SCHEDULE) return null;
  const frequency = (s.frequency ?? '').toUpperCase();
  return {
    frequency, time: s.time ?? null,
    ...(frequency === 'WEEKLY' ? { dayOfWeek: s.dayOfWeek ?? null } : {}),
    ...(frequency === 'MONTHLY' ? { dayOfMonth: s.dayOfMonth ?? null } : {}),
  };
}

const isInt = (v: unknown, min: number, max: number) => typeof v === 'number' && Number.isInteger(v) && v >= min && v <= max;
export const validTime = (s: string | null | undefined) => !!s && /^([01]\d|2[0-3]):[0-5]\d$/.test(s);

/** Client mirror of TriggerConfig.Validate (keys under automationX.trigger.*). */
export function validateTriggerSettings(trigger: string, s: TriggerSettings | null | undefined): ValidationIssue[] {
  const out: ValidationIssue[] = [];
  if (trigger === TRIGGER_INACTIVE) {
    if (!isInt(s?.inactiveDays, 1, MAX_INACTIVE_DAYS)) out.push({ key: 'automationX.trigger.inactiveDaysRange', params: { max: MAX_INACTIVE_DAYS } });
  } else if (trigger === TRIGGER_SCHEDULE) {
    const f = (s?.frequency ?? '').toUpperCase();
    if (!(SCHEDULE_FREQUENCIES as readonly string[]).includes(f)) out.push({ key: 'automationX.trigger.frequencyRequired' });
    if (!validTime(s?.time)) out.push({ key: 'automationX.trigger.timeInvalid' });
    if (f === 'WEEKLY' && !isInt(s?.dayOfWeek, 1, 7)) out.push({ key: 'automationX.trigger.dayOfWeekRequired' });
    if (f === 'MONTHLY' && !isInt(s?.dayOfMonth, 1, 31)) out.push({ key: 'automationX.trigger.dayOfMonthRequired' });
  }
  return out;
}

/** "50,50" → [50, 50]; null unless 1..12 positive percents (max 2 decimals) adding up to 100. Empty → [100]. */
export function parseInstallments(s: string | null | undefined): number[] | null {
  if (!s || !s.trim()) return [100];
  const parts = s.split(/[,;]/).map((p) => p.trim()).filter(Boolean);
  const list: number[] = [];
  for (const p of parts) {
    if (!/^\d+(\.\d{1,2})?$/.test(p)) return null;
    const v = Number(p);
    if (v <= 0 || v > 100) return null;
    list.push(v);
  }
  const cents = list.reduce((a, v) => a + Math.round(v * 100), 0);
  return list.length >= 1 && list.length <= MAX_INSTALLMENTS && cents === 10000 ? list : null;
}

/** Fallback config forms when automation/meta is unavailable (same keys the backend reads). */
export const EXT_FALLBACK_SCHEMAS: Record<string, ConfigField[]> = {
  create_quotation: [{ key: 'title', type: 'text', required: true }, { key: 'opportunity', type: 'string' }, { key: 'validDays', type: 'number' }, { key: 'vatPercent', type: 'number' },
    { key: 'unit', type: 'string' }, { key: 'notes', type: 'text' }, { key: 'skipIfOpenQuotation', type: 'boolean' }],
  create_contract: [{ key: 'quotation', type: 'string' }, { key: 'title', type: 'text' }, { key: 'startInDays', type: 'number' }, { key: 'warrantyMonths', type: 'number' },
    { key: 'maintenanceMonths', type: 'number' }, { key: 'installments', type: 'string' }],
  create_project: [{ key: 'contract', type: 'string' }],
  create_project_task: [{ key: 'title', type: 'text', required: true }, { key: 'description', type: 'text' }, { key: 'project', type: 'string' }, { key: 'assignee', type: 'string' },
    { key: 'assigneeUserId', type: 'number' }, { key: 'dueInDays', type: 'number' }, { key: 'priority', type: 'string', options: ['HIGH', 'MEDIUM', 'LOW'] }, { key: 'isCustomerVisible', type: 'boolean' }],
  create_ticket: [{ key: 'title', type: 'text', required: true }, { key: 'description', type: 'text', required: true }, { key: 'ticketType', type: 'string', options: TICKET_TYPES },
    { key: 'priority', type: 'string', options: TICKET_LEVELS }, { key: 'customer', type: 'string' }, { key: 'project', type: 'string' }, { key: 'contract', type: 'string' }],
  create_reminder: [{ key: 'user', type: 'string' }, { key: 'userId', type: 'number' }, { key: 'title', type: 'text', required: true }, { key: 'body', type: 'text' }, { key: 'link', type: 'string' },
    { key: 'delayMinutes', type: 'number' }, { key: 'delayHours', type: 'number' }, { key: 'delayDays', type: 'number' }, { key: 'relativeTo', type: 'string' },
    { key: 'offsetDays', type: 'number' }, { key: 'atTime', type: 'string' }],
  run_ai_agent: [{ key: 'agentType', type: 'string', required: true, options: AGENT_TYPES }, { key: 'prompt', type: 'text', required: true }, { key: 'outputKey', type: 'string' },
    { key: 'proposeTask', type: 'boolean' }, { key: 'taskAssignee', type: 'string' }, { key: 'taskDueInDays', type: 'number' }],
};

const cfg = (n: WfNode, k: string) => {
  const v = n.config?.[k];
  return v === undefined || v === null || v === '' ? null : String(v);
};
/** Absent → ok; present → an integer within range. */
const between = (n: WfNode, k: string, min: number, max: number) => {
  const s = cfg(n, k);
  if (s === null) return true;
  const v = Number(s);
  return Number.isInteger(v) && v >= min && v <= max;
};
const num = (n: WfNode, k: string) => {
  const v = Number(cfg(n, k));
  return Number.isFinite(v) ? v : 0;
};

/** Client mirror of ExtNodeCatalog.Validate (keys under automationX.node.*). The server re-validates on save. */
export function validateExtNode(n: WfNode, triggerEvent?: string | null): ValidationIssue[] {
  const out: ValidationIssue[] = [];
  const id = n.id;
  const need = (field: string) => { if (!cfg(n, field)) out.push({ key: 'automation.missingField', params: { id, field } }); };
  const range = (field: string, min: number, max: number) => { if (!between(n, field, min, max)) out.push({ key: 'automationX.node.range', params: { id, field, min, max } }); };
  const root = (triggerEvent ?? '').split('.')[0];
  switch (n.type) {
    case 'create_quotation':
      need('title'); range('validDays', 1, 365); range('vatPercent', 0, 100);
      if (!cfg(n, 'opportunity') && triggerEvent && root !== 'opportunity' && root !== 'quotation') out.push({ key: 'automationX.node.needsOpportunity', params: { id } });
      break;
    case 'create_contract':
      range('startInDays', 0, 365); range('warrantyMonths', 0, 120); range('maintenanceMonths', 0, 120);
      if (parseInstallments(cfg(n, 'installments')) === null) out.push({ key: 'automationX.node.installments', params: { id, max: MAX_INSTALLMENTS } });
      if (!cfg(n, 'quotation') && triggerEvent && root !== 'quotation') out.push({ key: 'automationX.node.needsQuotation', params: { id } });
      break;
    case 'create_project':
      // same rules as the deployment-ready handler: the contract comes from a contract / payment trigger or the 'contract' path
      if (!cfg(n, 'contract') && triggerEvent && !['contract', 'payment', 'renewal'].includes(root)) out.push({ key: 'deliveryX.automation.needsContract', params: { id } });
      break;
    case 'create_project_task':
      need('title'); range('dueInDays', 0, 365);
      break;
    case 'create_ticket':
      need('title'); need('description');
      if (triggerEvent === 'ticket.created') out.push({ key: 'automationX.node.ticketLoop', params: { id } });
      break;
    case 'create_reminder': {
      need('title');
      if (!cfg(n, 'user') && !cfg(n, 'userId')) out.push({ key: 'automationX.node.reminderRecipient', params: { id } });
      const delay = num(n, 'delayMinutes') + num(n, 'delayHours') + num(n, 'delayDays');
      if (!cfg(n, 'relativeTo') && delay <= 0) out.push({ key: 'automationX.node.reminderWhen', params: { id } });
      range('delayMinutes', 0, 525600); range('delayHours', 0, 8760); range('delayDays', 0, MAX_DELAY_DAYS); range('offsetDays', -MAX_DELAY_DAYS, MAX_DELAY_DAYS);
      if (cfg(n, 'atTime') && !validTime(cfg(n, 'atTime'))) out.push({ key: 'automationX.node.atTime', params: { id } });
      break;
    }
    case 'run_ai_agent':
      if (!AGENT_TYPES.includes(cfg(n, 'agentType') ?? '')) out.push({ key: 'automation.missingField', params: { id, field: 'agentType' } });
      need('prompt');
      if ((cfg(n, 'prompt') ?? '').length > 4000) out.push({ key: 'automationX.node.promptTooLong', params: { id } });
      if (cfg(n, 'outputKey') && !/^[a-zA-Z][a-zA-Z0-9_]{0,49}$/.test(cfg(n, 'outputKey')!)) out.push({ key: 'automationX.node.outputKey', params: { id } });
      range('taskDueInDays', 0, 365);
      break;
    default:
      break;
  }
  return out;
}

/** The definition as a JSON string for parseDefinition: the API sends `definition` (object); older payloads `definitionJson`. */
export function definitionText(w: { definition?: unknown; definitionJson?: string | null } | null | undefined): string | null {
  if (!w) return null;
  if (w.definition !== undefined && w.definition !== null) return typeof w.definition === 'string' ? w.definition : JSON.stringify(w.definition);
  return w.definitionJson ?? null;
}

// ------------------------------------------------------------------ versions & diff
export interface WorkflowVersion {
  id: number; versionNo: number; triggerEvent: string; definition: unknown; createdAt: string; createdBy?: number | null; createdByName?: string | null;
  name?: string | null; maxRunsPerEntityPerDay?: number | null; triggerConfig?: TriggerSettings | null; publishedAt?: string | null; publishedBy?: number | null;
  publishedByName?: string | null; rolledBackFromVersionNo?: number | null; isCurrent?: boolean;
}

/** What a version compares on: everything that changes behaviour (positions of nodes are kept — they are part of the saved definition). */
export function versionSnapshot(v: WorkflowVersion): string {
  return JSON.stringify({ name: v.name ?? null, triggerEvent: v.triggerEvent, triggerConfig: v.triggerConfig ?? null, maxRunsPerEntityPerDay: v.maxRunsPerEntityPerDay ?? null, definition: v.definition ?? null }, null, 2);
}

export interface DiffRow { kind: 'same' | 'removed' | 'added' | 'changed'; left: string | null; right: string | null; leftNo: number | null; rightNo: number | null }

/** Line diff (LCS) laid out side by side; adjacent removed+added runs are paired as "changed". */
export function diffLines(a: string, b: string): DiffRow[] {
  const x = a ? a.split('\n') : [];
  const y = b ? b.split('\n') : [];
  const n = x.length;
  const m = y.length;
  const lcs: number[][] = Array.from({ length: n + 1 }, () => new Array<number>(m + 1).fill(0));
  for (let i = n - 1; i >= 0; i--) for (let j = m - 1; j >= 0; j--) lcs[i][j] = x[i] === y[j] ? lcs[i + 1][j + 1] + 1 : Math.max(lcs[i + 1][j], lcs[i][j + 1]);
  const ops: { t: 'same' | 'del' | 'ins'; i?: number; j?: number }[] = [];
  let i = 0;
  let j = 0;
  while (i < n && j < m) {
    if (x[i] === y[j]) { ops.push({ t: 'same', i, j }); i++; j++; } else if (lcs[i + 1][j] >= lcs[i][j + 1]) { ops.push({ t: 'del', i }); i++; } else { ops.push({ t: 'ins', j }); j++; }
  }
  while (i < n) ops.push({ t: 'del', i: i++ });
  while (j < m) ops.push({ t: 'ins', j: j++ });

  const rows: DiffRow[] = [];
  for (let k = 0; k < ops.length;) {
    if (ops[k].t === 'same') {
      const o = ops[k++];
      rows.push({ kind: 'same', left: x[o.i!], right: y[o.j!], leftNo: o.i! + 1, rightNo: o.j! + 1 });
      continue;
    }
    const dels: number[] = [];
    const ins: number[] = [];
    while (k < ops.length && ops[k].t !== 'same') {
      const o = ops[k++];
      if (o.t === 'del') dels.push(o.i!); else ins.push(o.j!);
    }
    for (let p = 0; p < Math.max(dels.length, ins.length); p++) {
      const l = dels[p];
      const r = ins[p];
      rows.push({
        kind: l !== undefined && r !== undefined ? 'changed' : l !== undefined ? 'removed' : 'added',
        left: l !== undefined ? x[l] : null, right: r !== undefined ? y[r] : null, leftNo: l !== undefined ? l + 1 : null, rightNo: r !== undefined ? r + 1 : null,
      });
    }
  }
  return rows;
}

// ------------------------------------------------------------------ executions
export interface ExecutionRow {
  id: number; workflowId: number; workflowCode?: string; workflowName?: string; versionNo: number; domainEventId?: number | null; entityType: string; entityId: number;
  status: string; currentNodeId?: string | null; resumeAt?: string | null; stepCount: number; isTestRun: boolean; error?: string | null; startedAt: string;
  finishedAt?: string | null; rerunOfExecutionId?: number | null; rerunBy?: number | null; triggerEvent?: string | null;
}
export interface ExecutionResult { id: number; nodeId: string; nodeType: string; resultType: string; resultId: number; summary?: string | null; createdAt: string }
export interface ExecutionLog { id: number; nodeId: string; nodeType: string; status: string; message?: string | null; createdAt: string }
export interface ExecutionMessage { id: number; channel: string; purpose: string; recipient: string; templateCode?: string | null; subject?: string | null; status: string; blockReason?: string | null; error?: string | null; createdAt: string; sentAt?: string | null }
export interface ExecutionDetail {
  execution: ExecutionRow; logs: ExecutionLog[]; messages: ExecutionMessage[]; context?: unknown; results?: ExecutionResult[] | null; reruns?: ExecutionRow[] | null;
}
export interface RerunResult { executionId: number; newExecutionId?: number | null; errorCode?: string | null; error?: string | null }

/** A failed, non-test execution may be re-run (the server re-checks the other conditions). */
export const canRerun = (x: Pick<ExecutionRow, 'status' | 'isTestRun'>) => x.status === 'FAILED' && !x.isTestRun;

export const executionOrigin = (x: Pick<ExecutionRow, 'isTestRun' | 'rerunOfExecutionId'>) => (x.isTestRun ? 'TEST' : x.rerunOfExecutionId ? 'RERUN' : 'EVENT');

/** Link to the record an action created (by result type). */
export function resultLink(r: Pick<ExecutionResult, 'resultType' | 'resultId'>): string | null {
  switch (r.resultType) {
    case 'QUOTATION': return `/quotations/${r.resultId}`;
    case 'CONTRACT': return `/contracts/${r.resultId}`;
    case 'TICKET': return `/tickets/${r.resultId}`;
    case 'AI_ACTION': return '/ai/actions';
    case 'AI_CONVERSATION': return `/ai/c/${r.resultId}`;
    default: return null;
  }
}
