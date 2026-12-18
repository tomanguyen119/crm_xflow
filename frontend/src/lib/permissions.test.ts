import { describe, expect, it } from 'vitest';
import { hasPermission, P } from './permissions';

describe('hasPermission', () => {
  const granted = ['leads.view', 'customers.*', 'TICKETS.VIEW'];
  it('allows when nothing is required', () => {
    expect(hasPermission([], undefined)).toBe(true);
  });
  it('denies with no grants', () => {
    expect(hasPermission(undefined, P.LeadsView)).toBe(false);
    expect(hasPermission([], P.LeadsView)).toBe(false);
  });
  it('matches exact codes case-insensitively', () => {
    expect(hasPermission(granted, 'leads.view')).toBe(true);
    expect(hasPermission(granted, 'tickets.view')).toBe(true);
    expect(hasPermission(granted, 'leads.delete')).toBe(false);
  });
  it('supports module wildcards and the global wildcard', () => {
    expect(hasPermission(granted, 'customers.delete')).toBe(true);
    expect(hasPermission(['*'], 'roles.manage')).toBe(true);
    // a module wildcard does not leak into a module with a longer name
    expect(hasPermission(['projects.*'], 'projects.tasks.update')).toBe(true);
    expect(hasPermission(['project.*'], 'projects.view')).toBe(false);
  });
  it('requires all entries of an array and any entry of anyOf', () => {
    expect(hasPermission(granted, ['leads.view', 'customers.view'])).toBe(true);
    expect(hasPermission(granted, ['leads.view', 'leads.assign'])).toBe(false);
    expect(hasPermission(granted, { anyOf: ['leads.assign', 'customers.update'] })).toBe(true);
    expect(hasPermission(granted, { anyOf: ['leads.assign', 'roles.manage'] })).toBe(false);
  });
});
