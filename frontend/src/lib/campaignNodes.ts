import type { ConfigField, ValidationIssue, WfNode } from './workflow';

/**
 * Campaign builder nodes (backend XFlow.Crm.Core.Automation.CampaignNodes): wait for a reply, branch on a lead / tag field,
 * create or move an opportunity and convert the lead. Mirrors CampaignNodeCatalog.Validate (i18n keys under campaignX.node.*).
 */
export const CAMPAIGN_NODE_TYPES = ['wait_for_reply', 'branch_field', 'update_opportunity', 'convert_lead'];

/** Node types with a second ('else') output: no reply before the deadline / condition false. */
export const ELSE_NODE_TYPES = ['condition', 'wait_for_reply', 'branch_field'];
export const hasElsePort = (type: string) => ELSE_NODE_TYPES.includes(type);

export const MAX_WAIT_DAYS = 90;
export const REPLY_CHANNELS = ['ANY', 'EMAIL', 'ZALO', 'SMS'];
export const BRANCH_FIELDS = ['lead.score', 'lead.grade', 'lead.status', 'lead.priority', 'tag'];
const NUMERIC_OPS = ['gte', 'gt', 'lte', 'lt', 'eq', 'neq'];
const TEXT_OPS = ['eq', 'neq', 'in'];
const TAG_OPS = ['has', 'not_has'];
export const opsFor = (field: string) => (field === 'lead.score' ? NUMERIC_OPS : field === 'tag' ? TAG_OPS : TEXT_OPS);
/** Open pipeline stages (WON / LOST are closed by a person). */
export const OPEN_STAGES = ['NEW', 'CONTACTED', 'DISCOVERY', 'NEEDS_IDENTIFIED', 'CONSULTED', 'DEMO', 'QUOTING', 'QUOTE_SENT', 'NEGOTIATION', 'AWAITING_SIGNATURE'];
const LEAD_STATUSES = ['NEW', 'CONTACTED', 'NURTURING', 'QUALIFIED', 'UNQUALIFIED', 'CONVERTED', 'DUPLICATE'];

export const CAMPAIGN_FALLBACK_SCHEMAS: Record<string, ConfigField[]> = {
  wait_for_reply: [{ key: 'days', type: 'number', required: true }, { key: 'hours', type: 'number' }, { key: 'channel', type: 'string', options: REPLY_CHANNELS }],
  branch_field: [{ key: 'field', type: 'string', required: true, options: BRANCH_FIELDS }, { key: 'op', type: 'string', required: true, options: [...new Set([...NUMERIC_OPS, ...TEXT_OPS, ...TAG_OPS])] }, { key: 'value', type: 'string', required: true }],
  update_opportunity: [{ key: 'stage', type: 'string', required: true, options: OPEN_STAGES }, { key: 'createIfMissing', type: 'boolean' }, { key: 'onlyForward', type: 'boolean' }, { key: 'name', type: 'text' }, { key: 'estimatedValue', type: 'number' }],
  convert_lead: [{ key: 'createOpportunity', type: 'boolean' }, { key: 'opportunityName', type: 'text' }],
};

/** Config of a node dropped from the palette (the backend defaults made visible). */
export const CAMPAIGN_NODE_DEFAULTS: Record<string, Record<string, unknown>> = {
  wait_for_reply: { days: 3, channel: 'ANY' },
  branch_field: { field: 'lead.score', op: 'gte', value: '' },
  update_opportunity: { stage: 'CONSULTED', createIfMissing: true, onlyForward: true },
  convert_lead: { createOpportunity: false },
};
export const defaultConfig = (type: string): Record<string, unknown> => ({ ...(CAMPAIGN_NODE_DEFAULTS[type] ?? {}) });

const cfg = (n: WfNode, k: string) => {
  const v = n.config?.[k];
  return v === undefined || v === null || v === '' ? null : String(v).trim() || null;
};
const whole = (n: WfNode, k: string): number | null => {
  const s = cfg(n, k);
  if (s === null) return 0;
  return /^\d+$/.test(s) ? Number(s) : null;
};
const split = (v: string) => v.split(/[,;]/).map((s) => s.trim().toUpperCase()).filter(Boolean);

const RECIPIENT_ROOTS = ['lead', 'campaign', 'customer', 'opportunity', 'quotation', 'contract'];
/** Whether the trigger's context holds a person (lead / contact / customer) the node can act on. */
export const triggerHasRecipient = (trigger?: string | null) => !trigger || RECIPIENT_ROOTS.includes(trigger.split('.')[0]);

