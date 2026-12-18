import { describe, expect, it } from 'vitest';
import { ApiError } from './api';
import { holidayDay, holidayToastKey, isDuplicateDateError, sortHolidays, ticketsRecalculated, projectsNotified, validateHoliday, weekday } from './holidays';

const rows = [
  { id: 2, date: '2027-09-02T00:00:00', name: 'Quốc khánh' },
  { id: 1, date: '2027-01-01T00:00:00', name: 'Tết Dương lịch' },
];

describe('holidays', () => {
  it('reads the day and weekday without time-zone drift', () => {
    expect(holidayDay(rows[0])).toBe('2027-09-02');
    expect(weekday('2027-09-02')).toBe(4);
    expect(weekday('bad')).toBeNull();
  });

  it('validates like the API, including duplicate dates', () => {
    expect(validateHoliday({ date: '', name: ' ' }, rows)).toEqual({ date: 'holidays.dateRequired', name: 'holidays.nameRequired' });
    expect(validateHoliday({ date: '1999-12-31', name: 'x' }, rows).date).toBe('holidays.dateRange');
    expect(validateHoliday({ date: '2027-01-01', name: 'x' }, rows).date).toBe('holidays.duplicate');
    expect(validateHoliday({ date: '2027-01-01', name: 'x' }, rows, 1)).toEqual({});
    expect(validateHoliday({ date: '2027-04-30', name: 'x'.repeat(201) }, rows).name).toBe('holidays.nameTooLong');
  });

  it('tells a duplicate-date conflict from a stale-row conflict', () => {
    expect(isDuplicateDateError(new ApiError(409, { status: 409, code: 'conflict', title: 'Ngày 01/01/2027 đã là ngày nghỉ "Tết" / 2027-01-01 is already a holiday.' }))).toBe(true);
    expect(isDuplicateDateError(new ApiError(409, { status: 409, code: 'conflict', title: 'Dữ liệu đã bị thay đổi bởi người khác / The record was modified by someone else.' }))).toBe(false);
  });

  it('sorts by date', () => {
    expect(sortHolidays(rows).map((h) => h.id)).toEqual([1, 2]);
  });
});

describe('SLA recalculation toast', () => {
  it('reads projectsNotified (0 when missing or invalid)', () => {
    expect(projectsNotified({ projectsNotified: 2 })).toBe(2);
    expect(projectsNotified({ projectsNotified: -1 })).toBe(0);
    expect(projectsNotified(undefined)).toBe(0);
  });

  it('reads ticketsRecalculated from POST/PUT/DELETE responses', () => {
    expect(ticketsRecalculated({ id: 1, date: '2027-01-01', name: 'x', ticketsRecalculated: 4 })).toBe(4);
    expect(ticketsRecalculated({ ticketsRecalculated: 0 })).toBe(0);
    expect(ticketsRecalculated(undefined)).toBeNull();
    expect(ticketsRecalculated({ ticketsRecalculated: '4' })).toBeNull();
    expect(ticketsRecalculated({ ticketsRecalculated: -1 })).toBeNull();
  });
  it('picks the message for save and delete', () => {
    expect(holidayToastKey('saved', 3)).toBe('holidays.savedRecalc');
    expect(holidayToastKey('saved', 0)).toBe('holidays.savedNoRecalc');
    expect(holidayToastKey('saved', null)).toBe('common.saved');
    expect(holidayToastKey('deleted', 2)).toBe('holidays.deletedRecalc');
    expect(holidayToastKey('deleted', 0)).toBe('holidays.deletedNoRecalc');
    expect(holidayToastKey('deleted', null)).toBe('common.deleted');
  });
});
