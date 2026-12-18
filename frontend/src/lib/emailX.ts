/** Email platform: API types and pure helpers for the sending-domain, suppression and designer screens. */
import { API_BASE_URL } from './api';

export const EmailProviderCodes = ['SMTP', 'SENDGRID', 'SES', 'MAILGUN'] as const;
export type EmailProviderCode = (typeof EmailProviderCodes)[number];

/** Settings channel (messaging/providers/{channel}) of each email provider. */
export const providerChannel: Record<EmailProviderCode, string> = {
  SMTP: 'email', SENDGRID: 'email_sendgrid', SES: 'email_ses', MAILGUN: 'email_mailgun',
};

export interface DnsRecord {
  id: number; purpose: string; recordType: string; host: string; value: string; matchMode: string; isRequired: boolean; source: string;
  status: string; foundValue?: string | null; checkedAt?: string | null;
}

export interface SendingDomain {
  id: number; domain: string; provider: EmailProviderCode; fromEmail: string; fromName?: string | null; replyTo?: string | null; isDefault: boolean;
  spfInclude?: string | null; dkimSelector?: string | null; status: string; providerDomainId?: string | null; providerSyncedAt?: string | null;
  lastCheckedAt?: string | null; verifiedAt?: string | null; lastError?: string | null; createdAt: string; providerConfigured: boolean; records: DnsRecord[];
}

export interface SendingDomainForm {
  domain: string; provider: EmailProviderCode; fromEmail: string; fromName: string; replyTo: string; spfInclude: string; dkimSelector: string; isDefault: boolean;
}

export interface Suppression {
  id: number; email: string; reason: string; detail?: string | null; source: string; deliveryLogId?: number | null; createdAt: string;
  createdBy?: number | null; createdByName?: string | null;
}
export const SuppressionReasons = ['HARD_BOUNCE', 'COMPLAINT', 'SOFT_BOUNCE_LIMIT', 'MANUAL'] as const;

export interface SoftBounce { email: string; bounceCount: number; firstBounceAt: string; lastBounceAt: string; lastDetail?: string | null }
export interface BouncePolicy { softBounceLimit: number }

export interface EmailEvent {
  id: number; provider: string; eventType: string; rawType?: string | null; recipient?: string | null; providerMessageId?: string | null;
  deliveryLogId?: number | null; outcome: string; detail?: string | null; occurredAt?: string | null; receivedAt: string;
}
export const EmailEventTypes = ['DELIVERED', 'HARD_BOUNCE', 'SOFT_BOUNCE', 'COMPLAINT', 'OPEN', 'CLICK', 'UNSUBSCRIBE', 'DEFERRED', 'DROPPED', 'OTHER'] as const;

export interface MergeField { key: string; group: string; labelVi: string; labelEn: string }
export interface AiStatus { configured: boolean; blockedReason?: string | null }
export interface AiResult { subject: string; texts: string[]; language: string; model: string; inputTokens?: number | null; outputTokens?: number | null }
export type AiAction = 'GENERATE' | 'REWRITE' | 'SHORTEN' | 'TRANSLATE';

export interface EmailTemplate {
  id: number; code: string; channel: string; purpose: string; language: string; name: string; subject?: string | null; body: string;
  providerTemplateId?: string | null; productLine?: string | null; isActive: boolean; designJson?: string | null; textBody?: string | null;
}

export interface TestResult { status: string; provider?: string | null; providerMessageId?: string | null; error?: string | null; output?: string | null }

/** Public URL a provider must call for delivery events. */
export function webhookUrl(provider: 'sendgrid' | 'ses' | 'mailgun', origin: string): string {
  const base = API_BASE_URL.replace(/\/api\/v1\/?$/, '');
  const root = /^https?:\/\//.test(base) ? base : `${origin}${base}`;
  return `${root.replace(/\/$/, '')}/api/public/email-events/${provider}`;
}

export function domainTone(status: string): 'success' | 'warning' | 'danger' | 'neutral' {
  return status === 'VERIFIED' || status === 'OK' ? 'success' : status === 'FAILED' || status === 'MISMATCH' || status === 'MISSING' || status === 'ERROR' ? 'danger' : status === 'PENDING' ? 'warning' : 'neutral';
}

