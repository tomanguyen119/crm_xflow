/** Lead intake enrichment, assignment rules, lead merge and nurture sequences: API shapes and client-side helpers (the backend stays authoritative). */

export const NurtureChannels = ['EMAIL', 'SMS', 'ZALO'] as const;
export const NurtureSequenceStatuses = ['DRAFT', 'ACTIVE', 'PAUSED', 'ARCHIVED'] as const;
export const NurtureEnrollmentStatuses = ['ACTIVE', 'COMPLETED', 'EXITED'] as const;
export const NurtureEnrollableStatuses = ['NEW', 'CONTACTED', 'NURTURING', 'QUALIFIED'] as const;
export const AssignmentMethods = ['ROUND_ROBIN', 'LEAST_LOADED'] as const;
export const NURTURE_MAX_STEPS = 20;
export const NURTURE_MAX_DELAY_DAYS = 365;
/** Weekdays in the order of the SendDays string (Monday first). */
export const WEEKDAYS = ['mon', 'tue', 'wed', 'thu', 'fri', 'sat', 'sun'] as const;

export interface NurtureStep {
  id?: number | null;
  sortOrder?: number;
  name: string | null;
  channel: string;
  templateId: number | null;
  templateCode?: string | null;
  templateName?: string | null;
  templatePurpose?: string | null;
  delayDays: number;
  delayHours: number;
}

export interface NurtureSequenceListItem {
  id: number; name: string; description: string | null; status: string; autoEnroll: boolean; stepCount: number;
  activeCount: number; completedCount: number; exitedCount: number; sentCount: number; ownerUserId: number | null; ownerName: string | null;
  activatedAt: string | null; createdAt: string;
}

export interface NurtureSequenceForm {
  name: string; description: string | null; language: string;
  autoEnroll: boolean; autoStatuses: string[]; autoMinScore: number | null; autoMaxScore: number | null; autoGrades: string[]; autoProductLines: string[];
  exitOnReply: boolean; exitOnConverted: boolean; exitOnUnsubscribe: boolean; exitOnOpportunity: boolean; exitOnDisqualified: boolean;
  sendWindowStartHour: number; sendWindowEndHour: number; sendDays: string; skipHolidays: boolean;
  steps: NurtureStep[];
}

export interface NurtureSequence extends NurtureSequenceForm {
  id: number; status: string; activatedAt: string | null; ownerUserId: number | null; ownerName: string | null; createdAt: string;
  allowedActions: string[]; rowVersion: string | null;
}

export interface NurtureStepStats {
  stepId: number; sortOrder: number; name: string | null; channel: string; isDeleted: boolean;
  sent: number; skipped: number; failed: number; opened: number; clicked: number; replied: number; pending: number;
}
export interface NurtureStats { active: number; completed: number; exited: number; exitReasons: { reason: string; count: number }[]; steps: NurtureStepStats[] }

export interface NurtureEnrollment {
  id: number; sequenceId: number; sequenceName: string; sequenceStatus: string; leadId: number; leadCode: string | null; leadName: string | null; companyName: string | null;
  status: string; source: string; nextStepId: number | null; nextStepName: string | null; nextStepOrder: number | null; nextStepChannel: string | null;
  nextDueAt: string | null; stepsSent: number; stepCount: number; lastSentAt: string | null; repliedAt: string | null;
  exitReason: string | null; exitNote: string | null; exitedAt: string | null; completedAt: string | null; enrolledAt: string; enrolledBy: number | null;
}
export interface NurtureEvent { id: number; eventType: string; stepId: number | null; stepName: string | null; stepOrder: number | null; detail: string | null; userId: number | null; userName: string | null; occurredAt: string }
export interface NurtureStepRun {
  id: number; stepId: number; stepOrder: number; stepName: string | null; channel: string; recipient: string | null; status: string; skipReason: string | null; error: string | null;
  deliveryLogId: number | null; processedAt: string; firstOpenedAt: string | null; openCount: number; firstClickedAt: string | null; clickCount: number; repliedAt: string | null;
}
export interface NurtureTimeline { enrollment: NurtureEnrollment; events: NurtureEvent[]; runs: NurtureStepRun[] }
export interface NurtureEnrollResult { enrolled: number; enrollmentIds: number[]; skipped: { leadId: number; reason: string }[] }

export interface EnrichmentLog {
  id: number; step: string; field: string | null; oldValue: string | null; newValue: string | null; detail: string | null;
  refEntityType: string | null; refEntityId: number | null; refLabel: string | null; createdAt: string; createdBy: number | null;
}
export interface MergeCandidate {
  id: number; code: string; fullName: string | null; phone: string | null; email: string | null; companyName: string | null; taxCode: string | null;
  status: string | null; score: number | null; grade: string | null; ownerUserId: number | null; ownerName: string | null; createdAt: string;
  reasons: string[]; confidence: number; mergeable: boolean; fields: Record<string, unknown>;
}
export interface LeadMergeResult { targetLeadId: number; sourceLeadId: number; activitiesMoved: number; tasksMoved: number; filesMoved: number; opportunitiesMoved: number; fieldsUpdated: string[] }

