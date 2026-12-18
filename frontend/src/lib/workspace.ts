import i18n from '@/i18n';
import { api, type QueryParams } from './api';
import { enumLabel, type EnumGroup } from './i18n-helpers';
import { normalizePaged } from './hooks';
import { parseDate, toDateInput } from './format';
import type { Activity, Task } from '@/types/models';

/* ---------- API shapes (backend XFlow.Crm.Infrastructure.Workspace + ActivityService) ---------- */

export type ActivityStatus = 'PLANNED' | 'DONE' | 'CANCELLED';
export const ActivityStatuses: ActivityStatus[] = ['PLANNED', 'DONE', 'CANCELLED'];

export interface CalendarActivity extends Activity {
  status: ActivityStatus; location?: string | null; reminderMinutes?: number | null; completedAt?: string | null;
  entityName?: string | null;
}

export interface NotificationTypeCount { type: string; total: number; unread: number }
export interface NotificationPreference { type: string; group: string; inApp: boolean; email: boolean; isCustomized: boolean }

export interface Session {
  id: string; createdAt: string; lastUsedAt: string; expiresAt: string; ipAddress?: string | null; userAgent?: string | null;
  firstIpAddress?: string | null; isCurrent: boolean;
}

export interface SearchHit { id: number; title: string; subtitle?: string | null; status?: string | null; link: string }
export interface SearchGroup { key: string; total: number; items: SearchHit[] }
export interface GlobalSearchResult { query: string; groups: SearchGroup[] }

export interface SettingsEnvelope<T> { value: T; updatedAt?: string | null; updatedBy?: number | null }
export interface ReminderSettings { paymentDueDays: number[]; notifyAccountants: boolean; defaultActivityReminderMinutes: number | null }
export interface RetentionSettings {
  auditLogDays: number | null; integrationLogDays: number | null; messageLogDays: number | null; notificationDays: number | null; autoPurgeEnabled: boolean;
}
export interface RetentionTargetCount { category: string; table: string; days: number; cutoff: string; rows: number }
export interface RetentionRunResult { dryRun: boolean; ranAt: string; targets: RetentionTargetCount[]; total: number }

export const SCORING_CRITERIA = ['industry_fit', 'company_size', 'software_need', 'engagement', 'request_intent', 'budget', 'decision_maker', 'deployment_readiness'] as const;
export type ScoringCriterion = (typeof SCORING_CRITERIA)[number];
export interface LeadScoringConfig {
  weights: Record<string, number>; hotThreshold: number; warmThreshold: number; qualifiedThreshold: number;
  needKeywords: string[]; decisionTitles: string[]; conBaseIndustryKeywords: string[]; landCoreIndustryKeywords: string[];
}
export const KEYWORD_LISTS = ['needKeywords', 'decisionTitles', 'conBaseIndustryKeywords', 'landCoreIndustryKeywords'] as const;
export type KeywordList = (typeof KEYWORD_LISTS)[number];
export interface LeadScoringSettings { config: LeadScoringConfig; defaults: LeadScoringConfig; isDefault: boolean; updatedAt?: string | null; updatedBy?: number | null }
export interface ScoreReason { criterion: string; points: number; maxPoints: number; explanation: string }
export interface LeadScoreResult { score: number; grade: string; qualification: string; priority: string; reasons: ScoreReason[] }
export interface LeadRescoreResult { scanned: number; changed: number; gradeCounts: Record<string, number> }

/* ---------- Calendar days (Vietnamese calendar days as yyyy-MM-dd; UTC+7 has no DST) ---------- */

export type CalendarView = 'month' | 'week' | 'list';

const DAY_RE = /^\d{4}-\d{2}-\d{2}$/;
export const isDay = (s: string | null | undefined): s is string => {
  if (!s || !DAY_RE.test(s)) return false;
  const d = new Date(`${s}T00:00:00Z`);
  return !Number.isNaN(d.getTime()) && d.toISOString().slice(0, 10) === s;
};

const asUtc = (day: string) => new Date(`${day}T00:00:00Z`);
const fmt = (d: Date) => d.toISOString().slice(0, 10);

