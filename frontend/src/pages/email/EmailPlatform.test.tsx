// @vitest-environment jsdom
import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '@/i18n';
import { ToastProvider } from '@/lib/toast';
import type { SendingDomain } from '@/lib/emailX';

const get = vi.fn();
const post = vi.fn();
const put = vi.fn();
vi.mock('@/lib/api', async (orig) => ({
  ...(await orig<typeof import('@/lib/api')>()),
  api: { get: (...a: unknown[]) => get(...a), post: (...a: unknown[]) => post(...a), put: (...a: unknown[]) => put(...a), del: vi.fn() },
}));
vi.mock('@/lib/auth', () => ({
  useAuth: () => ({ user: { id: 1, fullName: 'Quản trị' }, can: () => true }),
  useCan: () => () => true,
}));
const { default: EmailPlatformPage } = await import('./EmailPlatformPage');
const { default: EmailDesignerPage } = await import('./EmailDesignerPage');

(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;

let root: Root;
let host: HTMLDivElement;
const render = async (el: JSX.Element, url = '/', path = '/') => {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  await act(async () => {
    root.render(
      <QueryClientProvider client={qc}><ToastProvider>
        <MemoryRouter initialEntries={[url]} future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>
          <Routes><Route path={path} element={el} /><Route path="/email/templates/:id" element={el} /></Routes>
        </MemoryRouter>
      </ToastProvider></QueryClientProvider>,
    );
  });
};
const body = () => document.body;
const tick = async () => { await act(async () => { await new Promise((r) => setTimeout(r, 10)); }); };
const waitFor = async (check: () => boolean, ms = 3000) => {
  const end = Date.now() + ms;
  while (!check()) { if (Date.now() > end) throw new Error(`timed out; html: ${body().innerHTML.slice(0, 2000)}`); await tick(); }
};
const button = (text: string) => [...body().querySelectorAll('button')].find((b) => b.textContent?.trim() === text) as HTMLButtonElement | undefined;
const click = async (el: Element | undefined | null) => { if (!el) throw new Error('missing element'); await act(async () => { (el as HTMLElement).click(); }); };
const setValue = async (el: HTMLInputElement | HTMLTextAreaElement, value: string) => {
  const proto = el instanceof HTMLTextAreaElement ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
  await act(async () => { Object.getOwnPropertyDescriptor(proto, 'value')!.set!.call(el, value); el.dispatchEvent(new Event('input', { bubbles: true })); });
};
const choose = async (el: HTMLSelectElement, value: string) => {
  await act(async () => { el.value = value; el.dispatchEvent(new Event('change', { bubbles: true })); });
};
const dialog = () => body().querySelector('[role="dialog"]') as HTMLElement | null;

const domain = (o: Partial<SendingDomain> = {}): SendingDomain => ({
  id: 7, domain: 'mail.xflow.vn', provider: 'SENDGRID', fromEmail: 'sales@mail.xflow.vn', fromName: 'xFlow', replyTo: null, isDefault: true,
  spfInclude: null, dkimSelector: null, status: 'PENDING', providerDomainId: '123', providerSyncedAt: '2026-12-01T02:00:00Z', lastCheckedAt: null,
  verifiedAt: null, lastError: null, createdAt: '2026-12-01T01:00:00Z', providerConfigured: true,
  records: [
    { id: 1, purpose: 'DKIM', recordType: 'CNAME', host: 's1._domainkey.mail.xflow.vn', value: 's1.domainkey.u1.wl.sendgrid.net', matchMode: 'EXACT', isRequired: true, source: 'PROVIDER', status: 'MISSING', foundValue: null, checkedAt: null },
    { id: 2, purpose: 'DMARC', recordType: 'TXT', host: '_dmarc.mail.xflow.vn', value: 'v=DMARC1; p=none', matchMode: 'PREFIX', isRequired: true, source: 'SYSTEM', status: 'VERIFIED', foundValue: 'v=DMARC1; p=none', checkedAt: null },
  ],
  ...o,
});

beforeEach(async () => {
  await i18n.changeLanguage('vi');
  host = document.createElement('div');
  document.body.appendChild(host);
  root = createRoot(host);
  get.mockReset(); post.mockReset(); put.mockReset();
});
afterEach(() => {
  act(() => root.unmount());
  host.remove();
  document.body.innerHTML = '';
});

describe('EmailPlatformPage', () => {
  it('shows the DNS records of a sending domain and runs the DNS check', async () => {
    get.mockImplementation((path: string) => (path === 'email/domains' ? Promise.resolve([domain()]) : Promise.resolve([])));
    post.mockResolvedValue(domain({ status: 'VERIFIED' }));
    await render(<EmailPlatformPage />, '/email', '/email');
    await waitFor(() => body().textContent!.includes('s1._domainkey.mail.xflow.vn'));
    expect(body().textContent).toContain('s1.domainkey.u1.wl.sendgrid.net');
    expect(body().textContent).toContain(i18n.t('emailX.status.MISSING'));
    expect(body().textContent).toContain(i18n.t('emailX.domains.marketingRule'));
    await click(button(i18n.t('emailX.domains.check')));
    await waitFor(() => post.mock.calls.length > 0);
    expect(post.mock.calls[0][0]).toBe('email/domains/7/check');
  });

  it('validates a new domain before calling the API', async () => {
    get.mockResolvedValue([]);
    post.mockResolvedValue(domain({ id: 9, domain: 'news.xflow.vn' }));
    await render(<EmailPlatformPage />, '/email', '/email');
    await waitFor(() => body().textContent!.includes(i18n.t('emailX.domains.empty')));
    await click(button(i18n.t('emailX.domains.add')));
    const inputs = () => [...dialog()!.querySelectorAll('input')] as HTMLInputElement[];
    await setValue(inputs()[0], 'news.xflow.vn');
    await setValue(inputs()[1], 'sales@other.vn');
    await click([...dialog()!.querySelectorAll('button')].find((b) => b.textContent === i18n.t('common.save')));
    expect(dialog()!.textContent).toContain(i18n.t('emailX.domains.fromMustMatch'));
    expect(post).not.toHaveBeenCalled();
    await setValue(inputs()[1], 'sales@news.xflow.vn');
    await click([...dialog()!.querySelectorAll('button')].find((b) => b.textContent === i18n.t('common.save')));
    await waitFor(() => post.mock.calls.length > 0);
    expect(post.mock.calls[0][0]).toBe('email/domains');
    expect(post.mock.calls[0][1]).toMatchObject({ domain: 'news.xflow.vn', provider: 'SMTP', fromEmail: 'sales@news.xflow.vn' });
  });

  it('requires a reason to remove a suppressed address', async () => {
    get.mockImplementation((path: string) => {
      if (path === 'email/suppressions') return Promise.resolve({ items: [{ id: 3, email: 'bounce@x.vn', reason: 'HARD_BOUNCE', detail: '550 no such user', source: 'SENDGRID', createdAt: '2026-12-01T00:00:00Z' }], total: 1, page: 1, pageSize: 20 });
      if (path === 'email/bounce-policy') return Promise.resolve({ softBounceLimit: 3 });
      return Promise.resolve([]);
    });
    post.mockResolvedValue(undefined);
    await render(<EmailPlatformPage />, '/email?tab=suppressions', '/email');
    await waitFor(() => body().textContent!.includes('bounce@x.vn'));
    expect(body().textContent).toContain(i18n.t('emailX.reason.HARD_BOUNCE'));
    await click(button(i18n.t('emailX.suppressions.remove')));
    const confirm = () => [...dialog()!.querySelectorAll('button')].find((b) => b.textContent === i18n.t('common.confirm'));
    await click(confirm());
    expect(post).not.toHaveBeenCalled();
    await setValue(dialog()!.querySelector('textarea')!, 'Khách xác nhận hộp thư hoạt động lại');
    await click(confirm());
    await waitFor(() => post.mock.calls.length > 0);
    expect(post.mock.calls[0]).toEqual(['email/suppressions/3/remove', { reason: 'Khách xác nhận hộp thư hoạt động lại' }]);
  });
});

describe('EmailDesignerPage', () => {
  const fields = [{ key: 'fullName', group: 'contact', labelVi: 'Họ tên người nhận', labelEn: 'Recipient full name' }];

  it('says clearly when AI is not configured and saves the block design', async () => {
    get.mockImplementation((path: string) => {
      if (path === 'email/merge-fields') return Promise.resolve(fields);
      if (path === 'email/ai/status') return Promise.resolve({ configured: false, blockedReason: null });
      return Promise.resolve(null);
    });
    post.mockImplementation((path: string) => (path === 'email/designer/render'
      ? Promise.resolve({ html: '<html><body>preview</body></html>', text: 'preview' })
      : Promise.resolve({ id: 42, code: 'WELCOME', channel: 'EMAIL' })));
    await render(<EmailDesignerPage />, '/email/templates/new', '/email/templates/:id');
    await waitFor(() => body().textContent!.includes(i18n.t('emailX.ai.notConfigured')));
    expect(button(i18n.t('emailX.ai.rewrite'))).toBeUndefined();
    // footer is mandatory: no delete button on it
    const footer = body().querySelector('[data-block="footer"]')!;
    expect(footer.querySelector(`[aria-label="${i18n.t('common.delete')}"]`)).toBeNull();

    // insert a merge field into the text block, then fill code/name/subject and save
    const textBlock = body().querySelector('[data-block="text"]')!;
    await setValue(textBlock.querySelector('textarea')!, 'Xin chào ');
    await choose(textBlock.querySelector('select[aria-label]') as HTMLSelectElement, 'fullName');
    expect((textBlock.querySelector('textarea') as HTMLTextAreaElement).value).toBe('Xin chào {{fullName}}');
    await click(button(i18n.t('common.save')));
    expect(body().textContent).toContain(i18n.t('validation.required'));
    expect(post.mock.calls.some((c) => c[0] === 'message-templates')).toBe(false);
    const inputs = [...body().querySelectorAll('input')] as HTMLInputElement[];
    await setValue(inputs[0], 'welcome');
    await setValue(inputs[1], 'Chào mừng');
    const subject = [...body().querySelectorAll('label')].find((l) => l.textContent?.startsWith(i18n.t('automation.subject')))!;
    await setValue(subject.parentElement!.querySelector('input')!, 'Chào {{fullName}}');
    await click(button(i18n.t('common.save')));
    await waitFor(() => post.mock.calls.some((c) => c[0] === 'message-templates'));
    const saved = post.mock.calls.find((c) => c[0] === 'message-templates')![1];
    expect(saved).toMatchObject({ code: 'WELCOME', channel: 'EMAIL', subject: 'Chào {{fullName}}' });
    expect(saved.design.blocks.map((b: { type: string }) => b.type)).toEqual(['text', 'footer']);
    expect(saved.design.blocks[0].text).toBe('Xin chào {{fullName}}');
  });

  it('applies an AI rewrite to the text blocks', async () => {
    get.mockImplementation((path: string) => {
      if (path === 'email/merge-fields') return Promise.resolve(fields);
      if (path === 'email/ai/status') return Promise.resolve({ configured: true });
      if (path === 'message-templates/5') return Promise.resolve({
        id: 5, code: 'DEMO', channel: 'EMAIL', purpose: 'MARKETING', language: 'vi', name: 'Demo', subject: 'Mời demo', body: '<html></html>', isActive: true,
        designJson: JSON.stringify({ version: 1, settings: {}, blocks: [{ type: 'text', text: 'Kính gửi {{fullName}}, mời anh/chị tham gia demo.' }, { type: 'footer', text: 'xFlow' }] }),
      });
      return Promise.resolve(null);
    });
    post.mockImplementation((path: string) => {
      if (path === 'email/designer/render') return Promise.resolve({ html: '<p>x</p>', text: 'x' });
      if (path === 'email/ai/compose') return Promise.resolve({ subject: 'Dear {{fullName}}: demo invitation', texts: ['Dear {{fullName}}, join our demo.'], language: 'en', model: 'm' });
      return Promise.resolve(null);
    });
    await render(<EmailDesignerPage />, '/email/templates/5', '/email/templates/:id');
    await waitFor(() => !!button(i18n.t('emailX.ai.translate', { to: 'EN' })));
    await click(button(i18n.t('emailX.ai.translate', { to: 'EN' })));
    await waitFor(() => !!button(i18n.t('emailX.ai.apply')));
    const call = post.mock.calls.find((c) => c[0] === 'email/ai/compose')!;
    expect(call[1]).toMatchObject({ action: 'TRANSLATE', language: 'vi', texts: ['Kính gửi {{fullName}}, mời anh/chị tham gia demo.'], templateId: 5 });
    await click(button(i18n.t('emailX.ai.apply')));
    const textBlock = body().querySelector('[data-block="text"]')!;
    expect((textBlock.querySelector('textarea') as HTMLTextAreaElement).value).toBe('Dear {{fullName}}, join our demo.');
    expect(body().textContent).toContain(i18n.t('emailX.designer.unsaved'));
  });
});
