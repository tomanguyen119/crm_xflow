import { ApiError } from './api';

export interface Holiday { id: number; date: string; name: string; createdAt?: string; updatedAt?: string | null; rowVersion?: string | null }
export interface HolidayForm { date: string; name: string }

/** yyyy-MM-dd of a holiday (the API sends a DATE as `yyyy-MM-ddT00:00:00`). */
export const holidayDay = (h: Pick<Holiday, 'date'>): string => (h.date ?? '').slice(0, 10);

/** Day of week 0 (Sunday) … 6 of a yyyy-MM-dd date, independent of the browser time zone. */
export function weekday(day: string): number | null {
  const m = /^(\d{4})-(\d{2})-(\d{2})$/.exec(day);
  if (!m) return null;
  return new Date(Date.UTC(Number(m[1]), Number(m[2]) - 1, Number(m[3]))).getUTCDay();
}

export const holidayYear = (day: string): number | null => (/^\d{4}-/.test(day) ? Number(day.slice(0, 4)) : null);

export type HolidayErrorKey = 'holidays.dateRequired' | 'holidays.dateRange' | 'holidays.duplicate' | 'holidays.nameRequired' | 'holidays.nameTooLong';

/** Same rules as the API: date between 2000 and 2100, name 1–200 characters, one holiday per date. Returns i18n keys per field. */
export function validateHoliday(v: HolidayForm, existing: readonly Holiday[], editingId?: number | null): Partial<Record<keyof HolidayForm, HolidayErrorKey>> {
  const out: Partial<Record<keyof HolidayForm, HolidayErrorKey>> = {};
  const year = holidayYear(v.date);
  if (!v.date) out.date = 'holidays.dateRequired';
  else if (year === null || year < 2000 || year > 2100) out.date = 'holidays.dateRange';
  else if (existing.some((h) => holidayDay(h) === v.date && h.id !== editingId)) out.date = 'holidays.duplicate';
  const name = v.name.trim();
  if (!name) out.name = 'holidays.nameRequired';
  else if (name.length > 200) out.name = 'holidays.nameTooLong';
  return out;
}

/** 409 from POST/PUT when another holiday already uses the date (as opposed to a stale rowVersion). */
export function isDuplicateDateError(err: unknown): boolean {
  return err instanceof ApiError && err.status === 409 && /already a holiday|đã là ngày nghỉ/i.test(err.problem?.title ?? '');
}

export const sortHolidays = (rows: readonly Holiday[]): Holiday[] => [...rows].sort((a, b) => holidayDay(a).localeCompare(holidayDay(b)));

/** `ticketsRecalculated` of a POST/PUT/DELETE response (open business-hours tickets whose SLA deadlines were recomputed), or null when absent. */
/** Project managers told that the new holiday falls inside open tasks (POST/PUT response). */
export function projectsNotified(response: unknown): number {
  const n = response && typeof response === 'object' ? (response as { projectsNotified?: unknown }).projectsNotified : undefined;
  return typeof n === 'number' && Number.isFinite(n) && n > 0 ? n : 0;
}

export function ticketsRecalculated(response: unknown): number | null {
  if (!response || typeof response !== 'object') return null;
  const n = (response as { ticketsRecalculated?: unknown }).ticketsRecalculated;
  return typeof n === 'number' && Number.isFinite(n) && n >= 0 ? n : null;
}

export type HolidayToastKey = 'common.saved' | 'common.deleted' | 'holidays.savedRecalc' | 'holidays.savedNoRecalc' | 'holidays.deletedRecalc' | 'holidays.deletedNoRecalc';

/** Toast after a save/delete: says how many open tickets had their SLA deadlines recalculated (`{{count}}`). */
export function holidayToastKey(kind: 'saved' | 'deleted', recalculated: number | null): HolidayToastKey {
  if (recalculated === null) return kind === 'saved' ? 'common.saved' : 'common.deleted';
  if (recalculated === 0) return kind === 'saved' ? 'holidays.savedNoRecalc' : 'holidays.deletedNoRecalc';
  return kind === 'saved' ? 'holidays.savedRecalc' : 'holidays.deletedRecalc';
}
