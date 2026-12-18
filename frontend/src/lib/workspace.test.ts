import { describe, expect, it } from 'vitest';
import {
  activityItem, activityParentLink, addDays, addMonths, dayStartUtc, deviceLabel, groupByDay, isDay, monthGrid, parseDueDays, parseKeywords, retentionErrors,
  safeLink, shiftAnchor, startOfWeek, taskItem, validateActivity, validateScoring, visibleRange, weekDays, weekdayIndex, weightsTotal,
  type ActivityForm, type CalendarActivity, type LeadScoringConfig,
} from './workspace';
import type { Task } from '@/types/models';

describe('calendar days', () => {
  it('does date arithmetic on Vietnamese calendar days', () => {
    expect(addDays('2026-12-31', 1)).toBe('2027-01-01');
    expect(addDays('2024-03-01', -1)).toBe('2024-02-29');
    expect(addMonths('2026-01-31', 1)).toBe('2026-02-01');
    expect(weekdayIndex('2026-12-14')).toBe(0); // Monday
    expect(weekdayIndex('2026-12-20')).toBe(6); // Sunday
    expect(startOfWeek('2026-12-20')).toBe('2026-12-14');
    expect(weekDays('2026-12-16')).toEqual(['2026-12-14', '2026-12-15', '2026-12-16', '2026-12-17', '2026-12-18', '2026-12-19', '2026-12-20']);
    expect(isDay('2026-02-30')).toBe(false);
    expect(isDay('2026-02-28')).toBe(true);
    expect(isDay('x')).toBe(false);
  });

  it('builds whole Monday-first weeks covering the month', () => {
    const g = monthGrid('2026-12-18');
    expect(g[0][0]).toBe('2026-11-30');
    expect(g[g.length - 1][6]).toBe('2027-01-03');
    expect(g.every((w) => w.length === 7)).toBe(true);
    expect(g.flat()).toContain('2026-12-31');
    // February 2027 starts on a Monday and ends on a Sunday: exactly 4 weeks
    expect(monthGrid('2027-02-10')).toHaveLength(4);
  });

  it('computes the visible range and moves the anchor per view', () => {
    expect(visibleRange('week', '2026-12-18')).toEqual({ from: '2026-12-14', to: '2026-12-21' });
    expect(visibleRange('list', '2026-12-18')).toEqual({ from: '2026-12-01', to: '2027-01-01' });
    expect(visibleRange('month', '2026-12-18')).toEqual({ from: '2026-11-30', to: '2027-01-04' });
    expect(shiftAnchor('week', '2026-12-18', 1)).toBe('2026-12-25');
    expect(shiftAnchor('month', '2026-12-18', -1)).toBe('2026-11-01');
  });

  it('converts a day start to UTC (UTC+7)', () => {
    expect(dayStartUtc('2026-12-18')).toBe('2026-12-17T17:00:00.000Z');
  });
});

const activity = (o: Partial<CalendarActivity> = {}): CalendarActivity => ({
  id: 1, entityType: 'LEAD', entityId: 5, activityType: 'MEETING', subject: 'Họp', activityAt: '2026-12-17T18:30:00Z', status: 'PLANNED', ...o,
});

describe('calendar items', () => {
  it('places items on their Vietnamese day, sorted by time, and flags overdue planned ones', () => {
    const now = Date.parse('2026-12-18T00:00:00Z');
    const late = activityItem(activity(), now); // 01:30 on 18/12 in Vietnam, but before `now`
    expect(late.day).toBe('2026-12-18');
    expect(late.overdue).toBe(true);
    expect(activityItem(activity({ status: 'DONE' }), now).overdue).toBe(false);
    const task = taskItem({ id: 9, title: 'Gọi lại', dueAt: '2026-12-17T20:00:00Z', priority: 'HIGH', status: 'OPEN', isOverdue: false } as Task);
    const early = activityItem(activity({ id: 2, activityAt: '2026-12-17T17:15:00Z' }), now);
    const m = groupByDay([late, task, early]);
    expect(m.get('2026-12-18')!.map((x) => x.key)).toEqual(['a2', 'a1', 't9']);
  });

  it('links an activity to its parent record (contacts open on their customer)', () => {
    expect(activityParentLink({ entityType: 'OPPORTUNITY', entityId: 4, customerId: 2 })).toBe('/opportunities/4');
    expect(activityParentLink({ entityType: 'CONTACT', entityId: 4, customerId: 2 })).toBe('/customers/2');
    expect(activityParentLink({ entityType: 'CONTACT', entityId: 4, customerId: null })).toBeNull();
  });
});

