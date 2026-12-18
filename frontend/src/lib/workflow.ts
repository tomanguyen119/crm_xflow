import { tx } from './i18n-helpers';
import { EXT_FALLBACK_SCHEMAS, EXT_NODE_TYPES, validateExtNode } from './automationX';
import { CAMPAIGN_FALLBACK_SCHEMAS, CAMPAIGN_NODE_TYPES, validateCampaignNode } from './campaignNodes';

/**
 * Workflow definition helpers mirroring backend XFlow.Crm.Core.Automation.WorkflowDefinition / WorkflowValidator.
 * DefinitionJson = { start, nodes: [{ id, type, config, next, else, x, y }] }
 */
export interface WfNode {
  id: string;
  type: string;
  config: Record<string, unknown>;
  next?: string | null;
  else?: string | null;
  x?: number;
  y?: number;
}
export interface WfDefinition { start: string; nodes: WfNode[] }

export interface ConfigField {
  key: string;
  type: 'string' | 'number' | 'boolean' | 'text';
  required?: boolean;
  options?: string[];
  label?: string;
}

export const KNOWN_NODE_TYPES = ['condition', 'delay', 'send_email', 'send_zalo', 'send_sms', 'create_task', 'assign_owner', 'notify', 'update_field', 'webhook', 'ai_generate', ...EXT_NODE_TYPES, ...CAMPAIGN_NODE_TYPES, 'end'];

/** Used when automation/meta does not describe a node type: the fields the backend validator/engine reads. */
export const FALLBACK_SCHEMAS: Record<string, ConfigField[]> = {
  condition: [{ key: 'field', type: 'string', required: true }, { key: 'op', type: 'string', required: true, options: ['eq', 'neq', 'gt', 'gte', 'lt', 'lte', 'contains', 'in', 'empty', 'notEmpty'] }, { key: 'value', type: 'string' }],
  delay: [{ key: 'minutes', type: 'number' }, { key: 'hours', type: 'number' }, { key: 'days', type: 'number' }],
  send_email: [{ key: 'to', type: 'string', required: true }, { key: 'template', type: 'string', required: true }, { key: 'purpose', type: 'string', options: ['TRANSACTIONAL', 'MARKETING'] }],
  send_zalo: [{ key: 'to', type: 'string', required: true }, { key: 'template', type: 'string', required: true }, { key: 'purpose', type: 'string', options: ['TRANSACTIONAL', 'MARKETING'] }],
  send_sms: [{ key: 'to', type: 'string', required: true }, { key: 'template', type: 'string', required: true }, { key: 'purpose', type: 'string', options: ['TRANSACTIONAL', 'MARKETING'] }],
  create_task: [{ key: 'title', type: 'string', required: true }, { key: 'taskType', type: 'string' }, { key: 'assignee', type: 'string' }, { key: 'dueInHours', type: 'number' }, { key: 'priority', type: 'string', options: ['HIGH', 'MEDIUM', 'LOW'] }],
  assign_owner: [{ key: 'strategy', type: 'string' }, { key: 'userId', type: 'number' }],
  notify: [{ key: 'user', type: 'string' }, { key: 'title', type: 'string', required: true }, { key: 'link', type: 'string' }],
  update_field: [{ key: 'field', type: 'string', required: true }, { key: 'value', type: 'string' }],
  webhook: [{ key: 'url', type: 'string', required: true }],
  ai_generate: [{ key: 'prompt', type: 'text', required: true }, { key: 'outputKey', type: 'string', required: true }],
  ...EXT_FALLBACK_SCHEMAS,
  ...CAMPAIGN_FALLBACK_SCHEMAS,
  end: [],
};

const asType = (t: unknown): ConfigField['type'] => {
  const s = String(t ?? 'string').toLowerCase();
  if (s === 'number' || s === 'integer' || s === 'int') return 'number';
  if (s === 'boolean' || s === 'bool') return 'boolean';
  if (s === 'text' || s === 'textarea' || s === 'multiline') return 'text';
  return 'string';
};

