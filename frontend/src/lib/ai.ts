import type { AgentAction, AgentPolicy, AiBudget, ConversationMessage, RecordRef, ToolCall, TurnResult } from '@/types/ai';
import { formatMoney, formatNumber } from '@/lib/format';

export const AGENT_TYPES = ['SALES', 'MARKETING', 'PROJECT', 'SUPPORT', 'MANAGEMENT'] as const;
export const AI_ACTION_TYPES = ['CREATE_TASK', 'CREATE_ACTIVITY', 'UPDATE_LEAD_STATUS', 'ASSIGN_OWNER', 'QUOTATION_NOTES', 'SEND_MESSAGE',
  'QUOTATION_DRAFT', 'CAMPAIGN_DRAFT', 'TEMPLATE_DRAFT', 'TICKET_REPLY', 'TICKET_ASSIGN', 'TICKET_CLASSIFY', 'MEETING_MINUTES'] as const;
export const AI_ACTION_STATUSES = ['PROPOSED', 'CONFIRMED', 'EXECUTED', 'FAILED', 'REJECTED'] as const;
export const AI_OUTCOMES = ['COMPLETED', 'REFUSED', 'MAX_ITERATIONS', 'BUDGET_EXCEEDED', 'MAX_TOKENS', 'ERROR'] as const;
/** Business error codes of the AI endpoints that get a dedicated message. */
export const AI_ERROR_CODES = [
  'ai_token_budget_exceeded', 'ai_org_token_budget_exceeded', 'ai_conversation_archived', 'ai_conversation_full', 'ai_not_configured', 'ai_provider_error',
  'ai_stream_interrupted',
] as const;
/** Error codes shown as a hard stop (budget used up) rather than a warning. */
export const AI_BUDGET_ERROR_CODES: readonly string[] = ['ai_token_budget_exceeded', 'ai_org_token_budget_exceeded'];
export const GROUNDING_MODES = ['BLOCK', 'WARN'] as const;
export const MAX_MESSAGE_LENGTH = 8000;