export function addDays(day: string, n: number): string {
  const d = asUtc(day);
  d.setUTCDate(d.getUTCDate() + n);
  return fmt(d);
}

/** 0 = Monday … 6 = Sunday. */
export const weekdayIndex = (day: string): number => (asUtc(day).getUTCDay() + 6) % 7;
export const startOfWeek = (day: string): string => addDays(day, -weekdayIndex(day));
export const startOfMonth = (day: string): string => `${day.slice(0, 7)}-01`;

export function addMonths(day: string, n: number): string {
  const d = asUtc(startOfMonth(day));
  d.setUTCMonth(d.getUTCMonth() + n);
  return fmt(d);
}

/** The 7 days (Mon–Sun) of the week containing `day`. */
export const weekDays = (day: string): string[] => Array.from({ length: 7 }, (_, i) => addDays(startOfWeek(day), i));

/** Whole weeks (Mon–Sun) covering the month of `day`. */
export function monthGrid(day: string): string[][] {
  const first = startOfMonth(day);
  const last = addDays(addMonths(first, 1), -1);
  const weeks: string[][] = [];
  for (let w = startOfWeek(first); w <= last; w = addDays(w, 7)) weeks.push(weekDays(w));
  return weeks;
}

/** Visible day range [from, to) of a view. The list view shows the month. */
export function visibleRange(view: CalendarView, anchor: string): { from: string; to: string } {
  if (view === 'week') { const s = startOfWeek(anchor); return { from: s, to: addDays(s, 7) }; }
  if (view === 'list') { const s = startOfMonth(anchor); return { from: s, to: addMonths(s, 1) }; }
  const g = monthGrid(anchor);
  return { from: g[0][0], to: addDays(g[g.length - 1][6], 1) };
}

/** Moves the anchor one period back (-1) or forward (+1). */
export const shiftAnchor = (view: CalendarView, anchor: string, dir: -1 | 1): string => (view === 'week' ? addDays(anchor, 7 * dir) : addMonths(anchor, dir));

/** Start of a Vietnamese calendar day as an ISO UTC instant (for API range filters). */
export const dayStartUtc = (day: string): string => new Date(`${day}T00:00:00+07:00`).toISOString();

/* ---------- Calendar items ---------- */

export interface CalendarItem {
  key: string; kind: 'activity' | 'task'; id: number; at: string; day: string; title: string; type: string; status: string;
  overdue: boolean; activity?: CalendarActivity; task?: Task;
}

export function activityItem(a: CalendarActivity, now = Date.now()): CalendarItem {
  return {
    key: `a${a.id}`, kind: 'activity', id: a.id, at: a.activityAt, day: toDateInput(a.activityAt), title: a.subject, type: a.activityType, status: a.status,
    overdue: a.status === 'PLANNED' && (parseDate(a.activityAt)?.getTime() ?? now) < now, activity: a,
  };
}

export function taskItem(t: Task): CalendarItem {
  return {
    key: `t${t.id}`, kind: 'task', id: t.id, at: t.dueAt ?? '', day: toDateInput(t.dueAt), title: t.title, type: 'TASK', status: t.status,
    overdue: !!t.isOverdue, task: t,
  };
}

/** Items grouped by day, each day sorted by time. */
export function groupByDay(items: CalendarItem[]): Map<string, CalendarItem[]> {
  const m = new Map<string, CalendarItem[]>();
  for (const it of items) {
    if (!it.day) continue;
    const list = m.get(it.day) ?? [];
    list.push(it);
    m.set(it.day, list);
  }
  for (const list of m.values()) list.sort((a, b) => a.at.localeCompare(b.at) || a.key.localeCompare(b.key));
  return m;
}

/** Reads every page of a list endpoint (page size 200, bounded) so a busy month is never cut off silently. */
export async function fetchAllPages<T>(path: string, query: QueryParams, signal?: AbortSignal, maxPages = 10): Promise<{ items: T[]; truncated: boolean }> {
  const items: T[] = [];
  for (let page = 1; page <= maxPages; page++) {
    const r = normalizePaged<T>(await api.get(path, { ...query, page, pageSize: 200 }, signal));
    items.push(...r.items);
    if (items.length >= r.total || r.items.length === 0) return { items, truncated: false };
  }
  return { items, truncated: true };
}