export function validateCampaignNode(n: WfNode, trigger?: string | null): ValidationIssue[] {
  const out: ValidationIssue[] = [];
  const id = n.id;
  const root = (trigger ?? '').split('.')[0];
  switch (n.type) {
    case 'wait_for_reply': {
      const days = whole(n, 'days');
      const hours = whole(n, 'hours');
      if (days === null || days > MAX_WAIT_DAYS) out.push({ key: 'campaignX.node.waitDays', params: { id, max: MAX_WAIT_DAYS } });
      if (hours === null || hours > 23) out.push({ key: 'campaignX.node.waitHours', params: { id } });
      if ((days ?? 0) <= 0 && (hours ?? 0) <= 0 && days !== null && hours !== null) out.push({ key: 'campaignX.node.waitRequired', params: { id } });
      if (days === MAX_WAIT_DAYS && (hours ?? 0) > 0) out.push({ key: 'campaignX.node.waitDays', params: { id, max: MAX_WAIT_DAYS } });
      if (cfg(n, 'channel') && !REPLY_CHANNELS.includes(cfg(n, 'channel')!)) out.push({ key: 'campaignX.node.channel', params: { id } });
      if (!triggerHasRecipient(trigger)) out.push({ key: 'campaignX.node.needsRecipient', params: { id } });
      break;
    }
    case 'branch_field': {
      const field = cfg(n, 'field');
      const op = cfg(n, 'op');
      const value = cfg(n, 'value');
      if (!field || !BRANCH_FIELDS.includes(field)) { out.push({ key: 'campaignX.node.branchField', params: { id } }); break; }
      if (!op || !opsFor(field).includes(op)) out.push({ key: 'campaignX.node.branchOp', params: { id, ops: opsFor(field).join(', ') } });
      if (!value) out.push({ key: 'automation.missingField', params: { id, field: 'value' } });
      else if (field === 'lead.score' && !(/^\d+$/.test(value) && Number(value) <= 100)) out.push({ key: 'campaignX.node.score', params: { id } });
      else if (field === 'lead.grade' && split(value).some((g) => !['HOT', 'WARM', 'COLD'].includes(g))) out.push({ key: 'campaignX.node.branchValue', params: { id } });
      else if (field === 'lead.status' && split(value).some((g) => !LEAD_STATUSES.includes(g))) out.push({ key: 'campaignX.node.branchValue', params: { id } });
      else if (field === 'lead.priority' && split(value).some((g) => !['HIGH', 'MEDIUM', 'LOW'].includes(g))) out.push({ key: 'campaignX.node.branchValue', params: { id } });
      else if (field === 'tag' && value.length > 50) out.push({ key: 'campaignX.node.branchValue', params: { id } });
      if (!triggerHasRecipient(trigger)) out.push({ key: 'campaignX.node.needsRecipient', params: { id } });
      break;
    }
    case 'update_opportunity': {
      const stage = cfg(n, 'stage');
      if (!stage) out.push({ key: 'automation.missingField', params: { id, field: 'stage' } });
      else if (!OPEN_STAGES.includes(stage)) out.push({ key: 'campaignX.node.openStage', params: { id } });
      const ev = cfg(n, 'estimatedValue');
      if (ev && !(Number.isFinite(Number(ev)) && Number(ev) >= 0)) out.push({ key: 'campaignX.node.estimatedValue', params: { id } });
      if ((cfg(n, 'name') ?? '').length > 300) out.push({ key: 'campaignX.node.nameTooLong', params: { id } });
      if (!triggerHasRecipient(trigger)) out.push({ key: 'campaignX.node.needsRecipient', params: { id } });
      break;
    }
    case 'convert_lead':
      if ((cfg(n, 'opportunityName') ?? '').length > 300) out.push({ key: 'campaignX.node.nameTooLong', params: { id } });
      if (trigger && root !== 'lead' && root !== 'campaign') out.push({ key: 'campaignX.node.needsLead', params: { id } });
      break;
    default:
      break;
  }
  return out;
}

// ------------------------------------------------------------------ per-node statistics
export interface CodeCount { code: string; count: number }
export interface NodeStat {
  nodeId: string; nodeType: string; visits: number; executions: number; logStatuses: CodeCount[]; outcomes: CodeCount[]; waitingNow: number;
}
export interface NodeStatsResult { workflowId: number; from?: string | null; to?: string | null; includeTestRuns: boolean; nodes: NodeStat[] }
export interface NodeRecipient {
  id: number; executionId: number; executionStatus: string; recipientType?: string | null; recipientId?: number | null; recipientName?: string | null;
  outcome: string; detail?: string | null; isTestRun: boolean; createdAt: string; waitId?: number | null; waitStatus?: string | null; waitDeadlineAt?: string | null;
}
export interface MessageReply {
  id: number; channel: string; sender: string; leadId?: number | null; leadName?: string | null; contactId?: number | null; contactName?: string | null;
  customerId?: number | null; customerName?: string | null; campaignId?: number | null; campaignName?: string | null; subject?: string | null; snippet?: string | null;
  source: string; receivedAt: string; recordedByName?: string | null; note?: string | null;
}

export const countOf = (list: CodeCount[] | undefined, code: string) => list?.find((c) => c.code === code)?.count ?? 0;

const POSITIVE = ['REPLIED', 'TRUE', 'CREATED', 'MOVED', 'CONVERTED'];
const NEGATIVE = ['TIMED_OUT', 'FALSE', 'NO_RECIPIENT', 'NO_CUSTOMER', 'NO_OPPORTUNITY', 'NOT_CONVERTIBLE', 'NO_LEAD'];
export type OutcomeTone = 'success' | 'warning' | 'info' | 'neutral';
export function outcomeTone(code: string): OutcomeTone {
  if (POSITIVE.includes(code)) return 'success';
  if (NEGATIVE.includes(code)) return 'warning';
  if (code === 'WAITING') return 'info';
  return 'neutral';
}

/** A recipient of a wait_for_reply node can be marked as replied while it is still waiting. */
export const canMarkReplied = (r: Pick<NodeRecipient, 'waitId' | 'waitStatus' | 'executionStatus'>) =>
  !!r.waitId && r.waitStatus === 'WAITING' && r.executionStatus === 'WAITING';

/** Share of the node's visits (in %, 0 decimals) that ended with the outcome. */
export function outcomeShare(stat: Pick<NodeStat, 'outcomes'>, code: string): number {
  const total = stat.outcomes.filter((o) => o.code !== 'WAITING').reduce((a, o) => a + o.count, 0);
  return total === 0 ? 0 : Math.round((countOf(stat.outcomes, code) * 100) / total);
}
