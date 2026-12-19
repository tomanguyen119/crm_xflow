// @vitest-environment jsdom
import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import '@/i18n';
import { ToastProvider } from '@/lib/toast';
import type { KnowledgeSource } from './KnowledgeSourcesCard';

const get = vi.fn();
const post = vi.fn();
const put = vi.fn();
const del = vi.fn();
vi.mock('@/lib/api', async (orig) => ({
  ...(await orig<typeof import('@/lib/api')>()),
  api: { get: (...a: unknown[]) => get(...a), post: (...a: unknown[]) => post(...a), put: (...a: unknown[]) => put(...a), del: (...a: unknown[]) => del(...a) },
}));
const { KnowledgeSourcesCard, toInput, validateSource } = await import('./KnowledgeSourcesCard');

(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;

const src = (o: Partial<KnowledgeSource> = {}): KnowledgeSource => ({
  id: 1, sourceType: 'KB_ARTICLES', name: 'Kho tri thức - bài đã xuất bản', description: null, productLine: null, kbTag: null, publishedOnly: true, docType: null,
  url: null, keywords: null, agentTypes: null, agentTypeList: [], isEnabled: true, createdAt: '2026-12-01T00:00:00Z', updatedAt: null, rowVersion: 'AAA=', ...o,
});

let root: Root;
let host: HTMLDivElement;
const body = () => document.body;
const tick = async () => { await act(async () => { await new Promise((r) => setTimeout(r, 10)); }); };
const waitFor = async (check: () => boolean, ms = 2000) => {
  const end = Date.now() + ms;
  while (!check()) { if (Date.now() > end) throw new Error(`timed out; html: ${body().innerHTML.slice(0, 1200)}`); await tick(); }
};
const click = async (el: Element | null | undefined) => { if (!el) throw new Error('missing element'); await act(async () => { (el as HTMLElement).click(); }); };
const setValue = async (el: HTMLInputElement | HTMLSelectElement, value: string) => {
  const proto = el instanceof HTMLSelectElement ? HTMLSelectElement.prototype : HTMLInputElement.prototype;
  await act(async () => {
    Object.getOwnPropertyDescriptor(proto, 'value')!.set!.call(el, value);
    el.dispatchEvent(new Event(el instanceof HTMLSelectElement ? 'change' : 'input', { bubbles: true }));
  });
};
const q = <T extends Element>(sel: string) => body().querySelector(sel) as T;

beforeEach(async () => {
  host = document.createElement('div');
  document.body.appendChild(host);
  root = createRoot(host);
  get.mockReset(); post.mockReset(); put.mockReset(); del.mockReset();
  get.mockImplementation((path: string) => {
    if (path === 'ai/knowledge-sources') return Promise.resolve([src(), src({ id: 2, sourceType: 'PROJECT_DOCUMENTS', name: 'Hướng dẫn sử dụng của dự án', docType: 'USER_GUIDE', isEnabled: false, rowVersion: 'BBB=' })]);
    if (path === 'ai/knowledge-sources/search') return Promise.resolve({ sourceCount: 1, articles: [{ id: 9, title: 'Cấu hình ca đêm' }], documents: [], links: [] });
    return Promise.reject(new Error(`unexpected GET ${path}`));
  });
  put.mockResolvedValue({});
  post.mockResolvedValue({});
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  await act(async () => { root.render(<QueryClientProvider client={qc}><ToastProvider><KnowledgeSourcesCard /></ToastProvider></QueryClientProvider>); });
  await waitFor(() => body().innerHTML.includes('Hướng dẫn sử dụng của dự án'));
});
afterEach(() => { act(() => root.unmount()); host.remove(); });

describe('KnowledgeSourcesCard', () => {
  it('lists the registry with type and scope, and toggles a source with its row version', async () => {
    const table = q<HTMLElement>('[data-testid="knowledge-sources"]');
    expect(table.textContent).toContain('Bài viết kho tri thức');
    expect(table.textContent).toContain('Hướng dẫn sử dụng · Mọi dòng sản phẩm');
    const switches = table.querySelectorAll('[role="switch"], button[aria-checked]');
    await click(switches[1]);
    await waitFor(() => put.mock.calls.length > 0);
    expect(put.mock.calls[0][0]).toBe('ai/knowledge-sources/2');
    expect(put.mock.calls[0][1]).toMatchObject({ sourceType: 'PROJECT_DOCUMENTS', docType: 'USER_GUIDE', isEnabled: true, rowVersion: 'BBB=' });
  });

  it('validates a URL source before posting it', async () => {
    await click(q('[data-testid="ks-add"]'));
    await setValue(q<HTMLSelectElement>('[data-testid="ks-type"]'), 'URL');
    await setValue(q<HTMLInputElement>('[data-testid="ks-name"]'), 'Trợ giúp HrOnline');
    await setValue(q<HTMLInputElement>('[data-testid="ks-url"]'), 'ftp://help');
    await click(q('[data-testid="ks-save"]'));
    expect(post).not.toHaveBeenCalled();
    expect(q<HTMLElement>('[data-testid="ks-dialog"]').textContent).toContain('URL công khai');
    await setValue(q<HTMLInputElement>('[data-testid="ks-url"]'), 'https://help.hronline.vn/cham-cong');
    await setValue(q<HTMLInputElement>('[data-testid="ks-keywords"]'), 'chấm công, ca làm việc');
    await click(q('[data-testid="ks-save"]'));
    await waitFor(() => post.mock.calls.length > 0);
    expect(post.mock.calls[0]).toEqual(['ai/knowledge-sources', expect.objectContaining({ sourceType: 'URL', url: 'https://help.hronline.vn/cham-cong', productLine: null, kbTag: null, docType: null })]);
  });

  it('runs a test search as an agent', async () => {
    await setValue(q<HTMLInputElement>('[data-testid="ks-query"]'), 'ca đêm');
    await act(async () => { q<HTMLFormElement>('[data-testid="ks-query"]').form!.requestSubmit(); });
    await waitFor(() => !!q('[data-testid="ks-result"]'));
    expect(get).toHaveBeenCalledWith('ai/knowledge-sources/search', { query: 'ca đêm', agentType: 'SUPPORT' });
    expect(q<HTMLElement>('[data-testid="ks-result"]').textContent).toContain('Cấu hình ca đêm');
  });
});

describe('knowledge source helpers', () => {
  it('mirror the server rules', () => {
    const base = { sourceType: 'URL' as const, name: 'x', description: '', productLine: 'HRONLINE', kbTag: 'a', publishedOnly: true, docType: 'USER_GUIDE', url: 'http://localhost', keywords: '', agentTypes: [], isEnabled: true };
    expect(Object.keys(validateSource(base)).sort()).toEqual(['keywords', 'url']);
    expect(toInput({ ...base, url: ' https://a.vn ', keywords: 'k' })).toMatchObject({ url: 'https://a.vn', productLine: null, kbTag: null, docType: null, publishedOnly: false });
  });
});
