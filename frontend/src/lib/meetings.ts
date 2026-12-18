import type { MeetingInput, MeetingStatus } from '@/types/meetings';
import { parseDate } from '@/lib/format';

/** Client-side checks mirroring the API (end after start, a place or an http(s) link). Returns i18n keys under projectMeetings.validation. */
export function validateMeeting(m: MeetingInput): Partial<Record<'title' | 'endAt' | 'location' | 'onlineUrl' | 'startAt', string>> {
  const e: Partial<Record<'title' | 'endAt' | 'location' | 'onlineUrl' | 'startAt', string>> = {};
  if (!m.title.trim()) e.title = 'validation.required';
  if (!m.startAt) e.startAt = 'validation.required';
  if (!m.endAt) e.endAt = 'validation.required';
  else if (m.startAt && new Date(m.endAt) <= new Date(m.startAt)) e.endAt = 'projectMeetings.validation.endAfterStart';
  if (!m.location?.trim() && !m.onlineUrl?.trim()) e.location = 'projectMeetings.validation.where';
  if (m.onlineUrl?.trim() && !/^https?:\/\/[^\s/]+/i.test(m.onlineUrl.trim())) e.onlineUrl = 'projectMeetings.validation.link';
  return e;
}

/** Splits meetings into upcoming (scheduled, not yet ended; soonest first) and the rest (latest first). */
export function splitMeetings<T extends { status: MeetingStatus; startAt: string; endAt: string }>(rows: T[], now = new Date()): { upcoming: T[]; past: T[] } {
  const end = (m: T) => parseDate(m.endAt)?.getTime() ?? 0;
  const start = (m: T) => parseDate(m.startAt)?.getTime() ?? 0;
  const upcoming = rows.filter((m) => m.status === 'SCHEDULED' && end(m) >= now.getTime()).sort((a, b) => start(a) - start(b));
  const past = rows.filter((m) => !upcoming.includes(m)).sort((a, b) => start(b) - start(a));
  return { upcoming, past };
}