export function domainFormBody(f: SendingDomainForm) {
  const opt = (s: string) => (s.trim() ? s.trim() : null);
  return {
    domain: f.domain.trim().toLowerCase(), provider: f.provider, fromEmail: f.fromEmail.trim(), fromName: opt(f.fromName), replyTo: opt(f.replyTo),
    spfInclude: f.provider === 'SMTP' ? opt(f.spfInclude) : null, dkimSelector: f.provider === 'SMTP' ? opt(f.dkimSelector) : null, isDefault: f.isDefault,
  };
}

/** Client-side check mirroring the server rules (the server stays authoritative). Returns field -> i18n key. */
export function validateDomainForm(f: SendingDomainForm): Record<string, string> {
  const e: Record<string, string> = {};
  const domain = f.domain.trim().toLowerCase();
  if (!domain) e.domain = 'validation.required';
  else if (!/^(?=.{4,253}$)([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]{2,63}$/.test(domain)) e.domain = 'validation.invalid';
  const from = f.fromEmail.trim().toLowerCase();
  if (!from) e.fromEmail = 'validation.required';
  else if (!/^[^@\s]+@[^@\s]+$/.test(from)) e.fromEmail = 'validation.email';
  else if (domain && !(from.endsWith(`@${domain}`) || from.endsWith(`.${domain}`))) e.fromEmail = 'emailX.domains.fromMustMatch';
  if (f.replyTo.trim() && !/^[^@\s]+@[^@\s]+\.[^@\s]+$/.test(f.replyTo.trim())) e.replyTo = 'validation.email';
  return e;
}

// ------------------------------------------------------------------ designer
export const BlockTypes = ['header', 'text', 'image', 'button', 'columns', 'divider', 'spacer', 'footer'] as const;
export type BlockType = (typeof BlockTypes)[number];
export const ColumnBlockTypes: BlockType[] = ['text', 'image', 'button', 'divider', 'spacer'];
export type Align = 'left' | 'center' | 'right';

export interface Block {
  type: BlockType;
  align?: Align;
  title?: string; logoUrl?: string; logoAlt?: string;
  text?: string; fontSize?: number; color?: string;
  src?: string; alt?: string; href?: string; width?: number;
  label?: string; backgroundColor?: string; textColor?: string;
  height?: number;
  unsubscribeLabel?: string;
  columns?: { blocks: Block[] }[];
}

export interface DesignSettings { backgroundColor?: string; contentColor?: string; textColor?: string; linkColor?: string; fontFamily?: string; preheader?: string }
export interface Design { version: 1; settings: DesignSettings; blocks: Block[] }

export function newBlock(type: BlockType, lang: string): Block {
  const en = lang === 'en';
  switch (type) {
    case 'header': return { type, title: '', align: 'center' };
    case 'text': return { type, text: '' };
    case 'image': return { type, src: '', alt: '', align: 'center' };
    case 'button': return { type, label: '', href: '', align: 'center' };
    case 'columns': return { type, columns: [{ blocks: [newBlock('text', lang)] }, { blocks: [newBlock('text', lang)] }] };
    case 'divider': return { type };
    case 'spacer': return { type, height: 24 };
    case 'footer': return { type, text: '', unsubscribeLabel: en ? 'Unsubscribe' : 'Hủy đăng ký nhận email' };
  }
}

export function emptyDesign(lang: string): Design {
  return { version: 1, settings: {}, blocks: [newBlock('text', lang), newBlock('footer', lang)] };
}

/** Parses a stored design; null when absent or unusable (the template stays in HTML mode). */
export function parseDesign(json: string | null | undefined): Design | null {
  if (!json) return null;
  try {
    const d = JSON.parse(json) as Partial<Design>;
    if (!d || typeof d !== 'object' || !Array.isArray(d.blocks)) return null;
    return { version: 1, settings: d.settings && typeof d.settings === 'object' ? d.settings : {}, blocks: d.blocks as Block[] };
  } catch {
    return null;
  }
}

/** Inserts a block before the footer (the footer always stays last). */
export function addBlock(d: Design, type: BlockType, lang: string): Design {
  const blocks = [...d.blocks];
  const footerAt = blocks.findIndex((b) => b.type === 'footer');
  if (type === 'footer') {
    if (footerAt >= 0) return d;
    blocks.push(newBlock('footer', lang));
  } else {
    blocks.splice(footerAt >= 0 ? footerAt : blocks.length, 0, newBlock(type, lang));
  }
  return { ...d, blocks };
}

export function updateBlock(d: Design, index: number, patch: Partial<Block>): Design {
  return { ...d, blocks: d.blocks.map((b, i) => (i === index ? { ...b, ...patch } : b)) };
}

/** Removing the footer is not allowed (unsubscribe link is mandatory). */
export function removeBlock(d: Design, index: number): Design {
  if (d.blocks[index]?.type === 'footer') return d;
  return { ...d, blocks: d.blocks.filter((_, i) => i !== index) };
}

/** Moves a block up/down; the footer and the slot just before it never swap. */
export function moveBlock(d: Design, index: number, delta: -1 | 1): Design {
  const to = index + delta;
  if (to < 0 || to >= d.blocks.length) return d;
  if (d.blocks[index].type === 'footer' || d.blocks[to].type === 'footer') return d;
  const blocks = [...d.blocks];
  [blocks[index], blocks[to]] = [blocks[to], blocks[index]];
  return { ...d, blocks };
}

type TextRef = { block: number; column?: number; inner?: number };

/** Text blocks (top level and inside columns) in document order: what the AI assistant reads and rewrites. */
export function collectTexts(d: Design): { ref: TextRef; text: string }[] {
  const out: { ref: TextRef; text: string }[] = [];
  d.blocks.forEach((b, i) => {
    if (b.type === 'text') out.push({ ref: { block: i }, text: b.text ?? '' });
    if (b.type === 'columns') b.columns?.forEach((c, ci) => c.blocks.forEach((x, xi) => { if (x.type === 'text') out.push({ ref: { block: i, column: ci, inner: xi }, text: x.text ?? '' }); }));
  });
  return out;
}

/**
 * Writes AI answers back in the same order; missing answers leave the block unchanged. Extra answers (GENERATE) are
 * ignored unless appendExtra, then added as new text blocks after the last top-level text block (before the footer).
 */
export function applyTexts(d: Design, texts: string[], appendExtra = false): Design {
  const refs = collectTexts(d).map((x) => x.ref);
  let next: Design = { ...d, blocks: d.blocks.map((b) => (b.type === 'columns' ? { ...b, columns: b.columns?.map((c) => ({ blocks: [...c.blocks] })) } : { ...b })) };
  refs.forEach((r, k) => {
    if (k >= texts.length) return;
    if (r.column === undefined) next = updateBlock(next, r.block, { text: texts[k] });
    else {
      const col = next.blocks[r.block].columns![r.column];
      col.blocks[r.inner!] = { ...col.blocks[r.inner!], text: texts[k] };
    }
  });
  if (appendExtra && texts.length > refs.length) {
    const blocks = [...next.blocks];
    const lastText = blocks.map((b) => b.type).lastIndexOf('text');
    const footerAt = blocks.findIndex((b) => b.type === 'footer');
    const at = lastText >= 0 ? lastText + 1 : footerAt >= 0 ? footerAt : blocks.length;
    blocks.splice(at, 0, ...texts.slice(refs.length).map((text): Block => ({ type: 'text', text })));
    next = { ...next, blocks };
  }
  return next;
}

/** Inserts {{key}} at the caret (or at the end). */
export function insertMergeField(value: string, key: string, caret?: number | null): { value: string; caret: number } {
  const token = `{{${key}}}`;
  const at = caret === null || caret === undefined || caret < 0 || caret > value.length ? value.length : caret;
  return { value: value.slice(0, at) + token + value.slice(at), caret: at + token.length };
}

/** Merge fields ({{name}}) used in a text. */
export function usedFields(text: string): string[] {
  return [...new Set([...text.matchAll(/\{\{\s*([a-zA-Z0-9_.]+)\s*\}\}/g)].map((m) => m[1]))];
}

/** Sample values for preview / test send: every merge field used, with its label as the value. */
export function sampleContext(fields: string[], catalogue: MergeField[], lang: string): Record<string, string> {
  const ctx: Record<string, string> = {};
  for (const f of fields) {
    if (f === 'unsubscribeUrl') continue;
    const m = catalogue.find((x) => x.key === f);
    ctx[f] = m ? `[${lang === 'en' ? m.labelEn : m.labelVi}]` : `[${f}]`;
  }
  return ctx;
}

export function designFields(d: Design, subject: string): string[] {
  return usedFields(`${subject}\n${JSON.stringify(d.blocks)}`);
}
