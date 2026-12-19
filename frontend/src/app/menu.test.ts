import { describe, expect, it } from 'vitest';
import { Users } from 'lucide-react';
import i18n from '@/i18n';
import { activeMenuKey, menu, visibleMenuGroups, type MenuGroup } from './menu';

const groups: MenuGroup[] = [
  { key: 'a', label: 'a', items: [{ key: 'a1', label: 'a1', to: '/a', icon: Users, perm: 'a.view' }] },
  { key: 'b', label: 'b', items: [{ key: 'b1', label: 'b1', to: '/b', icon: Users, perm: 'b.view' }, { key: 'b2', label: 'b2', to: '/b2', icon: Users, perm: 'b2.view' }] },
];

describe('visibleMenuGroups', () => {
  it('hides groups whose items are all denied (no empty section headers)', () => {
    const r = visibleMenuGroups(groups, (p) => p === 'b.view');
    expect(r.map((g) => g.key)).toEqual(['b']);
    expect(r[0].items.map((i) => i.key)).toEqual(['b1']);
  });
  it('shows nothing without permissions and every permitted item otherwise', () => {
    expect(visibleMenuGroups(groups, () => false)).toEqual([]);
    expect(visibleMenuGroups(groups, () => true).map((g) => g.items.length)).toEqual([1, 2]);
  });
});

describe('menu (spec PHẦN XIV)', () => {
  it('lists the ten groups in the order of the specification', () => {
    expect(menu.map((g) => g.key)).toEqual(['overview', 'discovery', 'marketing', 'sales', 'productsSales', 'projects', 'support', 'automation', 'reports', 'system']);
  });

  it('has unique keys per group, a route, a translated label and a permission for every entry but notifications', () => {
    for (const g of menu) {
      expect(i18n.exists(`nav.groups.${g.label}`)).toBe(true);
      const keys = g.items.map((i) => i.key);
      expect(new Set(keys).size).toBe(keys.length);
      for (const i of g.items) {
        expect(i.to.startsWith('/')).toBe(true);
        expect(i18n.exists(`nav.${i.label}`), i.label).toBe(true);
        if (i.key !== 'notifications') expect(i.perm, i.key).toBeTruthy();
      }
    }
  });

  it('deep-links the filtered views and the seven reports', () => {
    const to = Object.fromEntries(menu.flatMap((g) => g.items.map((i) => [`${g.key}:${i.key}`, i.to])));
    expect(to['discovery:pendingLeads']).toBe('/discovery/results?status=NEW');
    expect(to['sales:consultations']).toBe('/activities?type=CONSULT');
    expect(to['sales:demos']).toBe('/activities?type=DEMO');
    expect(to['sales:pipeline']).toBe('/opportunities?view=kanban');
    expect(to['support:supportHistory']).toBe('/tickets?status=CLOSED');
    expect(to['support:portalUsers']).toBe('/system/users?userType=CUSTOMER');
    expect(menu.find((g) => g.key === 'reports')!.items.filter((i) => i.to.startsWith('/reports?'))).toHaveLength(7);
  });

  it('gates the new entries by permission', () => {
    const keys = (perms: string[]) => visibleMenuGroups(menu, (p) => typeof p === 'string' && perms.includes(p)).flatMap((g) => g.items.map((i) => `${g.key}:${i.key}`));
    const ticketsOnly = keys(['tickets.view']);
    expect(ticketsOnly).toEqual(expect.arrayContaining(['support:tickets', 'support:supportHistory', 'reports:ticketReport']));
    expect(ticketsOnly).not.toContain('support:portalUsers');
    expect(ticketsOnly).not.toContain('reports:receivablesReport');
    expect(keys(['bugs.view'])).toContain('support:bugs');
    expect(keys(['integration.manage'])).toContain('automation:webhookMgmt');
    expect(keys(['contracts.view'])).toEqual(expect.arrayContaining(['productsSales:appendices', 'reports:renewalReport']));
  });
});

describe('activeMenuKey', () => {
  it('highlights exactly one entry, preferring the most specific query match', () => {
    expect(activeMenuKey(menu, '/', '')).toBe('overview:exec');
    expect(activeMenuKey(menu, '/tickets', '')).toBe('support:tickets');
    expect(activeMenuKey(menu, '/tickets', '?status=CLOSED&page=2')).toBe('support:supportHistory');
    expect(activeMenuKey(menu, '/bugs', '')).toBe('support:bugs');
    expect(activeMenuKey(menu, '/bugs/7', '')).toBe('support:bugs');
    expect(activeMenuKey(menu, '/tickets/12', '')).toBe('support:tickets');
    expect(activeMenuKey(menu, '/opportunities', '?view=kanban')).toBe('sales:pipeline');
    expect(activeMenuKey(menu, '/reports', '?tab=tables&report=receivables')).toBe('reports:receivablesReport');
    expect(activeMenuKey(menu, '/reports', '?tab=tables&report=other')).toBe('reports:reports');
    expect(activeMenuKey(menu, '/contracts/appendices', '')).toBe('productsSales:appendices');
    expect(activeMenuKey(menu, '/contracts/5', '')).toBe('productsSales:contracts');
    expect(activeMenuKey(menu, '/ai/settings', '')).toBe('automation:aiSettings');
    expect(activeMenuKey(menu, '/unknown', '')).toBeNull();
  });
});