describe('validateActivity', () => {
  const f: ActivityForm = {
    entityType: 'LEAD', entityId: 3, activityType: 'CALL', subject: 'Gọi', content: '', location: '', at: '2026-12-18T09:00', durationMinutes: '30',
    status: 'PLANNED', reminderMinutes: '15', outcome: '',
  };
  it('accepts a valid planned activity', () => expect(validateActivity(f)).toEqual({}));
  it('requires the parent, subject and time', () => {
    expect(validateActivity({ ...f, entityId: null, subject: ' ', at: '' })).toEqual({ entityId: 'validation.required', subject: 'validation.required', at: 'validation.required' });
  });
  it('allows reminders only on planned activities and within range', () => {
    expect(validateActivity({ ...f, status: 'DONE' }).reminderMinutes).toBe('workspace.activities.reminderPlannedOnly');
    expect(validateActivity({ ...f, reminderMinutes: '20000' }).reminderMinutes).toBe('workspace.activities.reminderRange');
    expect(validateActivity({ ...f, durationMinutes: '1441' }).durationMinutes).toBe('workspace.activities.durationRange');
  });
});

describe('settings helpers', () => {
  it('parses payment due days', () => {
    expect(parseDueDays('1, 7,3 7')).toEqual([7, 3, 1]);
    expect(parseDueDays('')).toEqual([]);
    expect(parseDueDays('91')).toBeNull();
    expect(parseDueDays('2.5')).toBeNull();
    expect(parseDueDays('1,2,3,4,5,6,7,8,9,10,11')).toBeNull();
  });

  it('checks retention minimums (empty = keep forever)', () => {
    expect(retentionErrors({ auditLogDays: '', integrationLogDays: '30', messageLogDays: '3650', notificationDays: '' })).toEqual({});
    expect(retentionErrors({ auditLogDays: '100', integrationLogDays: '29', messageLogDays: '3651', notificationDays: 'x' }))
      .toEqual({ auditLogDays: 365, integrationLogDays: 30, messageLogDays: 30, notificationDays: 30 });
  });

  it('validates the scoring configuration like the server', () => {
    const c: LeadScoringConfig = {
      weights: { industry_fit: 15, company_size: 15, software_need: 15, engagement: 10, request_intent: 15, budget: 10, decision_maker: 10, deployment_readiness: 10 },
      hotThreshold: 70, warmThreshold: 45, qualifiedThreshold: 45, needKeywords: ['erp'], decisionTitles: ['ceo'], conBaseIndustryKeywords: ['xay dung'], landCoreIndustryKeywords: ['bat dong san'],
    };
    expect(weightsTotal(c.weights)).toBe(100);
    expect(validateScoring(c)).toEqual({});
    expect(validateScoring({ ...c, weights: { ...c.weights, budget: 20 } }).weights).toBe('workspace.scoring.weightsSum');
    expect(validateScoring({ ...c, weights: { ...c.weights, budget: -1 } }).weights).toBe('workspace.scoring.weightRange');
    expect(validateScoring({ ...c, warmThreshold: 70 }).warmThreshold).toBe('workspace.scoring.warmBelowHot');
    expect(validateScoring({ ...c, needKeywords: [] }).needKeywords).toBe('workspace.scoring.keywordsInvalid');
  });

  it('splits keywords, trimming and removing duplicates', () => {
    expect(parseKeywords(' ERP \nerp, phần  mềm\n\n,crm')).toEqual(['ERP', 'phần mềm', 'crm']);
  });
});

describe('sessions and search', () => {
  it('labels devices from the user agent', () => {
    expect(deviceLabel('Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0 Safari/537.36')).toBe('Chrome · Windows');
    expect(deviceLabel('Mozilla/5.0 (iPhone; CPU iPhone OS 17_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.0 Mobile/15E148 Safari/604.1')).toBe('Safari · iOS');
    expect(deviceLabel(null)).toBe('');
  });

  it('follows only in-app links', () => {
    expect(safeLink('/leads/1')).toBe('/leads/1');
    expect(safeLink('//evil.example')).toBeNull();
    expect(safeLink('https://evil.example')).toBeNull();
  });
});
