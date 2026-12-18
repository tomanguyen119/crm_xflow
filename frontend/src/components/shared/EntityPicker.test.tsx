// @vitest-environment jsdom
import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import '@/i18n';

const get = vi.fn();
vi.mock('@/lib/api', async (orig) => ({ ...(await orig<typeof import('@/lib/api')>()), api: { get: (...a: unknown[]) => get(...a) } }));

const { EntityPicker, pickerLabel } = await import('./EntityPicker');

(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;

interface Item { id: number; code: string; name: string }
const label = (x: Item) => `${x.code} · ${x.name}`;

let root: Root;
let host: HTMLDivElement;
const render = async (el: JSX.Element) => {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  await act(async () => { root.render(<QueryClientProvider client={qc}>{el}</QueryClientProvider>); });
};
const input = () => host.querySelector('input') as HTMLInputElement;
const waitFor = async (check: () => boolean, ms = 1500) => {
  const end = Date.now() + ms;
  while (!check()) {
    if (Date.now() > end) throw new Error('timed out');
    await act(async () => { await new Promise((r) => setTimeout(r, 10)); });
  }
};
const type = async (text: string) => {
  const el = input();
  const setter = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value')!.set!;
  await act(async () => { setter.call(el, text); el.dispatchEvent(new Event('input', { bubbles: true })); });
};
const key = async (k: string) => { await act(async () => { input().dispatchEvent(new KeyboardEvent('keydown', { key: k, bubbles: true })); }); };

beforeEach(() => { get.mockReset(); host = document.createElement('div'); document.body.appendChild(host); root = createRoot(host); });
afterEach(() => { act(() => root.unmount()); host.remove(); });

describe('pickerLabel', () => {
  it('prefers the selected, then the given, then the looked-up label', () => {
    expect(pickerLabel(null, { selected: 'x' })).toBe('');
    expect(pickerLabel(5, { selected: 'A', initial: 'B', fetched: 'C' })).toBe('A');
    expect(pickerLabel(5, { initial: 'B', fetched: 'C' })).toBe('B');
    expect(pickerLabel(5, { fetched: 'C' })).toBe('C');
  });
  it('never shows the bare number while resolving, only when the record cannot be found', () => {
    expect(pickerLabel(5, { loading: true })).toBe('…');
    expect(pickerLabel(5, {})).toBe('#5');
  });
});

describe('EntityPicker', () => {
  it('resolves the label of an existing id through GET {path}/{id}', async () => {
    get.mockImplementation((path: string) => (path === 'contracts/7' ? Promise.resolve({ id: 7, code: 'HD007', name: 'Bảo trì' }) : Promise.resolve([])));
    await render(<EntityPicker<Item> path="contracts" value={7} onChange={() => undefined} getLabel={label} />);
    await waitFor(() => input().value === 'HD007 · Bảo trì');
    expect(get).toHaveBeenCalledWith('contracts/7');
  });

  it('uses a custom lookup and skips it when the label is given', async () => {
    const lookup = vi.fn().mockResolvedValue('PRJ1 · Triển khai');
    await render(<EntityPicker<Item> path="projects" value={3} onChange={() => undefined} getLabel={label} lookup={lookup} />);
    await waitFor(() => input().value === 'PRJ1 · Triển khai');
    expect(lookup).toHaveBeenCalledWith(3);
    expect(get).not.toHaveBeenCalled();

    const lookup2 = vi.fn();
    await render(<EntityPicker<Item> path="projects" value={4} onChange={() => undefined} getLabel={label} lookup={lookup2} initialLabel="PRJ4" />);
    expect(input().value).toBe('PRJ4');
    expect(lookup2).not.toHaveBeenCalled();
  });

  it('debounces the search and selects with the keyboard', async () => {
    const items: Item[] = [{ id: 1, code: 'Q1', name: 'Alpha' }, { id: 2, code: 'Q2', name: 'Beta' }];
    get.mockImplementation((_p: string, q: { search?: string }) => Promise.resolve({ items: q.search ? items.filter((i) => i.name.toLowerCase().includes(q.search!.toLowerCase())) : items, total: 2 }));
    const onChange = vi.fn();
    await render(<EntityPicker<Item> path="quotations" value={null} onChange={onChange} getLabel={label} debounceMs={80} extraQuery={{ customerId: 9 }} />);
    await act(async () => { input().focus(); input().dispatchEvent(new FocusEvent('focusin', { bubbles: true })); });
    await waitFor(() => get.mock.calls.length === 1);
    expect(get.mock.calls[0][1]).toMatchObject({ search: undefined, customerId: 9 });

    await type('b'); await type('be'); await type('bet');
    await act(async () => { await new Promise((r) => setTimeout(r, 30)); });
    expect(get).toHaveBeenCalledTimes(1); // still inside the debounce window
    await waitFor(() => get.mock.calls.length === 2);
    await act(async () => { await new Promise((r) => setTimeout(r, 150)); });
    expect(get).toHaveBeenCalledTimes(2); // intermediate keystrokes never hit the API
    expect(get.mock.calls[1][1]).toMatchObject({ search: 'bet', customerId: 9 });

    await waitFor(() => host.querySelectorAll('[role=option]').length === 1);
    await key('Enter');
    expect(onChange).toHaveBeenCalledWith(2, items[1]);
  });

  it('moves the active option with the arrow keys', async () => {
    const items: Item[] = [{ id: 1, code: 'C1', name: 'A' }, { id: 2, code: 'C2', name: 'B' }, { id: 3, code: 'C3', name: 'C' }];
    get.mockResolvedValue(items);
    const onChange = vi.fn();
    await render(<EntityPicker<Item> path="customers" value={null} onChange={onChange} getLabel={label} debounceMs={10} />);
    await act(async () => { input().focus(); input().dispatchEvent(new FocusEvent('focusin', { bubbles: true })); });
    await waitFor(() => host.querySelectorAll('[role=option]').length === 3);
    await key('ArrowDown'); await key('ArrowDown'); await key('ArrowDown'); await key('ArrowUp');
    expect(input().getAttribute('aria-activedescendant')).toBe(host.querySelectorAll('[role=option]')[1].id);
    await key('Enter');
    expect(onChange).toHaveBeenCalledWith(2, items[1]);
    await key('Escape');
  });
});