/** Accepts the configSchema formats a backend may send: field array, JSON-schema object, or {key: type} map. */
export function parseConfigSchema(schema: unknown): ConfigField[] | null {
  if (!schema) return null;
  let s = schema;
  if (typeof s === 'string') {
    try { s = JSON.parse(s); } catch { return null; }
  }
  if (Array.isArray(s)) {
    return s.filter((f) => f && typeof f === 'object').map((f) => {
      const o = f as Record<string, unknown>;
      return { key: String(o.key ?? o.name), type: asType(o.type), required: !!o.required, options: (o.options ?? o.enum) as string[] | undefined, label: o.label as string | undefined };
    });
  }
  if (typeof s === 'object' && s !== null) {
    const o = s as Record<string, unknown>;
    if (o.properties && typeof o.properties === 'object') {
      const req = new Set(Array.isArray(o.required) ? (o.required as string[]) : []);
      return Object.entries(o.properties as Record<string, Record<string, unknown>>).map(([key, p]) => ({
        key, type: p?.format === 'textarea' ? 'text' : asType(p?.type), required: req.has(key), options: p?.enum as string[] | undefined, label: (p?.title ?? p?.description) as string | undefined,
      }));
    }
    return Object.entries(o).map(([key, v]) => {
      if (v && typeof v === 'object') {
        const p = v as Record<string, unknown>;
        return { key, type: asType(p.type), required: !!p.required, options: (p.options ?? p.enum) as string[] | undefined, label: p.label as string | undefined };
      }
      const str = String(v);
      return { key, type: asType(str.replace(/[?!]$/, '')), required: str.endsWith('!') };
    });
  }
  return null;
}

export interface ValidationIssue { key: string; params?: Record<string, unknown> }

const str = (n: WfNode, k: string) => {
  const v = n.config?.[k];
  return v === undefined || v === null || v === '' ? null : String(v);
};
const int = (n: WfNode, k: string) => {
  const v = Number(str(n, k));
  return Number.isFinite(v) ? v : 0;
};

/** Client-side mirror of WorkflowValidator.Validate (returns i18n keys under automation.*). */
export function validateWorkflow(def: WfDefinition, triggerEvent?: string | null): ValidationIssue[] {
  const errors: ValidationIssue[] = [];
  if (def.nodes.length === 0) return [{ key: 'automation.noNodes' }];
  const ids = new Set(def.nodes.map((n) => n.id));
  if (!def.start || !ids.has(def.start)) errors.push({ key: 'automation.noStart' });
  for (const n of def.nodes) {
    if (!KNOWN_NODE_TYPES.includes(n.type)) errors.push({ key: 'automation.unknownType', params: { id: n.id } });
    if (n.type !== 'end' && !n.next) errors.push({ key: 'automation.missingNext', params: { id: n.id } });
    const need = (field: string) => !str(n, field) && errors.push({ key: 'automation.missingField', params: { id: n.id, field } });
    switch (n.type) {
      case 'condition': need('field'); need('op'); break;
      case 'delay': if (int(n, 'minutes') <= 0 && int(n, 'hours') <= 0 && int(n, 'days') <= 0) errors.push({ key: 'automation.delayRequired', params: { id: n.id } }); break;
      case 'send_email': case 'send_sms': case 'send_zalo': need('to'); need('template'); break;
      case 'create_task': case 'notify': need('title'); break;
      case 'update_field': need('field'); break;
      case 'webhook': if (!/^https:\/\/\S+$/i.test(str(n, 'url') ?? '')) errors.push({ key: 'automation.webhookHttps', params: { id: n.id } }); break;
      case 'ai_generate': need('prompt'); need('outputKey'); break;
      default: errors.push(...validateExtNode(n, triggerEvent), ...validateCampaignNode(n, triggerEvent)); break;
    }
  }
  if (errors.length === 0 && hasCycleWithoutDelay(def)) errors.push({ key: 'automation.cycle' });
  return errors;
}

