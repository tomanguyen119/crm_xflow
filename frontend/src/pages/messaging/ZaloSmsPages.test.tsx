// @vitest-environment jsdom
import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '@/i18n';
import { ApiError } from '@/lib/api';
import { ToastProvider } from '@/lib/toast';
import type { PortalPhoneState, ReminderPreference, SmsDashboard, ZaloOaStatus, ZnsTemplate } from '@/lib/zaloSms';

const get = vi.fn();
const post = vi.fn();
const put = vi.fn();
const del = vi.fn();
vi.mock('@/lib/api', async (orig) => ({
  ...(await orig<typeof import('@/lib/api')>()),
  api: { get: (...a: unknown[]) => get(...a), post: (...a: unknown[]) => post(...a), put: (...a: unknown[]) => put(...a), del: (...a: unknown[]) => del(...a) },
}));
vi.mock('@/lib/auth', () => ({
  useAuth: () => ({ user: { id: 7, fullName: 'Admin' }, can: () => true }),
  useCan: () => () => true,
}));
const { ZaloOaPage, ZaloCallbackPage, SmsPage } = await import('./ZaloSmsPages');
const { ContactReminderDialog } = await import('@/pages/customers/ContactReminderDialog');
const { PortalPhoneCard } = await import('@/pages/portal/PortalPhoneCard');