export interface AssignmentRuleForm {
  name: string; priority: number; isActive: boolean; productLines: string[]; provinces: string[]; sourceChannels: string[]; sourceWebsites: string[];
  method: string; memberUserIds: number[];
}
export interface AssignmentRule extends Omit<AssignmentRuleForm, 'memberUserIds'> {
  id: number; lastAssignedUserId: number | null; assignedCount: number; lastAssignedAt: string | null;
  members: { userId: number; fullName: string | null; isActive: boolean }[]; rowVersion: string | null;
}
export interface AssignmentPreview { matched: boolean; ruleId: number | null; ownerUserId: number | null; ownerName: string | null; detail: string | null }

/** Mergeable lead fields, in display order (mirrors LeadMergeService.MergeFields). */
export const MERGE_FIELDS = [
  'fullName', 'phone', 'email', 'jobTitle', 'companyName', 'taxCode', 'industry', 'companySize', 'employeeCount', 'address', 'province',
  'website', 'companyDomain', 'productLine', 'needs', 'message', 'budget', 'customerId',
] as const;

export function emptySequence(): NurtureSequenceForm {
  return {
    name: '', description: null, language: 'vi', autoEnroll: false, autoStatuses: [], autoMinScore: null, autoMaxScore: null, autoGrades: [], autoProductLines: [],
    exitOnReply: true, exitOnConverted: true, exitOnUnsubscribe: true, exitOnOpportunity: true, exitOnDisqualified: true,
    sendWindowStartHour: 8, sendWindowEndHour: 17, sendDays: '1111100', skipHolidays: true, steps: [],
  };
}

export function toSequenceForm(s: NurtureSequence): NurtureSequenceForm {
  return {
    name: s.name, description: s.description, language: s.language, autoEnroll: s.autoEnroll, autoStatuses: [...s.autoStatuses],
    autoMinScore: s.autoMinScore, autoMaxScore: s.autoMaxScore, autoGrades: [...s.autoGrades], autoProductLines: [...s.autoProductLines],
    exitOnReply: s.exitOnReply, exitOnConverted: s.exitOnConverted, exitOnUnsubscribe: s.exitOnUnsubscribe, exitOnOpportunity: s.exitOnOpportunity,
    exitOnDisqualified: s.exitOnDisqualified, sendWindowStartHour: s.sendWindowStartHour, sendWindowEndHour: s.sendWindowEndHour, sendDays: s.sendDays,
    skipHolidays: s.skipHolidays, steps: s.steps.map((x) => ({ ...x })),
  };
}

/** Flips one weekday (0 = Monday) of a SendDays string. */
export function toggleDay(sendDays: string, index: number): string {
  const s = (sendDays.length === 7 ? sendDays : '1111100').split('');
  s[index] = s[index] === '1' ? '0' : '1';
  return s.join('');
}

/** Hours after enrollment at which each step becomes due (ignoring the send window). */
export function cumulativeOffsets(steps: Pick<NurtureStep, 'delayDays' | 'delayHours'>[]): number[] {
  let total = 0;
  return steps.map((s) => (total += (Number(s.delayDays) || 0) * 24 + (Number(s.delayHours) || 0)));
}

/** "D+3 08h"-style label of an offset in hours. */
export function offsetLabel(hours: number): string {
  const d = Math.floor(hours / 24);
  const h = hours % 24;
  return h ? `D+${d} ${h}h` : `D+${d}`;
}

export interface FormIssue { path: string; key: string; params?: Record<string, unknown> }

/** Client mirror of NurtureService validation; returns i18n keys under leadNurture.v.* (or validation.*). */
export function validateSequence(f: NurtureSequenceForm): FormIssue[] {
  const out: FormIssue[] = [];
  if (!f.name.trim()) out.push({ path: 'name', key: 'validation.required' });
  else if (f.name.trim().length > 200) out.push({ path: 'name', key: 'leadNurture.v.tooLong', params: { max: 200 } });
  if (!(f.sendWindowStartHour >= 0 && f.sendWindowStartHour <= 23 && f.sendWindowEndHour >= 1 && f.sendWindowEndHour <= 24 && f.sendWindowStartHour < f.sendWindowEndHour))
    out.push({ path: 'sendWindow', key: 'leadNurture.v.window' });
  if (!/^[01]{7}$/.test(f.sendDays) || !f.sendDays.includes('1')) out.push({ path: 'sendDays', key: 'leadNurture.v.sendDays' });
  if (f.autoMinScore != null && f.autoMaxScore != null && f.autoMinScore > f.autoMaxScore) out.push({ path: 'autoScore', key: 'leadNurture.v.scoreRange' });
  for (const v of [f.autoMinScore, f.autoMaxScore]) if (v != null && !(v >= 0 && v <= 100)) out.push({ path: 'autoScore', key: 'validation.range', params: { min: 0, max: 100 } });
  if (f.steps.length > NURTURE_MAX_STEPS) out.push({ path: 'steps', key: 'leadNurture.v.maxSteps', params: { max: NURTURE_MAX_STEPS } });
  f.steps.forEach((s, i) => {
    if (!s.templateId) out.push({ path: `steps.${i}.templateId`, key: 'validation.required' });
    if (!(Number.isInteger(s.delayDays) && s.delayDays >= 0 && s.delayDays <= NURTURE_MAX_DELAY_DAYS))
      out.push({ path: `steps.${i}.delayDays`, key: 'validation.range', params: { min: 0, max: NURTURE_MAX_DELAY_DAYS } });
    if (!(Number.isInteger(s.delayHours) && s.delayHours >= 0 && s.delayHours <= 23)) out.push({ path: `steps.${i}.delayHours`, key: 'validation.range', params: { min: 0, max: 23 } });
    if (s.name && s.name.length > 200) out.push({ path: `steps.${i}.name`, key: 'leadNurture.v.tooLong', params: { max: 200 } });
  });
  return out;
}