/** Same pattern as the backend's AgentGrounding citation regex: `[TYPE#id]`. */
const CITATION_RE = /\[([A-Z_]+)#(\d{1,18})\]/g;

export type AnswerSegment =
  | { kind: 'text'; text: string }
  | { kind: 'cite'; entityType: string; id: number; raw: string; ref: RecordRef | null; verified: boolean; to: string | null };

/** Route of a CRM record a citation points to, or null when the record type has no detail screen. */
export function recordRoute(entityType: string, id: number | string): string | null {
  switch (entityType.toUpperCase()) {
    case 'LEAD': return `/leads/${id}`;
    case 'CUSTOMER': return `/customers/${id}`;
    case 'OPPORTUNITY': return `/opportunities/${id}`;
    case 'QUOTATION': return `/quotations/${id}`;
    case 'CONTRACT': return `/contracts/${id}`;
    case 'PROJECT': return `/projects/${id}`;
    case 'TICKET': return `/tickets/${id}`;
    case 'KB_ARTICLE': return `/kb/${id}`;
    case 'TASK': return '/tasks';
    case 'CAMPAIGN': return `/marketing/campaigns/${id}`;
    case 'PRODUCT': return `/products/${id}`;
    case 'RENEWAL_CASE': return '/renewals';
    default: return null;
  }
}

/**
 * Splits an answer into text and citation segments. A citation is "verified" when the backend resolved it against
 * records returned by the conversation's tools (it is in `citations`); anything else is flagged and never linked,
 * because the agent may have invented it.
 */
export function parseAnswer(text: string | null | undefined, citations: readonly RecordRef[] = []): AnswerSegment[] {
  if (!text) return [];
  const known = new Map(citations.map((c) => [`${c.entityType}#${c.id}`, c]));
  const out: AnswerSegment[] = [];
  let last = 0;
  for (const m of text.matchAll(CITATION_RE)) {
    const start = m.index ?? 0;
    if (start > last) out.push({ kind: 'text', text: text.slice(last, start) });
    const entityType = m[1];
    const id = Number(m[2]);
    const ref = known.get(`${entityType}#${id}`) ?? null;
    out.push({ kind: 'cite', entityType, id, raw: m[0], ref, verified: !!ref, to: ref ? recordRoute(entityType, id) : null });
    last = start + m[0].length;
  }
  if (last < text.length) out.push({ kind: 'text', text: text.slice(last) });
  return out;
}

/** Distinct `TYPE#id` markers in the answer that the backend could not verify. */
export function unverifiedCitations(text: string | null | undefined, citations: readonly RecordRef[] = []): string[] {
  const seen = new Set<string>();
  for (const s of parseAnswer(text, citations)) if (s.kind === 'cite' && !s.verified) seen.add(`${s.entityType}#${s.id}`);
  return [...seen];
}

/** Short visible label of a citation chip. */
export function citationLabel(seg: Extract<AnswerSegment, { kind: 'cite' }>): string {
  return seg.ref?.code || seg.ref?.label || `${seg.entityType}#${seg.id}`;
}

export interface Turn {
  turnId: string;
  prompt: ConversationMessage | null;
  answer: ConversationMessage | null;
  toolCalls: ToolCall[];
  actions: AgentAction[];
}

/**
 * Groups the stored history into turns (prompt, answer, tool calls). Actions carry no turn id, so they are attached to the
 * turn whose time window contains their creation time; actions outside every window go to the last turn.
 */
export function groupTurns(messages: readonly ConversationMessage[], toolCalls: readonly ToolCall[], actions: readonly AgentAction[] = []): Turn[] {
  const byId = new Map<string, Turn>();
  const order: Turn[] = [];
  const get = (id: string) => {
    let t = byId.get(id);
    if (!t) { t = { turnId: id, prompt: null, answer: null, toolCalls: [], actions: [] }; byId.set(id, t); order.push(t); }
    return t;
  };
  for (const m of messages) {
    const t = get(m.turnId);
    if (m.kind === 'PROMPT' && !t.prompt) t.prompt = m;
    else if (m.kind === 'ANSWER') t.answer = m;
  }
  for (const c of toolCalls) get(c.turnId).toolCalls.push(c);
  const visible = order.filter((t) => t.prompt || t.answer);
  const time = (s: string | undefined) => (s ? Date.parse(s) : NaN);
  for (const a of actions) {
    const at = time(a.createdAt);
    let target: Turn | undefined;
    for (let i = visible.length - 1; i >= 0; i--) {
      const start = time(visible[i].prompt?.createdAt ?? visible[i].answer?.createdAt);
      if (!Number.isNaN(start) && at >= start - 1000) { target = visible[i]; break; }
    }
    (target ?? visible[visible.length - 1] ?? visible[0])?.actions.push(a);
  }
  return visible;
}

export type PreviewRow = { label: string; from?: unknown; to: unknown; multiline?: boolean };

const str = (v: unknown) => (v === undefined || v === null || v === '' ? null : v);

/**
 * What a proposed action will do, as label/value rows (with the current value when the action changes one).
 * Labels are i18n keys under `ai.preview.*`.
 */
export function actionPreview(a: Pick<AgentAction, 'actionType' | 'payload'>): PreviewRow[] {
  const p = (a.payload ?? {}) as Record<string, unknown>;
  switch (a.actionType) {
    case 'CREATE_TASK':
      return [
        { label: 'title', to: p.title }, { label: 'description', to: str(p.description), multiline: true }, { label: 'taskType', to: p.taskType },
        { label: 'priority', to: p.priority }, { label: 'dueAt', to: str(p.dueAt) }, { label: 'assignee', to: str(p.assigneeName) },
      ];
    case 'CREATE_ACTIVITY':
      return [
        { label: 'activityType', to: p.activityType }, { label: 'subject', to: p.subject }, { label: 'content', to: str(p.content), multiline: true },
        { label: 'outcome', to: str(p.outcome) }, { label: 'activityAt', to: str(p.activityAt) },
      ];
    case 'UPDATE_LEAD_STATUS':
      return [{ label: 'status', from: p.fromStatus, to: p.status }, { label: 'reason', to: str(p.reason) }];
    case 'ASSIGN_OWNER':
      return [{ label: 'owner', from: str(p.fromOwnerUserId), to: p.ownerName ?? p.ownerUserId }];
    case 'QUOTATION_NOTES':
      return [{ label: 'notes', from: str(p.currentNotes), to: p.notes, multiline: true }];
    case 'SEND_MESSAGE':
      return [
        { label: 'channel', to: p.channel }, { label: 'recipient', to: p.recipient }, { label: 'template', to: [p.templateCode, p.language].filter(Boolean).join(' · ') },
        { label: 'subject', to: str(p.previewSubject) }, { label: 'body', to: p.previewBody, multiline: true },
      ];
    case 'QUOTATION_DRAFT': {
      const currency = String(p.currency ?? 'VND');
      const items = Array.isArray(p.items) ? (p.items as Record<string, unknown>[]) : [];
      const lines = items.map((i) => `${formatNumber(Number(i.quantity))} × ${[i.productName, i.moduleName].filter(Boolean).join(' / ')} (${String(i.itemType)}) — `
        + `${formatMoney(Number(i.previewUnitPrice), currency)}${i.unit ? ` / ${String(i.unit)}` : ''}, VAT ${formatNumber(Number(i.vatPercent))}%`);
      return [
        { label: 'title', to: p.title }, { label: 'customer', to: p.customerName ?? p.customerId }, { label: 'quotationType', to: p.quotationType },
        { label: 'items', to: lines.join('\n'), multiline: true }, { label: 'subTotal', to: formatMoney(Number(p.previewSubTotal), currency) },
        { label: 'validUntil', to: str(p.validUntil) }, { label: 'notes', to: str(p.notes), multiline: true },
      ];
    }
    case 'CAMPAIGN_DRAFT':
      return [
        { label: 'title', to: p.name }, { label: 'channel', to: p.channel }, { label: 'template', to: [p.templateCode, p.language].filter(Boolean).join(' · ') },
        { label: 'segment', to: p.segmentName }, { label: 'objective', to: str(p.objective), multiline: true },
        { label: 'budget', to: p.budget == null ? null : formatMoney(Number(p.budget), String(p.currency ?? 'VND')) },
      ];
    case 'TEMPLATE_DRAFT':
      return [
        { label: 'code', to: p.code }, { label: 'channel', to: p.channel }, { label: 'purpose', to: p.purpose }, { label: 'language', to: p.language },
        { label: 'title', to: p.name }, { label: 'subject', to: str(p.subject) }, { label: 'body', to: p.body, multiline: true },
      ];
    case 'TICKET_REPLY':
      return [{ label: 'visibility', to: p.isInternal ? 'INTERNAL' : 'PUBLIC' }, { label: 'body', to: p.body, multiline: true }];
    case 'TICKET_ASSIGN':
      return [{ label: 'assignee', from: str(p.fromAssigneeName), to: p.assigneeName ?? p.assigneeUserId }];
    case 'TICKET_CLASSIFY':
      return [
        { label: 'ticket', to: p.ticketCode }, { label: 'ticketType', from: p.fromTicketType, to: p.ticketType },
        { label: 'ticketPriority', from: p.fromPriority, to: p.priority }, { label: 'ticketImpact', from: p.fromImpact, to: p.impact },
      ];
    case 'MEETING_MINUTES':
      return [
        { label: 'project', to: p.projectCode }, { label: 'meeting', to: p.meetingTitle },
        { label: 'minutes', from: str(p.currentMinutes), to: p.minutes, multiline: true },
      ];
    default:
      return Object.entries(p).map(([k, v]) => ({ label: k, to: typeof v === 'object' ? JSON.stringify(v) : v }));
  }
}

/** Fraction (0..1) of the daily token budget already used. */
export function budgetUsed(b: { usedToday: number; dailyBudget: number } | null | undefined): number {
  if (!b || b.dailyBudget <= 0) return 0;
  return Math.min(1, Math.max(0, b.usedToday / b.dailyBudget));
}

/** Fraction (0..1) of the organisation-wide daily token budget already used; 0 when there is no organisation cap. */
export function orgBudgetUsed(b: Pick<AiBudget, 'orgUsed' | 'orgLimit'> | null | undefined): number {
  if (!b || !(b.orgLimit > 0)) return 0;
  return Math.min(1, Math.max(0, (b.orgUsed ?? 0) / b.orgLimit));
}

/** Which daily budget blocks sending: the caller's own ('user') first, then the organisation's ('org'); null when sending is allowed. */
export function budgetBlock(b: AiBudget | null | undefined): 'user' | 'org' | null {
  if (!b) return null;
  if (b.remaining <= 0) return 'user';
  if (b.orgLimit > 0 && (b.orgRemaining ?? b.orgLimit - (b.orgUsed ?? 0)) <= 0) return 'org';
  return null;
}

/**
 * Figures and citations of an answer that are not backed by tool data. Uses the live turn result when it belongs to this answer,
 * otherwise what is stored on the message (citations are recomputed from the text, or from the withheld original for admins).
 */
export function answerGrounding(
  m: Pick<ConversationMessage, 'text' | 'citations' | 'unverifiedNumbers' | 'unverifiedCitations' | 'withheld' | 'withheldText'>,
  live?: TurnResult['answer'] | null,
): { numbers: string[]; citations: string[] } {
  if (live) return { numbers: live.unverifiedNumbers ?? [], citations: live.unverifiedCitations ?? [] };
  const stored = m.unverifiedCitations ?? null;
  const source = m.withheld ? m.withheldText : m.text;
  const citations = stored && stored.length ? stored : unverifiedCitations(source, m.citations);
  return { numbers: m.unverifiedNumbers ?? [], citations };
}

/** Client mirror of the AI settings ranges (the API stays authoritative). Values: [min, max]; for dailyTokenBudgetOrg 0 is also allowed. */
export const POLICY_LIMITS = {
  dailyTokenBudgetPerUser: [1000, 100_000_000],
  dailyTokenBudgetOrg: [10_000, 1_000_000_000],
  maxToolIterations: [1, 25],
  maxTokensPerResponse: [256, 64_000],
} as const satisfies Record<string, readonly [number, number]>;
export type PolicyNumberField = keyof typeof POLICY_LIMITS;

/** Field → i18n error (key + params) for an AI policy form; empty when valid. */
export function validatePolicy(p: AgentPolicy): Partial<Record<PolicyNumberField | 'groundingMode', { key: string; params?: Record<string, unknown> }>> {
  const out: Partial<Record<PolicyNumberField | 'groundingMode', { key: string; params?: Record<string, unknown> }>> = {};
  for (const k of Object.keys(POLICY_LIMITS) as PolicyNumberField[]) {
    const v = p[k];
    const [min, max] = POLICY_LIMITS[k];
    if (k === 'dailyTokenBudgetOrg' && v === 0) continue;
    if (!Number.isInteger(v) || v < min || v > max) {
      out[k] = k === 'dailyTokenBudgetOrg' ? { key: 'ai.orgBudgetRange', params: { min, max } } : { key: 'validation.range', params: { min, max } };
    }
  }
  if (!(GROUNDING_MODES as readonly string[]).includes(p.groundingMode)) out.groundingMode = { key: 'validation.required' };
  return out;
}

/** Problem+json field errors (`DailyTokenBudgetOrg`, `$.groundingMode`, …) keyed by camelCase field name. */
export function fieldErrors(errors: Record<string, string[]> | undefined | null): Record<string, string> {
  const out: Record<string, string> = {};
  for (const [k, msgs] of Object.entries(errors ?? {})) {
    const name = k.replace(/^\$\./, '').split('.').pop() ?? k;
    const key = name.charAt(0).toLowerCase() + name.slice(1);
    out[key] = (out[key] ? `${out[key]} ` : '') + msgs.join(' ');
  }
  return out;
}