(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;

const status = (o: Partial<ZaloOaStatus> = {}): ZaloOaStatus => ({
  status: 'CONNECTED', appConfigured: true, webhookSecretConfigured: true, manualToken: false, oaId: '4321', oaName: 'xFlow OA',
  accessTokenExpiresAt: new Date(Date.now() + 3600_000).toISOString(), refreshTokenExpiresAt: '2027-03-01T00:00:00Z', lastRefreshedAt: '2026-12-17T00:00:00Z',
  lastRefreshError: null, consecutiveFailures: 0, connectedAt: '2026-12-01T00:00:00Z', webhookUrl: 'https://crm.example.vn/api/public/messaging/zalo/webhook', ...o,
});
const template = (o: Partial<ZnsTemplate> = {}): ZnsTemplate => ({
  id: 5, zaloTemplateId: '228001', name: 'Xác nhận lịch hẹn', status: 'ENABLE', quality: 'HIGH', tag: 'TRANSACTION', price: 300, previewUrl: null,
  isAvailable: true, syncedAt: '2026-12-17T00:00:00Z', mappedCount: 0,
  params: [{ name: 'customer_name', require: true, acceptNull: false, type: 'STRING', maxLength: 30 }, { name: 'note', require: false, acceptNull: true }], ...o,
});

let root: Root;
let host: HTMLDivElement;
const render = async (el: JSX.Element, url = '/', path = '/') => {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  await act(async () => {
    root.render(
      <QueryClientProvider client={qc}><ToastProvider>
        <MemoryRouter initialEntries={[url]} future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>
          <Routes><Route path={path} element={el} /><Route path="/messaging/zalo" element={<div>zalo-home</div>} /></Routes>
        </MemoryRouter>
      </ToastProvider></QueryClientProvider>,
    );
  });
};
const body = () => document.body;
const tick = async () => { await act(async () => { await new Promise((r) => setTimeout(r, 10)); }); };
const waitFor = async (check: () => boolean, ms = 2000) => {
  const end = Date.now() + ms;
  while (!check()) { if (Date.now() > end) throw new Error(`timed out; html: ${body().innerHTML.slice(0, 1500)}`); await tick(); }
};
const button = (text: string) => [...body().querySelectorAll('button')].find((b) => b.textContent?.trim() === text) as HTMLButtonElement | undefined;
const click = async (el: Element | undefined | null) => { if (!el) throw new Error('missing element'); await act(async () => { (el as HTMLElement).click(); }); };
const setValue = async (el: HTMLInputElement, value: string) => {
  await act(async () => { Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value')!.set!.call(el, value); el.dispatchEvent(new Event('input', { bubbles: true })); });
};
const dialog = () => body().querySelector('[role="dialog"]') as HTMLElement | null;

beforeEach(async () => {
  await i18n.changeLanguage('vi');
  host = document.createElement('div');
  document.body.appendChild(host);
  root = createRoot(host);
  get.mockReset(); post.mockReset(); put.mockReset(); del.mockReset();
});
afterEach(() => { act(() => root.unmount()); host.remove(); document.body.innerHTML = ''; });

describe('ZaloOaPage', () => {
  it('shows the connection status, token expiry warning and webhook address', async () => {
    get.mockResolvedValue(status());
    await render(<ZaloOaPage />);
    await waitFor(() => body().textContent!.includes('xFlow OA'));
    expect(body().textContent).toContain('Đã kết nối');
    expect(body().textContent).toContain('Sắp hết hạn');
    expect(body().textContent).toContain('/api/public/messaging/zalo/webhook');
    post.mockResolvedValue(status());
    await click(button('Làm mới token'));
    expect(post).toHaveBeenCalledWith('messaging/zalo/refresh', {});
  });

  it('asks for the app credentials before connecting and shows refresh failures', async () => {
    get.mockResolvedValue(status({ status: 'REFRESH_FAILED', appConfigured: false, lastRefreshError: 'invalid refresh token' }));
    await render(<ZaloOaPage />);
    await waitFor(() => body().textContent!.includes('Làm mới token lỗi'));
    expect(body().textContent).toContain('invalid refresh token');
    expect(button('Kết nối lại')!.disabled).toBe(true);
  });

  it('maps ZNS parameters: required params must be filled, then the mapping is saved', async () => {
    get.mockImplementation((path: string) => {
      if (path === 'messaging/zalo/status') return Promise.resolve(status());
      if (path === 'messaging/zalo/templates') return Promise.resolve({ items: [template()], total: 1, page: 1, pageSize: 20 });
      if (path === 'messaging/zalo/templates/5/mappings') return Promise.resolve([]);
      return Promise.reject(new Error(`unexpected ${path}`));
    });
    await render(<ZaloOaPage />);
    await click([...body().querySelectorAll('[role="tab"]')].find((b) => b.textContent === 'Mẫu ZNS'));
    await waitFor(() => body().textContent!.includes('Xác nhận lịch hẹn'));
    expect(body().textContent).toContain('Đang hoạt động');
    expect(body().textContent).toContain('Cao');
    await click(button('Ánh xạ biến'));
    await waitFor(() => !!dialog());
    const inputs = [...dialog()!.querySelectorAll('input')] as HTMLInputElement[];
    await setValue(inputs[0], 'appt_confirm');
    await click(button('Lưu'));
    expect(post).not.toHaveBeenCalled();
    expect(dialog()!.textContent).toContain(i18n.t('validation.required'));
    await setValue(inputs[1], '{{contactName}}');
    post.mockResolvedValue({ id: 1, code: 'APPT_CONFIRM' });
    await click(button('Lưu'));
    expect(post).toHaveBeenCalledWith('messaging/zalo/templates/5/mappings', { code: 'APPT_CONFIRM', language: 'vi', params: { customer_name: '{{contactName}}' } });
  });
});

describe('ZaloCallbackPage', () => {
  it('completes the OAuth flow with code and state and returns to the OA page', async () => {
    post.mockResolvedValue(status());
    await render(<ZaloCallbackPage />, '/messaging/zalo/callback?code=abc&state=st1&oa_id=4321', '/messaging/zalo/callback');
    await waitFor(() => body().textContent!.includes('zalo-home'));
    expect(post).toHaveBeenCalledWith('messaging/zalo/oauth-callback', { code: 'abc', state: 'st1', oaId: '4321' });
  });

  it('shows the server error when the state is no longer valid', async () => {
    post.mockRejectedValue(new ApiError(422, { code: 'zalo_oauth_state_invalid', title: 'x' }));
    await render(<ZaloCallbackPage />, '/messaging/zalo/callback?code=abc&state=old', '/messaging/zalo/callback');
    await waitFor(() => body().textContent!.includes(i18n.t('errors.codes.zalo_oauth_state_invalid')));
  });
});

describe('SmsPage', () => {
  it('shows spend against the budget and validates the budget form', async () => {
    const dash: SmsDashboard = {
      month: '2026-12', settings: { monthlyBudget: 1_000_000, monthlyMessageLimit: null, costPerSegment: 800, alertPercent: 80 }, spent: 900_000, messages: 1100,
      budgetUsedPercent: 90, remaining: 100_000, delivered: 1000, failed: 20, blocked: 5, blockedByBudget: 3,
      byPurpose: [{ key: 'MARKETING', messages: 1000, segments: 1000, cost: 800_000 }], byDay: [{ key: '2026-12-01', messages: 10, segments: 10, cost: 8000 }],
      byTemplate: [{ key: 'OTP_VERIFY', messages: 100, segments: 100, cost: 80_000 }], lastMonths: [], brandname: 'XFLOW', marketingBrandname: 'XFLOW_QC',
    };
    get.mockImplementation((path: string) => {
      if (path === 'messaging/sms/dashboard') return Promise.resolve(dash);
      if (path === 'messaging/sms/budget') return Promise.resolve({ value: dash.settings });
      if (path === 'messaging/customer-reminders') return Promise.resolve({ value: { enabled: true, appointmentHoursBefore: [24], paymentDueDays: [3, 0], language: 'vi' } });
      return Promise.reject(new Error(`unexpected ${path}`));
    });
    await render(<SmsPage />);
    await waitFor(() => body().textContent!.includes('90%'));
    expect(body().textContent).toContain('XFLOW_QC');
    expect(body().textContent).toContain('OTP_VERIFY');
    await waitFor(() => !!button('Chạy ngay'));
    const alertInput = [...body().querySelectorAll('input')].find((i) => i.value === '80') as HTMLInputElement;
    await setValue(alertInput, '0');
    const saves = [...body().querySelectorAll('button')].filter((b) => b.textContent?.trim() === 'Lưu');
    expect(saves[0].disabled).toBe(true);
    await setValue(alertInput, '90');
    put.mockResolvedValue({});
    await click(saves[0]);
    expect(put).toHaveBeenCalledWith('messaging/sms/budget', { monthlyBudget: 1_000_000, monthlyMessageLimit: null, costPerSegment: 800, alertPercent: 90 });
  });
});

describe('ContactReminderDialog', () => {
  it('refuses to opt in a contact without a valid mobile number', async () => {
    const pref: ReminderPreference = { contactId: 3, appointmentReminders: false, paymentReminders: false, channel: 'ZALO_THEN_SMS', contactPhone: '0241234567' };
    get.mockResolvedValue(pref);
    await render(<ContactReminderDialog contactId={3} contactName="Chị Lan" canEdit onClose={() => undefined} />);
    await waitFor(() => !!dialog()?.querySelector('input[type="checkbox"]'));
    await click(dialog()!.querySelector('input[type="checkbox"]'));
    expect(dialog()!.textContent).toContain(i18n.t('errors.codes.reminder_phone_missing'));
    expect(button('Lưu')!.disabled).toBe(true);
  });

  it('saves the opt-in for a contact with a mobile number', async () => {
    get.mockResolvedValue({ contactId: 3, appointmentReminders: false, paymentReminders: true, channel: 'SMS', contactPhone: '0905111222' });
    const onClose = vi.fn();
    await render(<ContactReminderDialog contactId={3} contactName="Chị Lan" canEdit onClose={onClose} />);
    await waitFor(() => !!dialog()?.querySelector('input[type="checkbox"]'));
    await click(dialog()!.querySelector('input[type="checkbox"]'));
    await click(dialog()!.querySelectorAll('input[type="checkbox"]')[2]); // service notices (contract, deployment, support, renewal)
    put.mockResolvedValue({});
    await click(button('Lưu'));
    expect(put).toHaveBeenCalledWith('contacts/3/reminder-preferences', { appointmentReminders: true, paymentReminders: true, serviceNotices: true, channel: 'SMS' });
    await waitFor(() => onClose.mock.calls.length > 0);
  });
});

describe('PortalPhoneCard', () => {
  it('sends an OTP, verifies the code and only then allows reminders', async () => {
    let state: PortalPhoneState = { verifiedPhone: null, contactLinked: true, contactName: 'Lan', preferences: null };
    get.mockImplementation(() => Promise.resolve(state));
    await render(<PortalPhoneCard />);
    await waitFor(() => body().textContent!.includes('Chưa xác minh'));
    await click(body().querySelector('input[type="checkbox"]'));
    expect(body().textContent).toContain(i18n.t('errors.codes.phone_not_verified'));

    const phone = body().querySelector('input[inputmode="tel"]') as HTMLInputElement;
    await setValue(phone, '12345');
    expect(button('Gửi mã')!.disabled).toBe(true);
    await setValue(phone, '0905111222');
    post.mockResolvedValueOnce({ challengeId: 1, maskedPhone: '090****222', expiresAt: '2026-12-18T00:05:00Z', resendAfterSeconds: 60 });
    await click(button('Gửi mã'));
    expect(post).toHaveBeenCalledWith('portal/phone/otp', { phone: '0905111222' });
    await waitFor(() => !!body().querySelector('input[autocomplete="one-time-code"]'));
    expect(body().textContent).toContain('090****222');
    expect(body().textContent).toMatch(/Gửi lại sau \d+s/);

    const code = body().querySelector('input[autocomplete="one-time-code"]') as HTMLInputElement;
    await setValue(code, '12a34');
    expect(code.value).toBe('1234');
    expect(button('Xác minh')!.disabled).toBe(true);
    await setValue(code, '123456');
    state = { ...state, verifiedPhone: '0905111222', verifiedAt: '2026-12-18T00:01:00Z' };
    post.mockResolvedValueOnce(state);
    await click(button('Xác minh'));
    expect(post).toHaveBeenLastCalledWith('portal/phone/verify', { code: '123456' });
    await waitFor(() => body().textContent!.includes('Đã xác minh'));
    put.mockResolvedValue(state);
    await click(button('Lưu'));
    expect(put).toHaveBeenCalledWith('portal/phone/reminders', { appointmentReminders: true, paymentReminders: false, serviceNotices: false, channel: 'ZALO_THEN_SMS' });
  });

  it('explains when the portal account has no linked contact', async () => {
    get.mockResolvedValue({ verifiedPhone: null, contactLinked: false, preferences: null });
    await render(<PortalPhoneCard />);
    await waitFor(() => body().textContent!.includes(i18n.t('errors.codes.portal_contact_not_linked')));
    expect(body().querySelector('input[type="checkbox"]')).toBeNull();
  });
});
