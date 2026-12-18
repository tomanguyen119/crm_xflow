import { describe, expect, it } from 'vitest';
import { ganttLayout, slaState, splitMinutes, dayIndex } from './delivery';
import { nextTicketStatuses } from './codes';

describe('ganttLayout', () => {
  it('orders children under parents and spans baseline dates', () => {
    const { rows, minDay, maxDay } = ganttLayout([
      { id: 2, parentId: 1, start: '2026-01-05T00:00:00', end: '2026-01-07T00:00:00' },
      { id: 1, parentId: null, start: '2026-01-05T00:00:00', end: '2026-01-10T00:00:00', baselineStart: '2026-01-03T00:00:00', baselineEnd: '2026-01-08T00:00:00' },
      { id: 3, parentId: null, start: '2026-01-11T00:00:00', end: '2026-01-11T00:00:00' },
    ]);
    expect(rows.map((r) => [r.bar.id, r.depth])).toEqual([[1, 0], [2, 1], [3, 0]]);
    expect(minDay).toBe(dayIndex('2026-01-03'));
    expect(maxDay).toBe(dayIndex('2026-01-11'));
  });
});

describe('slaState', () => {
  const now = new Date('2026-03-01T10:00:00Z');
  it('honours the backend breach flag', () => {
    expect(slaState({ dueAt: '2026-03-02T00:00:00Z', breachedFlag: true, now }).state).toBe('breached');
  });
  it('is met when done before due', () => {
    expect(slaState({ dueAt: '2026-03-01T12:00:00Z', doneAt: '2026-03-01T09:00:00Z', now }).state).toBe('met');
  });
  it('warns in the last part of the window and counts down', () => {
    const r = slaState({ startedAt: '2026-03-01T00:00:00Z', dueAt: '2026-03-01T11:00:00Z', now });
    expect(r).toEqual({ state: 'warning', minutesLeft: 60 });
    expect(slaState({ startedAt: '2026-03-01T00:00:00Z', dueAt: '2026-03-01T09:00:00Z', now }).state).toBe('breached');
  });
  it('splits minutes', () => {
    expect(splitMinutes(-1505)).toEqual({ d: 1, h: 1, m: 5 });
  });
});

describe('ticket transitions', () => {
  it('mirrors the backend table', () => {
    expect(nextTicketStatuses('IN_PROGRESS')).toEqual(['WAITING_CUSTOMER', 'WAITING_TEST', 'RESOLVED']);
    expect(nextTicketStatuses('CLOSED')).toEqual(['IN_PROGRESS']);
  });
});
