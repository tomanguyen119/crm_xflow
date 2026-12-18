import { parseDate } from './format';

const DAY = 86_400_000;

/** Whole-day index (UTC calendar day) of an ISO date / date-time. Backend dates are calendar dates without an offset. */
export function dayIndex(value: string | Date | null | undefined): number | null {
  const d = parseDate(value);
  return d ? Math.floor(d.getTime() / DAY) : null;
}

/** Calendar day index of "today" in Asia/Ho_Chi_Minh. */
export function todayIndex(now: Date = new Date()): number {
  const ymd = new Intl.DateTimeFormat('en-CA', { timeZone: 'Asia/Ho_Chi_Minh', year: 'numeric', month: '2-digit', day: '2-digit' }).format(now);
  return Math.floor(Date.parse(`${ymd}T00:00:00Z`) / DAY);
}

export interface GanttInputBar { id: number; parentId?: number | null; start: string; end: string; baselineStart?: string | null; baselineEnd?: string | null }
export interface GanttRow<B> { bar: B; depth: number; startDay: number; endDay: number; baselineStartDay: number | null; baselineEndDay: number | null }

/**
 * Orders bars as a tree (children right after their parent, original order kept) and converts dates to day indexes.
 * `minDay`/`maxDay` cover planned and baseline dates (inclusive) so every bar fits on the timeline.
 */
export function ganttLayout<B extends GanttInputBar>(bars: readonly B[]): { rows: GanttRow<B>[]; minDay: number; maxDay: number } {
  const ids = new Set(bars.map((b) => b.id));
  const children = new Map<number | null, B[]>();
  for (const b of bars) {
    const key = b.parentId != null && ids.has(b.parentId) ? b.parentId : null;
    children.set(key, [...(children.get(key) ?? []), b]);
  }
  const rows: GanttRow<B>[] = [];
  const seen = new Set<number>();
  const visit = (parent: number | null, depth: number) => {
    for (const b of children.get(parent) ?? []) {
      if (seen.has(b.id)) continue;
      seen.add(b.id);
      const s = dayIndex(b.start) ?? 0;
      const e = Math.max(dayIndex(b.end) ?? s, s);
      rows.push({ bar: b, depth, startDay: s, endDay: e, baselineStartDay: dayIndex(b.baselineStart), baselineEndDay: dayIndex(b.baselineEnd) });
      visit(b.id, depth + 1);
    }
  };
  visit(null, 0);
  let minDay = Infinity;
  let maxDay = -Infinity;
  for (const r of rows) {
    for (const d of [r.startDay, r.endDay, r.baselineStartDay, r.baselineEndDay]) {
      if (d === null) continue;
      minDay = Math.min(minDay, d);
      maxDay = Math.max(maxDay, d);
    }
  }
  if (!Number.isFinite(minDay)) { minDay = todayIndex(); maxDay = minDay; }
  return { rows, minDay, maxDay };
}

/** Splits a number of minutes into days / hours / minutes (absolute value). */
export function splitMinutes(total: number): { d: number; h: number; m: number } {
  const abs = Math.abs(Math.round(total));
  return { d: Math.floor(abs / 1440), h: Math.floor((abs % 1440) / 60), m: abs % 60 };
}

export type SlaState = 'met' | 'breached' | 'warning' | 'ok' | 'paused' | 'none';

/**
 * State of one SLA clock. `doneAt` is when the target was reached (first response / resolution).
 * `breachedFlag` comes from the backend scan and always wins. A clock is "warning" in the last `warnShare` of the window.
 */
export function slaState(opts: { dueAt?: string | null; doneAt?: string | null; breachedFlag?: boolean; startedAt?: string | null; paused?: boolean; warnShare?: number; now?: Date }): { state: SlaState; minutesLeft: number | null } {
  const now = (opts.now ?? new Date()).getTime();
  const due = parseDate(opts.dueAt)?.getTime();
  if (opts.breachedFlag) return { state: 'breached', minutesLeft: due !== undefined ? Math.round((due - now) / 60000) : null };
  if (due === undefined) return { state: 'none', minutesLeft: null };
  const done = parseDate(opts.doneAt)?.getTime();
  if (done !== undefined) return { state: done <= due ? 'met' : 'breached', minutesLeft: null };
  const left = Math.round((due - now) / 60000);
  if (opts.paused) return { state: 'paused', minutesLeft: left };
  if (left < 0) return { state: 'breached', minutesLeft: left };
  const start = parseDate(opts.startedAt)?.getTime();
  const share = opts.warnShare ?? 0.2;
  if (start !== undefined && due > start && (due - now) / (due - start) <= share) return { state: 'warning', minutesLeft: left };
  return { state: 'ok', minutesLeft: left };
}