/** Request body of POST/PUT nurture-sequences. */
export function sequenceBody(f: NurtureSequenceForm, rowVersion?: string | null) {
  return {
    ...f, name: f.name.trim(), description: f.description?.trim() || null,
    steps: f.steps.map((s) => ({ id: s.id ?? null, name: s.name?.trim() || null, channel: s.channel, templateId: s.templateId, delayDays: s.delayDays, delayHours: s.delayHours })),
    rowVersion: rowVersion ?? null,
  };
}

export function moveItem<T>(list: T[], from: number, to: number): T[] {
  if (to < 0 || to >= list.length || from === to) return list;
  const copy = [...list];
  const [x] = copy.splice(from, 1);
  copy.splice(to, 0, x);
  return copy;
}

/** Fraction of `part` over `total` (null when total is 0). */
export function rate(part: number, total: number): number | null {
  return total > 0 ? part / total : null;
}

/** Display string of a merge field value. */
export function fieldText(v: unknown): string {
  if (v === null || v === undefined || v === '') return '';
  return String(v);
}

/** Merge fields where both leads have a different non-empty value (the user chooses which one wins). */
export function conflictingFields(target: Record<string, unknown>, source: Record<string, unknown>): string[] {
  return MERGE_FIELDS.filter((f) => {
    const a = fieldText(target[f]); const b = fieldText(source[f]);
    return a !== '' && b !== '' && a.trim().toLowerCase() !== b.trim().toLowerCase();
  });
}

/** Merge fields only the source has (they are copied automatically). */
export function fillableFields(target: Record<string, unknown>, source: Record<string, unknown>): string[] {
  return MERGE_FIELDS.filter((f) => fieldText(target[f]) === '' && fieldText(source[f]) !== '');
}

/** Splits free text ("a, b; c" or one per line) into a trimmed, de-duplicated list. */
export function splitList(text: string): string[] {
  const seen = new Set<string>();
  const out: string[] = [];
  for (const raw of text.split(/[,;\n]/)) {
    const v = raw.trim();
    if (v && !seen.has(v.toLowerCase())) { seen.add(v.toLowerCase()); out.push(v); }
  }
  return out;
}

export function validateRule(f: AssignmentRuleForm): FormIssue[] {
  const out: FormIssue[] = [];
  if (!f.name.trim()) out.push({ path: 'name', key: 'validation.required' });
  if (!(Number.isInteger(f.priority) && f.priority >= 0 && f.priority <= 10000)) out.push({ path: 'priority', key: 'validation.range', params: { min: 0, max: 10000 } });
  if (f.memberUserIds.length === 0) out.push({ path: 'memberUserIds', key: 'leadNurture.v.membersRequired' });
  if (f.memberUserIds.length > 100) out.push({ path: 'memberUserIds', key: 'leadNurture.v.maxMembers', params: { max: 100 } });
  return out;
}

export function emptyRule(): AssignmentRuleForm {
  return { name: '', priority: 100, isActive: true, productLines: [], provinces: [], sourceChannels: [], sourceWebsites: [], method: 'ROUND_ROBIN', memberUserIds: [] };
}

export function toRuleForm(r: AssignmentRule): AssignmentRuleForm {
  return {
    name: r.name, priority: r.priority, isActive: r.isActive, productLines: [...r.productLines], provinces: [...r.provinces], sourceChannels: [...r.sourceChannels],
    sourceWebsites: [...r.sourceWebsites], method: r.method, memberUserIds: r.members.map((m) => m.userId),
  };
}

/** Translates a backend enroll skip reason ("LEAD_STATUS_CONVERTED" → key + status). */
export function skipReasonKey(reason: string): { key: string; status?: string } {
  if (reason.startsWith('LEAD_STATUS_')) return { key: 'LEAD_STATUS', status: reason.slice('LEAD_STATUS_'.length) };
  return { key: reason };
}