/* ---------- Activity form ---------- */

export interface ActivityForm {
  entityType: string; entityId: number | null; activityType: string; subject: string; content: string; location: string;
  at: string; durationMinutes: string; status: ActivityStatus; reminderMinutes: string; outcome: string;
}

export type ActivityFormErrors = Partial<Record<keyof ActivityForm, string>>;

/** Client checks mirroring ActivityService.ValidateSchedule; values are i18n keys. */
export function validateActivity(f: ActivityForm): ActivityFormErrors {
  const e: ActivityFormErrors = {};
  if (!f.entityType) e.entityType = 'validation.required';
  if (!f.entityId) e.entityId = 'validation.required';
  if (!f.activityType) e.activityType = 'validation.required';
  if (!f.subject.trim()) e.subject = 'validation.required';
  else if (f.subject.trim().length > 300) e.subject = 'workspace.activities.subjectTooLong';
  if (!f.at) e.at = 'validation.required';
  if (f.durationMinutes) { const n = Number(f.durationMinutes); if (!Number.isInteger(n) || n < 0 || n > 1440) e.durationMinutes = 'workspace.activities.durationRange'; }
  if (f.reminderMinutes) {
    const n = Number(f.reminderMinutes);
    if (!Number.isInteger(n) || n < 0 || n > 10080) e.reminderMinutes = 'workspace.activities.reminderRange';
    else if (f.status !== 'PLANNED') e.reminderMinutes = 'workspace.activities.reminderPlannedOnly';
  }
  if (f.location.length > 300) e.location = 'workspace.activities.locationTooLong';
  return e;
}

/* ---------- Settings helpers ---------- */

/** Parses "7, 3, 1" into distinct days sorted descending; null when a value is not a whole number 0–90 or there are more than 10. */
export function parseDueDays(text: string): number[] | null {
  const parts = text.split(/[,;\s]+/).map((s) => s.trim()).filter(Boolean);
  const nums = parts.map(Number);
  if (nums.some((n) => !Number.isInteger(n) || n < 0 || n > 90)) return null;
  const distinct = [...new Set(nums)].sort((a, b) => b - a);
  return distinct.length > 10 ? null : distinct;
}

export const RETENTION_FIELDS = ['auditLogDays', 'integrationLogDays', 'messageLogDays', 'notificationDays'] as const;
export type RetentionField = (typeof RETENTION_FIELDS)[number];
export const RETENTION_MIN: Record<RetentionField, number> = { auditLogDays: 365, integrationLogDays: 30, messageLogDays: 30, notificationDays: 30 };
export const RETENTION_MAX = 3650;

/** Field → minimum days it violates (empty = keep forever is valid). */
export function retentionErrors(s: Record<RetentionField, string>): Partial<Record<RetentionField, number>> {
  const e: Partial<Record<RetentionField, number>> = {};
  for (const f of RETENTION_FIELDS) {
    const v = s[f].trim();
    if (!v) continue;
    const n = Number(v);
    if (!Number.isInteger(n) || n < RETENTION_MIN[f] || n > RETENTION_MAX) e[f] = RETENTION_MIN[f];
  }
  return e;
}

export const weightsTotal = (w: Record<string, number>): number => SCORING_CRITERIA.reduce((s, k) => s + (Number(w[k]) || 0), 0);

/** Splits a textarea (one keyword per line or comma separated) into trimmed, distinct entries. */
export function parseKeywords(text: string): string[] {
  const seen = new Set<string>();
  const out: string[] = [];
  for (const raw of text.split(/[\n,]+/)) {
    const k = raw.trim().replace(/\s+/g, ' ');
    if (!k || seen.has(k.toLowerCase())) continue;
    seen.add(k.toLowerCase());
    out.push(k);
  }
  return out;
}

export type ScoringErrors = Partial<Record<'weights' | 'hotThreshold' | 'warmThreshold' | 'qualifiedThreshold' | KeywordList, string>>;