export function hasCycleWithoutDelay(def: WfDefinition): boolean {
  const byId = new Map(def.nodes.map((n) => [n.id, n]));
  const state = new Map<string, number>();
  const visit = (id: string): boolean => {
    const node = byId.get(id);
    if (!node || node.type === 'delay') return false;
    const s = state.get(id);
    if (s !== undefined) return s === 1;
    state.set(id, 1);
    for (const nx of [node.next, node.else]) if (nx && visit(nx)) return true;
    state.set(id, 2);
    return false;
  };
  return def.nodes.some((n) => visit(n.id));
}

export function parseDefinition(json: string | null | undefined): WfDefinition {
  if (!json) return { start: '', nodes: [] };
  try {
    const d = JSON.parse(json) as Partial<WfDefinition>;
    return { start: d.start ?? '', nodes: (d.nodes ?? []).map((n) => ({ ...n, config: n.config ?? {} })) };
  } catch {
    return { start: '', nodes: [] };
  }
}

/** Simple auto-layout for definitions saved without coordinates: BFS levels top-down. */
export function autoLayout(def: WfDefinition): WfDefinition {
  if (def.nodes.every((n) => typeof n.x === 'number' && typeof n.y === 'number')) return def;
  const level = new Map<string, number>();
  const byId = new Map(def.nodes.map((n) => [n.id, n]));
  const queue: string[] = def.start ? [def.start] : [];
  if (def.start) level.set(def.start, 0);
  while (queue.length) {
    const id = queue.shift()!;
    const n = byId.get(id);
    for (const nx of [n?.next, n?.else]) if (nx && !level.has(nx) && byId.has(nx)) { level.set(nx, (level.get(id) ?? 0) + 1); queue.push(nx); }
  }
  const perLevel = new Map<number, number>();
  return {
    ...def,
    nodes: def.nodes.map((n) => {
      const l = level.get(n.id) ?? (perLevel.size + 1);
      const i = perLevel.get(l) ?? 0;
      perLevel.set(l, i + 1);
      return { ...n, x: n.x ?? 80 + i * 260, y: n.y ?? 40 + l * 130 };
    }),
  };
}

/** One entry of `automation/meta` → `triggerEvents` (backend AutomationCatalog.TriggerEventMeta). */
export interface TriggerEventMeta { code: string; label: string; entityType: string; contextRoots: string[] }

/**
 * Normalises `triggerEvents` from `automation/meta`. The API sends objects `{code,label,entityType,contextRoots}`;
 * bare strings are accepted too (older payloads). Entries without a code are dropped.
 */
export function normalizeTriggerEvents(raw: unknown): TriggerEventMeta[] {
  if (!Array.isArray(raw)) return [];
  const out: TriggerEventMeta[] = [];
  for (const e of raw) {
    if (typeof e === 'string') {
      if (e) out.push({ code: e, label: e, entityType: '', contextRoots: [] });
      continue;
    }
    if (!e || typeof e !== 'object') continue;
    const o = e as Record<string, unknown>;
    const code = typeof o.code === 'string' ? o.code : '';
    if (!code) continue;
    out.push({
      code,
      label: typeof o.label === 'string' && o.label ? o.label : code,
      entityType: typeof o.entityType === 'string' ? o.entityType : '',
      contextRoots: Array.isArray(o.contextRoots) ? o.contextRoots.filter((r): r is string => typeof r === 'string') : [],
    });
  }
  return out;
}

/** Translated trigger label (`automation.events.<code>`); falls back to the server's label, then the code. */
export function triggerLabel(ev: Pick<TriggerEventMeta, 'code' | 'label'>): string {
  return tx(`automation.events.${ev.code}`, { defaultValue: ev.label || ev.code });
}

/** Trigger options for the select: every known event plus the workflow's current one (kept even if no longer listed). */
export function triggerOptions(events: TriggerEventMeta[], current: string): TriggerEventMeta[] {
  if (!current || events.some((e) => e.code === current)) return events;
  return [...events, { code: current, label: current, entityType: '', contextRoots: [] }];
}

/** `{{root.}}` placeholders the variable picker offers for a trigger (the data roots the engine loads into the context). */
export function placeholderRoots(events: TriggerEventMeta[], code: string): string[] {
  return events.find((e) => e.code === code)?.contextRoots ?? [];
}
