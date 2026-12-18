import { describe, expect, it } from 'vitest';
import { Users } from 'lucide-react';
import { visibleMenuGroups, type MenuGroup } from './menu';

const groups: MenuGroup[] = [
  { key: 'a', label: 'a', items: [{ key: 'a1', label: 'a1', to: '/a', icon: Users, perm: 'a.view' }] },
  { key: 'b', label: 'b', items: [{ key: 'b1', label: 'b1', to: '/b', icon: Users, perm: 'b.view' }, { key: 'b2', label: 'b2', icon: Users, comingSoon: true }] },
  { key: 'c', label: 'c', items: [{ key: 'c1', label: 'c1', icon: Users, comingSoon: true }] },
];

describe('visibleMenuGroups', () => {
  it('hides groups whose items are all denied (no empty section headers)', () => {
    const r = visibleMenuGroups(groups, (p) => p === 'b.view');
    expect(r.map((g) => g.key)).toEqual(['b', 'c']);
  });
  it('still shows groups made only of coming-soon placeholders', () => {
    const r = visibleMenuGroups(groups, () => false);
    expect(r.map((g) => g.key)).toEqual(['b', 'c']);
    expect(r[0].items.map((i) => i.key)).toEqual(['b2']);
  });
  it('keeps every permitted item', () => {
    const r = visibleMenuGroups(groups, () => true);
    expect(r.map((g) => g.items.length)).toEqual([1, 2, 1]);
  });
});