/** Client checks mirroring LeadScoringConfig.Validate; values are i18n keys. */
export function validateScoring(c: LeadScoringConfig): ScoringErrors {
  const e: ScoringErrors = {};
  if (SCORING_CRITERIA.some((k) => !Number.isInteger(c.weights[k]) || c.weights[k] < 0 || c.weights[k] > 100)) e.weights = 'workspace.scoring.weightRange';
  else if (weightsTotal(c.weights) !== 100) e.weights = 'workspace.scoring.weightsSum';
  const pct = (n: number) => Number.isInteger(n) && n >= 1 && n <= 100;
  if (!pct(c.hotThreshold)) e.hotThreshold = 'workspace.scoring.thresholdRange';
  if (!pct(c.warmThreshold)) e.warmThreshold = 'workspace.scoring.thresholdRange';
  else if (pct(c.hotThreshold) && c.warmThreshold >= c.hotThreshold) e.warmThreshold = 'workspace.scoring.warmBelowHot';
  if (!pct(c.qualifiedThreshold)) e.qualifiedThreshold = 'workspace.scoring.thresholdRange';
  for (const k of KEYWORD_LISTS) {
    const list = c[k];
    if (list.length < 1 || list.length > 200 || list.some((x) => x.length > 60)) e[k] = 'workspace.scoring.keywordsInvalid';
  }
  return e;
}

/* ---------- Sessions ---------- */

/** Short "Browser · OS" label of a user agent string. */
export function deviceLabel(ua: string | null | undefined): string {
  if (!ua) return '';
  const browser = /Edg\//.test(ua) ? 'Edge' : /OPR\/|Opera/.test(ua) ? 'Opera' : /Firefox\//.test(ua) ? 'Firefox'
    : /Chrome\//.test(ua) ? 'Chrome' : /Safari\//.test(ua) ? 'Safari' : /curl|okhttp|python|PostmanRuntime/i.test(ua) ? ua.split(/[/ ]/)[0] : '';
  const os = /Windows/.test(ua) ? 'Windows' : /Android/.test(ua) ? 'Android' : /iPhone|iPad|iOS/.test(ua) ? 'iOS' : /Mac OS X|Macintosh/.test(ua) ? 'macOS'
    : /Linux/.test(ua) ? 'Linux' : '';
  const label = [browser, os].filter(Boolean).join(' · ');
  return label || ua.slice(0, 60);
}

/* ---------- Global search ---------- */

export const SEARCH_GROUPS = ['leads', 'customers', 'contacts', 'opportunities', 'quotations', 'contracts', 'projects', 'tickets', 'products'] as const;

/** Only in-app relative links are followed. */
export const safeLink = (link: string | null | undefined): string | null => (link && link.startsWith('/') && !link.startsWith('//') ? link : null);

/** Route of an activity's parent record (contacts open on their customer). */
export function activityParentLink(a: Pick<CalendarActivity, 'entityType' | 'entityId' | 'customerId'>): string | null {
  const routes: Record<string, string> = { LEAD: '/leads', CUSTOMER: '/customers', OPPORTUNITY: '/opportunities', QUOTATION: '/quotations', CONTRACT: '/contracts' };
  if (a.entityType === 'CONTACT') return a.customerId ? `/customers/${a.customerId}` : null;
  const base = routes[a.entityType];
  return base ? `${base}/${a.entityId}` : null;
}

const SEARCH_STATUS_ENUM: Record<string, EnumGroup> = {
  leads: 'leadStatus', customers: 'customerStatus', opportunities: 'stage', quotations: 'quotationStatus', contracts: 'contractStatus',
  projects: 'projectStatus', tickets: 'ticketStatus',
};

/** Translated status of a search hit (the enum of its group); products show active / inactive. */
export function searchStatusLabel(group: string, status: string | null | undefined): string | null {
  if (!status) return null;
  if (group === 'products') return i18n.t(status === 'ACTIVE' ? 'common.active' : 'common.inactive');
  const g = SEARCH_STATUS_ENUM[group];
  return g ? enumLabel(g, status) : status;
}
