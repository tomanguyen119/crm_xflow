// @vitest-environment jsdom
import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import '@/i18n';
import { ToastProvider } from '@/lib/toast';

const get = vi.fn();
const post = vi.fn();
vi.mock('@/lib/api', async (orig) => ({
  ...(await orig<typeof import('@/lib/api')>()),
  api: { get: (...a: unknown[]) => get(...a), post: (...a: unknown[]) => post(...a), put: vi.fn(), del: vi.fn() },
}));
let perms = new Set<string>(['automation.view', 'messaging.manage']);
vi.mock('@/lib/auth', () => ({
  useAuth: () => ({ user: { id: 1, fullName: 'Admin' }, can: (p: string) => perms.has(p) }),
  useCan: () => (p: string) => perms.has(p),
}));
const { TemplatesPage } = await import('./MessagingPages');

(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;

const template = {
  id: 5, code: 'CONTRACT_SIGNED', channel: 'SMS', purpose: 'TRANSACTIONAL', language: 'vi', name: 'Hợp đồng đã ký', subject: null,
  body: 'Chào {{fullName}}, hợp đồng {{contractCode}} đã được ký.', providerTemplateId: null, productLine: null, isActive: true, rowVersion: 'AA', designJson: null,
};
const catalogue = [
  { key: 'fullName', group: 'contact', labelVi: 'Họ tên', labelEn: 'Full name' },
  { key: 'companyName', group: 'contact', labelVi: 'Công ty', labelEn: 'Company' },
];

let root: Root;
let host: HTMLDivElement;
const body = () => document.body;
const tick = async () => { await act(async () => { await new Promise((r) => setTimeout(r, 10)); }); };
const waitFor = async (check: () => boolean, ms = 2000) => {
  const end = Date.now() + ms;
  while (!check()) { if (Date.now() > end) throw new Error(`timed out; html: ${body().innerHTML.slice(0, 1500)}`); await tick(); }
};
const contextBox = () => [...body().querySelectorAll('[role="dialog"] textarea')].find((x) => (x as HTMLTextAreaElement).value.trim().startsWith('{')) as HTMLTextAreaElement | undefined;

beforeEach(() => {
  host = document.createElement('div');
  document.body.appendChild(host);
  root = createRoot(host);
  perms = new Set(['automation.view', 'messaging.manage']);
  get.mockReset(); post.mockReset();
  get.mockImplementation((path: string) => {
    if (path === 'message-templates') return Promise.resolve({ items: [template], total: 1, page: 1, pageSize: 20 });
    if (path === 'email/merge-fields') return Promise.resolve(catalogue);
    return Promise.reject(new Error(`unexpected GET ${path}`));
  });
  post.mockResolvedValue({ body: 'Chào [Họ tên], hợp đồng [contractCode] đã được ký.' });
});
afterEach(() => { act(() => root.unmount()); host.remove(); });

describe('message template preview context', () => {
  it('is built from the merge fields the template uses, labelled from the catalogue - no fictitious person', async () => {
    const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    await act(async () => {
      root.render(<QueryClientProvider client={qc}><ToastProvider><MemoryRouter future={{ v7_startTransition: true, v7_relativeSplatPath: true }}><TemplatesPage /></MemoryRouter></ToastProvider></QueryClientProvider>);
    });
    await waitFor(() => body().innerHTML.includes('CONTRACT_SIGNED'));
    await act(async () => { (body().querySelector('tbody tr') as HTMLElement).click(); });
    await waitFor(() => !!contextBox() && contextBox()!.value.includes('[Họ tên]'));
    const ctx = JSON.parse(contextBox()!.value);
    expect(ctx).toEqual({ fullName: '[Họ tên]', contractCode: '[contractCode]' });
    expect(body().innerHTML).not.toContain('Nguyễn Văn A');

    const previewBtn = [...body().querySelectorAll('[role="dialog"] button')].find((b) => b.textContent?.trim() === 'Xem trước') as HTMLButtonElement;
    await act(async () => { previewBtn.click(); });
    await waitFor(() => post.mock.calls.length > 0);
    expect(post.mock.calls[0]).toEqual(['message-templates/5/preview', { context: { fullName: '[Họ tên]', contractCode: '[contractCode]' } }]);
  });

  it('does not request the catalogue without messaging.manage and falls back to the field names', async () => {
    perms = new Set(['automation.view']);
    const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    await act(async () => {
      root.render(<QueryClientProvider client={qc}><ToastProvider><MemoryRouter future={{ v7_startTransition: true, v7_relativeSplatPath: true }}><TemplatesPage /></MemoryRouter></ToastProvider></QueryClientProvider>);
    });
    await waitFor(() => body().innerHTML.includes('CONTRACT_SIGNED'));
    await act(async () => { (body().querySelector('tbody tr') as HTMLElement).click(); });
    await waitFor(() => !!contextBox());
    expect(JSON.parse(contextBox()!.value)).toEqual({ fullName: '[fullName]', contractCode: '[contractCode]' });
    expect(get.mock.calls.map((c) => c[0])).not.toContain('email/merge-fields');
  });
});
