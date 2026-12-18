// @vitest-environment jsdom
import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '@/i18n';
import { ToastProvider } from '@/lib/toast';
import type { ApiKey, License, Trial, WebhookSubscription } from '@/lib/integrationX';

const get = vi.fn();
const post = vi.fn();
const put = vi.fn();
vi.mock('@/lib/api', async (orig) => ({
  ...(await orig<typeof import('@/lib/api')>()),
  api: { get: (...a: unknown[]) => get(...a), post: (...a: unknown[]) => post(...a), put: (...a: unknown[]) => put(...a), del: vi.fn() },
}));
let perms = new Set<string>();
vi.mock('@/lib/auth', () => ({
  useAuth: () => ({ user: { id: 7, fullName: 'Admin' }, can: (p: string) => perms.has(p) }),
  useCan: () => (p: string) => perms.has(p),
}));
const { RegisterAppDialog } = await import('./RegisterAppDialog');
const { ApiKeysPanel } = await import('./ApiKeysPanel');
const { SubscriptionsPanel } = await import('./SubscriptionsPanel');
const { TrialsPanel } = await import('./TrialsPanel');
const { LicensesPanel } = await import('./LicensesPanel');
const { default: ApiDocsPage } = await import('@/pages/integration/ApiDocsPage');

(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;

const paged = <T,>(items: T[]) => ({ items, total: items.length, page: 1, pageSize: 50 });
const trial = (o: Partial<Trial> = {}): Trial => ({
  id: 4, code: 'TR000004', applicationId: 2, applicationCode: 'hronline', leadId: 9, leadCode: 'LD9', customerId: 3, productId: 5, productName: 'HROnline Cloud',
  productLine: 'HRONLINE', durationDays: 14, status: 'REQUESTED', createdAt: '2026-12-01T00:00:00Z', ...o,
});
const license = (o: Partial<License> = {}): License => ({
  id: 8, code: 'LC000008', contractId: 3, contractCode: 'HD-3', customerId: 3, customerName: 'ACME', productId: 5, productCode: 'HRO', productName: 'HROnline Cloud',
  keyLast4: 'AB12', maskedKey: 'XFL-•••••-•••••-•••••-•AB12', status: 'ACTIVE', activatedDomain: 'hr.acme.vn', instanceId: 'inst-1', activatedAt: '2026-12-02T00:00:00Z',
  createdAt: '2026-12-01T00:00:00Z', ...o,
});

let root: Root;
let host: HTMLDivElement;
const render = async (el: JSX.Element) => {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  await act(async () => {
    root.render(
      <QueryClientProvider client={qc}><ToastProvider>
        <MemoryRouter initialEntries={['/x']} future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>
          <Routes><Route path="/x" element={el} /><Route path="/integration/applications/:id" element={<div data-testid="app-page" />} /></Routes>
        </MemoryRouter>
      </ToastProvider></QueryClientProvider>,
    );
  });
};
const body = () => document.body;
const tick = async () => { await act(async () => { await new Promise((r) => setTimeout(r, 10)); }); };
const waitFor = async (check: () => boolean, ms = 2000) => {
  const end = Date.now() + ms;
  while (!check()) { if (Date.now() > end) throw new Error(`timed out; html: ${body().innerHTML.slice(0, 2000)}`); await tick(); }
};
const button = (text: string) => [...body().querySelectorAll('button')].filter((b) => b.textContent?.trim() === text).pop() as HTMLButtonElement | undefined;
const byLabel = <T extends Element>(label: string) => [...body().querySelectorAll(`[aria-label="${label}"]`)].pop() as T;
const click = async (el: Element | undefined | null) => { if (!el) throw new Error('missing element'); await act(async () => { (el as HTMLElement).click(); }); };
const setValue = async (el: HTMLInputElement | HTMLTextAreaElement | HTMLSelectElement, value: string) => {
  const proto = el instanceof HTMLTextAreaElement ? HTMLTextAreaElement.prototype : el instanceof HTMLSelectElement ? HTMLSelectElement.prototype : HTMLInputElement.prototype;
  await act(async () => {
    Object.getOwnPropertyDescriptor(proto, 'value')!.set!.call(el, value);
    el.dispatchEvent(new Event(el instanceof HTMLSelectElement ? 'change' : 'input', { bubbles: true }));
  });
};
const ack = async () => {
  const box = [...body().querySelectorAll('input[type="checkbox"]')].pop() as HTMLInputElement;
  await click(box);
};

beforeEach(async () => {
  await i18n.changeLanguage('vi');
  perms = new Set(['integration.manage', 'trials.manage', 'licenses.manage', 'contracts.view']);
  host = document.createElement('div');
  document.body.appendChild(host);
  root = createRoot(host);
  get.mockReset(); post.mockReset(); put.mockReset();
});
afterEach(() => { act(() => root.unmount()); host.remove(); document.body.innerHTML = ''; });

describe('RegisterAppDialog', () => {
  it('validates, registers with scopes and shows the credentials once', async () => {
    post.mockResolvedValue({ application: { id: 12, name: 'HROnline' }, credentials: { apiKey: 'xfk_abc.secret', hmacSecret: 'hmac-1', apiKeyPrefix: 'xfk_abc', keyRotatedAt: '2026-12-18T00:00:00Z' } });
    await render(<RegisterAppDialog open onClose={() => undefined} />);
    await click(button('Đăng ký & tạo key'));
    expect(body().textContent).toContain('Trường này là bắt buộc');
    expect(post).not.toHaveBeenCalled();
    await setValue(byLabel<HTMLInputElement>('Mã ứng dụng'), 'hronline-web');
    await setValue(byLabel<HTMLInputElement>('Tên'), 'HROnline');
    await click(byLabel('trial.write'));
    await click(button('Đăng ký & tạo key'));
    await waitFor(() => post.mock.calls.length === 1);
    expect(post.mock.calls[0][0]).toBe('integration/applications');
    expect(post.mock.calls[0][1]).toMatchObject({ code: 'hronline-web', name: 'HROnline', scopes: ['lead.write', 'trial.write'], requireSignature: true });
    await waitFor(() => body().textContent!.includes('xfk_abc.secret'));
    expect(body().textContent).toContain('hmac-1');
  });
});

describe('ApiKeysPanel', () => {
  it('rotates with an overlap window and revokes a key', async () => {
    const keys: ApiKey[] = [
      { id: 1, keyPrefix: 'xfk_old', status: 'ACTIVE', createdAt: '2026-11-01T00:00:00Z', lastUsedAt: '2026-12-17T03:00:00Z', lastUsedIp: '203.0.113.5' },
      { id: 2, keyPrefix: 'xfk_gone', status: 'REVOKED', createdAt: '2026-10-01T00:00:00Z', revokedAt: '2026-11-01T00:00:00Z' },
    ];
    get.mockResolvedValue(keys);
    post.mockImplementation((path: string) => Promise.resolve(path.includes('rotate-key')
      ? { apiKey: 'xfk_new.s', hmacSecret: 'h2', apiKeyPrefix: 'xfk_new', keyRotatedAt: '2026-12-18T00:00:00Z' } : undefined));
    await render(<ApiKeysPanel applicationId={3} />);
    await waitFor(() => body().textContent!.includes('xfk_old'));
    expect(body().textContent).toContain('203.0.113.5');
    expect(body().textContent).toContain('Đã thu hồi');
    await click(button('Tạo lại API key'));
    await setValue(byLabel<HTMLInputElement>('Giữ key cũ thêm (giờ)'), '200');
    await click(button('Tôi đã hiểu, tạo key mới'));
    expect(post).not.toHaveBeenCalled();
    await setValue(byLabel<HTMLInputElement>('Giữ key cũ thêm (giờ)'), '48');
    expect(body().textContent).toContain('48 giờ');
    await click(button('Tôi đã hiểu, tạo key mới'));
    await waitFor(() => post.mock.calls.length === 1);
    expect(post.mock.calls[0][0]).toBe('integration/applications/3/rotate-key?overlapHours=48');
    await waitFor(() => body().textContent!.includes('xfk_new.s'));
    await ack();
    await click(button('Đóng'));
    await click(button('Thu hồi key'));
    await click(button('Xác nhận'));
    await waitFor(() => post.mock.calls.length === 2);
    expect(post.mock.calls[1]).toEqual(['integration/applications/3/keys/1/revoke', { reason: null }]);
  });
});

describe('SubscriptionsPanel', () => {
  it('creates a subscription (secret shown once) and sends a test ping', async () => {
    const sub: WebhookSubscription = {
      id: 6, applicationId: 3, name: 'Main', url: 'https://hr.example.vn/hook', eventTypes: ['trial.status_changed'], isActive: true, pendingCount: 1, failedCount: 2,
      createdAt: '2026-12-01T00:00:00Z', rowVersion: 'AAA=',
    };
    get.mockResolvedValue([sub]);
    post.mockImplementation((path: string) => Promise.resolve(path.endsWith('/test') ? { id: 99, status: 'SENT' } : { subscription: sub, secret: 'xws_secret' }));
    await render(<SubscriptionsPanel applicationId={3} />);
    await waitFor(() => body().textContent!.includes('Trạng thái dùng thử thay đổi'));
    expect(body().textContent).toContain('2 lỗi');
    await click(button('Gửi thử'));
    await waitFor(() => post.mock.calls.length === 1);
    expect(post.mock.calls[0][0]).toBe('integration/applications/3/subscriptions/6/test');
    await click(button('Thêm webhook'));
    await setValue(byLabel<HTMLInputElement>('Tên'), 'Ops');
    await setValue(byLabel<HTMLInputElement>('URL nhận (HTTPS)'), 'http://insecure');
    await click(button('Lưu'));
    expect(body().textContent).toContain('URL phải dùng https');
    expect(post.mock.calls.length).toBe(1);
    await setValue(byLabel<HTMLInputElement>('URL nhận (HTTPS)'), 'https://hr.example.vn/ops');
    await click(byLabel('project.status_changed'));
    await click(button('Lưu'));
    await waitFor(() => post.mock.calls.length === 2);
    expect(post.mock.calls[1]).toEqual(['integration/applications/3/subscriptions', { name: 'Ops', url: 'https://hr.example.vn/ops', eventTypes: ['project.status_changed'], isActive: true }]);
    await waitFor(() => body().textContent!.includes('xws_secret'));
  });
});

describe('TrialsPanel', () => {
  it('lists trials, hides actions without permission and cancels with a reason', async () => {
    get.mockResolvedValue(paged([trial(), trial({ id: 5, code: 'TR000005', status: 'CONVERTED', convertedContractId: 3, convertedContractCode: 'HD-3' })]));
    post.mockResolvedValue(trial({ status: 'CANCELLED' }));
    await render(<TrialsPanel customerId={3} />);
    await waitFor(() => body().textContent!.includes('TR000004'));
    expect(get.mock.calls[0][0]).toBe('trials');
    expect(get.mock.calls[0][1]).toMatchObject({ customerId: 3 });
    expect(body().textContent).toContain('Từ website hronline');
    expect(body().textContent).toContain('HD-3');
    await click(button('Hủy dùng thử'));
    await click(button('Xác nhận'));
    expect(post).not.toHaveBeenCalled();
    await setValue([...body().querySelectorAll('textarea')].pop()!, 'Khách đổi kế hoạch');
    await click(button('Xác nhận'));
    await waitFor(() => post.mock.calls.length === 1);
    expect(post.mock.calls[0]).toEqual(['trials/4/cancel', { reason: 'Khách đổi kế hoạch' }]);
  });

  it('read-only users see no actions', async () => {
    perms = new Set(['customers.view']);
    get.mockResolvedValue(paged([trial()]));
    await render(<TrialsPanel leadId={9} />);
    await waitFor(() => body().textContent!.includes('TR000004'));
    expect(button('Kích hoạt')).toBeUndefined();
    expect(button('Tạo dùng thử')).toBeUndefined();
  });
});

describe('LicensesPanel', () => {
  const items = [
    { id: 31, lineNumber: 1, productId: 5, itemType: 'LICENSE', description: 'HROnline 100 users', quantity: 1, unit: 'gói', unitPrice: 1, discountPercent: 0, vatPercent: 10 },
    { id: 32, lineNumber: 2, productId: null, itemType: 'SERVICE', description: 'Triển khai', quantity: 1, unit: 'gói', unitPrice: 1, discountPercent: 0, vatPercent: 10 },
  ];

  it('issues only for signed contracts and reveals the key once', async () => {
    get.mockImplementation((path: string) => Promise.resolve(path === 'licenses' ? [license()] : paged([])));
    post.mockImplementation((path: string) => Promise.resolve(path === 'licenses'
      ? { license: license({ id: 9 }), activationKey: 'XFL-AAAAA-BBBBB-CCCCC-DDDDD' } : license({ status: 'SUSPENDED' })));
    await render(<LicensesPanel contractId={3} items={items} signed />);
    await waitFor(() => body().textContent!.includes('hr.acme.vn'));
    await click(button('Cấp mã kích hoạt'));
    expect(byLabel<HTMLSelectElement>('Dòng bản quyền').value).toBe('31');
    await click([...body().querySelectorAll('button')].filter((b) => b.textContent?.trim() === 'Cấp mã kích hoạt').pop());
    await waitFor(() => post.mock.calls.length === 1);
    expect(post.mock.calls[0][1]).toMatchObject({ contractId: 3, contractItemId: 31, applicationId: null, expiresAt: null });
    await waitFor(() => body().textContent!.includes('XFL-AAAAA-BBBBB-CCCCC-DDDDD'));
    await ack();
    await click(button('Đóng'));
    await click(byLabel('Tạm khóa'));
    await setValue([...body().querySelectorAll('textarea')].pop()!, 'Chưa thanh toán');
    await click(button('Xác nhận'));
    await waitFor(() => post.mock.calls.length === 2);
    expect(post.mock.calls[1]).toEqual(['licenses/8/suspend', { reason: 'Chưa thanh toán' }]);
  });

  it('disables issuing for unsigned contracts', async () => {
    get.mockResolvedValue([]);
    await render(<LicensesPanel contractId={3} items={items} signed={false} />);
    await waitFor(() => !!button('Cấp mã kích hoạt'));
    expect(button('Cấp mã kích hoạt')!.disabled).toBe(true);
  });
});

describe('ApiDocsPage', () => {
  it('renders scopes, endpoints and events from the server catalogue', async () => {
    get.mockResolvedValue({
      basePath: '/api/integration/v1', maxBodyBytes: 65536,
      signing: { clockSkewSeconds: 300, stringToSign: 'ts\\nMETHOD', signature: 'hex(HMAC)', requestHeaders: [{ name: 'X-Api-Key', required: true, description: 'key' }], callbackHeaders: [{ name: 'X-XFlow-Delivery', required: true, description: 'id' }] },
      scopes: [{ code: 'license.activate', label: 'Kích hoạt bản quyền', description: 'Activate', endpoints: [{ method: 'POST', path: '/api/integration/v1/licenses/activate', description: 'Kích hoạt' }] }],
      endpoints: [{ method: 'GET', path: '/api/integration/v1/ping', scope: null, description: 'ping' }, { method: 'POST', path: '/api/integration/v1/licenses/activate', scope: 'license.activate', description: 'Kích hoạt' }],
      outboundEvents: [{ code: 'trial.status_changed', label: 'Trạng thái dùng thử', description: '', statuses: [{ code: 'trial_active', label: 'Đang dùng thử' }] }],
      inboundEvents: [{ code: 'trial.activated', label: 'Kích hoạt dùng thử' }],
      retry: { maxAttempts: 8, backoffSeconds: [60, 300, 3600] },
      errors: [{ status: 403, code: 'insufficient_scope' }],
    });
    await render(<ApiDocsPage />);
    await waitFor(() => body().textContent!.includes('/api/integration/v1/licenses/activate'));
    expect(get.mock.calls[0][0]).toBe('integration/catalog');
    const text = body().textContent!;
    expect(text).toContain('/api/integration/v1/ping');
    expect(text).toContain('trial_active');
    expect(text).toContain('insufficient_scope');
    expect(text).toContain('1m, 5m, 1h');
  });
});
