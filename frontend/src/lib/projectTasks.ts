/** Project task helpers: checklist JSON, collaborator id lists, change history and checklist templates (shapes as returned by the API). */
import { ProjectStatuses } from '@/lib/codes';
import type { ProjectMember } from '@/types/delivery';

export interface ChecklistItem { text: string; done: boolean }

/** Parses prj.ProjectTasks.ChecklistJson ([{text, done}]); anything unreadable yields an empty list (the server validates on save). */
export function parseChecklist(json: string | null | undefined): ChecklistItem[] {
  if (!json) return [];
  try {
    const raw: unknown = JSON.parse(json);
    if (!Array.isArray(raw)) return [];
    return raw
      .filter((x): x is Record<string, unknown> => !!x && typeof x === 'object')
      .map((x) => ({ text: typeof x.text === 'string' ? x.text : '', done: x.done === true }))
      .filter((x) => x.text.trim() !== '');
  } catch {
    return [];
  }
}

/** Items with text only (trimmed); null when the checklist is empty. */
export function serializeChecklist(items: ChecklistItem[]): string | null {
  const clean = items.map((i) => ({ text: i.text.trim(), done: i.done })).filter((i) => i.text);
  return clean.length ? JSON.stringify(clean) : null;
}

export function checklistDone(items: ChecklistItem[]): { done: number; total: number } {
  return { done: items.filter((i) => i.done).length, total: items.length };
}

export const MAX_CHECKLIST_ITEMS = 100;
export const MAX_CHECKLIST_TEXT = 500;
export const MAX_COLLABORATORS = 20;

/** Client-side checks mirroring the server: every item has text (max 500), at most 100 items. Returns an i18n key or null. */
export function checklistError(items: ChecklistItem[]): 'projectTasks.checklistEmptyItem' | 'projectTasks.checklistTooLong' | 'projectTasks.checklistTooMany' | null {
  if (items.length > MAX_CHECKLIST_ITEMS) return 'projectTasks.checklistTooMany';
  if (items.some((i) => !i.text.trim())) return 'projectTasks.checklistEmptyItem';
  if (items.some((i) => i.text.trim().length > MAX_CHECKLIST_TEXT)) return 'projectTasks.checklistTooLong';
  return null;
}

export function parseIds(csv: string | null | undefined): number[] {
  if (!csv) return [];
  const out: number[] = [];
  for (const p of csv.split(',')) {
    const n = Number(p.trim());
    if (Number.isInteger(n) && n > 0 && !out.includes(n)) out.push(n);
  }
  return out;
}

export const idsToCsv = (ids: number[]): string | null => (ids.length ? ids.join(',') : null);

/** Project members who can approve or collaborate on tasks (staff roles; not the customer's people nor observers). */
export const teamMembers = (members: ProjectMember[]): ProjectMember[] => members.filter((m) => m.projectRole !== 'CUSTOMER' && m.projectRole !== 'OBSERVER');

export interface TaskHistoryEntry {
  id: number; action: 'CREATE' | 'UPDATE' | 'PROGRESS' | 'DELETE' | string; field?: string | null; oldValue?: string | null; newValue?: string | null;
  changedBy?: number | null; changedByName?: string | null; changedAt: string;
}

export const HISTORY_FIELDS = [
  'title', 'description', 'phase', 'parentTask', 'skill', 'assignee', 'reviewer', 'approver', 'collaborators', 'startDate', 'dueDate', 'priority', 'status',
  'progress', 'milestone', 'customerVisible', 'requiresApproval', 'approvalType', 'checklist', 'internalNote',
] as const;
export type HistoryField = (typeof HISTORY_FIELDS)[number];
export const isHistoryField = (f: string | null | undefined): f is HistoryField => !!f && (HISTORY_FIELDS as readonly string[]).includes(f);

/** How a history value is shown: enum codes and booleans are translated, dates formatted, progress gets a %. */
export function historyValueKind(field: string | null | undefined): 'status' | 'priority' | 'approvalType' | 'bool' | 'date' | 'percent' | 'text' {
  switch (field) {
    case 'status': return 'status';
    case 'priority': return 'priority';
    case 'approvalType': return 'approvalType';
    case 'milestone': case 'customerVisible': case 'requiresApproval': return 'bool';
    case 'startDate': case 'dueDate': return 'date';
    case 'progress': return 'percent';
    default: return 'text';
  }
}

// ---- checklist templates
export interface TemplateItem {
  id?: number; sortOrder?: number; phaseCode: string; title: string; skillCode?: string | null; durationDays: number; isMilestone: boolean;
  requiresCustomerApproval: boolean; approvalType?: string | null; isCustomerVisible: boolean;
}
export interface ChecklistTemplateListItem { id: number; code: string; name: string; productLine: string; isActive: boolean; itemsJson?: string | null }
export interface ChecklistTemplate { id: number; code: string; name: string; productLine: string; isActive: boolean; createdAt?: string; updatedAt?: string | null; items: TemplateItem[]; rowVersion?: string | null }

/** Phases a template item can be placed in (the project lifecycle without its start/end/side states). */
export const TemplatePhases = ProjectStatuses.filter((s) => !['PENDING', 'COMPLETED', 'ON_HOLD', 'CANCELLED'].includes(s));

export function templateItemCount(t: ChecklistTemplateListItem): number {
  if (!t.itemsJson) return 0;
  try { const v: unknown = JSON.parse(t.itemsJson); return Array.isArray(v) ? v.length : 0; } catch { return 0; }
}

export type TemplateFormErrors = Partial<Record<'code' | 'name' | 'productLine' | 'items', string>> & { itemErrors?: Record<number, string> };

/** Mirrors the server rules; values are i18n keys. */
export function validateTemplate(v: { code: string; name: string; productLine: string; items: TemplateItem[] }, isNew: boolean): TemplateFormErrors {
  const e: TemplateFormErrors = {};
  if (isNew && !/^[A-Za-z0-9_-]{1,50}$/.test(v.code.trim())) e.code = 'projectTasks.tplCodeInvalid';
  if (!v.name.trim() || v.name.trim().length > 200) e.name = 'projectTasks.tplNameRequired';
  if (!v.productLine) e.productLine = 'validation.required';
  if (v.items.length === 0 || v.items.length > 300) e.items = 'projectTasks.tplItemsRequired';
  const itemErrors: Record<number, string> = {};
  v.items.forEach((i, idx) => {
    if (!i.title.trim() || i.title.trim().length > 300) itemErrors[idx] = 'projectTasks.tplItemTitle';
    else if (!(Number.isInteger(i.durationDays) && i.durationDays >= 1 && i.durationDays <= 365)) itemErrors[idx] = 'projectTasks.tplItemDuration';
    else if (i.requiresCustomerApproval && !i.approvalType) itemErrors[idx] = 'projectTasks.tplItemApproval';
  });
  if (Object.keys(itemErrors).length) e.itemErrors = itemErrors;
  return e;
}
