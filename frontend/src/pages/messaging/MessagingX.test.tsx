// @vitest-environment jsdom
import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '@/i18n';
import { ToastProvider } from '@/lib/toast';
import { newBlock, type Design } from '@/lib/emailX';
import { canActivate, mappingState, smsProviderTitle, speedSmsFieldLabel, type SmsRoutingState, type ZaloNoticeWorkflow } from '@/lib/messagingX';

const get = vi.fn();
const put = vi.fn();
vi.mock('@/lib/api', async (orig) => ({
  ...(await orig<typeof import('@/lib/api')>()),
  api: { get: (...a: unknown[]) => get(...a), post: vi.fn(), put: (...a: unknown[]) => put(...a), del: vi.fn() },
}));
vi.mock('@/lib/auth', () => ({ useAuth: () => ({ user: { id: 1, fullName: 'Quản trị' }, can: () => true }), useCan: () => () => true }));
const { DesignerBlockList } = await import('@/pages/email/DesignerBlockList');
const { SmsRoutingCard } = await import('./SmsRoutingCard');
const { ZaloNoticeWorkflowsCard } = await import('./ZaloNoticeWorkflowsCard');

(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;

let root: Root;
let host: HTMLDivElement;
const render = async (el: JSX.Element) => {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  await act(async () => {
    root.render(<QueryClientProvider client={qc}><ToastProvider><MemoryRouter future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>{el}</MemoryRouter></ToastProvider></QueryClientProvider>);
  });
};
const body = () => document.body;
const tick = async () => { await act(async () => { await new Promise((r) => setTimeout(r, 10)); }); };
const waitFor = async (check: () => boolean, ms = 3000) => {
  const end = Date.now() + ms;
  while (!check()) { if (Date.now() > end) throw new Error(`timed out; html: ${body().innerHTML.slice(0, 1500)}`); await tick(); }
};

/** Fires an HTML5 drag event with a shared in-memory DataTransfer (jsdom has none). */
const store = new Map<string, string>();
const dataTransfer = { setData: (k: string, v: string) => store.set(k, v), getData: (k: string) => store.get(k) ?? '', effectAllowed: '', dropEffect: '', setDragImage: vi.fn() };
const fire = async (el: Element | null | undefined, type: string) => {
  if (!el) throw new Error(`missing element for ${type}`);
  await act(async () => {
    const ev = new Event(type, { bubbles: true, cancelable: true });
    Object.defineProperty(ev, 'dataTransfer', { value: dataTransfer });
    el.dispatchEvent(ev);
  });
};

beforeEach(async () => {
  await i18n.changeLanguage('vi');
  host = document.createElement('div');
  document.body.appendChild(host);
  root = createRoot(host);
  get.mockReset(); put.mockReset(); store.clear();
});
afterEach(() => { act(() => root.unmount()); host.remove(); });

describe('email designer block list (drag and drop)', () => {
  const design = (): Design => ({ version: 1, settings: {}, blocks: ['header', 'text', 'image', 'footer'].map((t) => newBlock(t as never, 'vi')) });
  const setup = async () => {
    const onChange = vi.fn();
    await render(<DesignerBlockList design={design()} lang="vi" onChange={onChange} renderBlock={(b, i) => <span data-body={i}>{b.type}</span>} />);
    return onChange;
  };
  const types = (d: Design) => d.blocks.map((b) => b.type);

  it('drops a palette block into the chosen slot', async () => {
    const onChange = await setup();
    await fire(body().querySelector('[data-palette="button"]'), 'dragstart');
    expect(body().querySelector('[data-slot="4"]')?.className).toContain('h-1'); // no slot after the footer
    await fire(body().querySelector('[data-slot="1"]'), 'dragover');
    expect(body().textContent).toContain('Thả khối vào đây');
    await fire(body().querySelector('[data-slot="1"]'), 'drop');
    expect(types(onChange.mock.calls[0][0])).toEqual(['header', 'button', 'text', 'image', 'footer']);
    expect(body().querySelector('[aria-live]')?.textContent).toContain('vị trí 2');
  });

  it('reorders a block dragged by its handle; the footer has no handle', async () => {
    const onChange = await setup();
    expect(body().querySelector('[data-drag-handle="3"]')).toBeNull();
    await fire(body().querySelector('[data-drag-handle="0"]'), 'dragstart');
    await fire(body().querySelector('[data-slot="3"]'), 'dragover');
    await fire(body().querySelector('[data-slot="3"]'), 'drop');
    expect(types(onChange.mock.calls[0][0])).toEqual(['text', 'image', 'header', 'footer']);
  });

  it('keeps click-to-add and the keyboard move buttons', async () => {
    const onChange = await setup();
    await act(async () => { (body().querySelector('[data-palette="divider"]') as HTMLButtonElement).click(); });
    expect(types(onChange.mock.calls[0][0])).toEqual(['header', 'text', 'image', 'divider', 'footer']);
    await act(async () => { (body().querySelector('button[aria-label="Chuyển xuống"]') as HTMLButtonElement).click(); });
    expect(onChange).toHaveBeenCalledTimes(2);
    expect(types(onChange.mock.calls[1][0])).toEqual(['text', 'header', 'image', 'footer']);
  });
});

describe('SMS routing card', () => {
  const state = (o: Partial<SmsRoutingState> = {}): SmsRoutingState => ({
    active: 'ESMS', speedSmsCallbackUrl: 'https://crm.example.vn/api/public/messaging/speedsms/callback?t=abc', updatedAt: null,
    providers: [{ code: 'ESMS', channel: 'SMS', configured: true, active: true, dailyLimit: 1000 }, { code: 'SPEEDSMS', channel: 'SMS_SPEEDSMS', configured: false, active: false, dailyLimit: 500 }],
    ...o,
  });

  it('only lets a configured provider become active', async () => {
    get.mockResolvedValue(state());
    await render(<SmsRoutingCard />);
    await waitFor(() => !!body().querySelector('select'));
    expect((body().querySelector('input[readonly]') as HTMLInputElement).value).toContain('/speedsms/callback');
    const select = body().querySelector('select') as HTMLSelectElement;
    await act(async () => { select.value = 'SPEEDSMS'; select.dispatchEvent(new Event('change', { bubbles: true })); });
    expect(body().textContent).toContain('chưa được cấu hình');
    const save = [...body().querySelectorAll('button')].find((b) => b.textContent === 'Lưu') as HTMLButtonElement;
    expect(save.disabled).toBe(true);
  });

  it('switches the active provider', async () => {
    get.mockResolvedValue(state({ providers: state().providers.map((p) => ({ ...p, configured: true })) }));
    put.mockResolvedValue(state({ active: 'SPEEDSMS' }));
    await render(<SmsRoutingCard />);
    await waitFor(() => !!body().querySelector('select'));
    const select = body().querySelector('select') as HTMLSelectElement;
    await act(async () => { select.value = 'SPEEDSMS'; select.dispatchEvent(new Event('change', { bubbles: true })); });
    await act(async () => { ([...body().querySelectorAll('button')].find((b) => b.textContent === 'Lưu') as HTMLButtonElement).click(); });
    await waitFor(() => put.mock.calls.length > 0);
    expect(put).toHaveBeenCalledWith('messaging/sms/providers/active', { provider: 'SPEEDSMS' });
  });
});

describe('Zalo notice workflows', () => {
  const wf = (o: Partial<ZaloNoticeWorkflow> = {}): ZaloNoticeWorkflow => ({
    workflowId: 41, code: 'ZALO_NOTICE_CONTRACT_SIGNED', name: 'Zalo: hợp đồng đã ký', triggerEvent: 'contract.signed', triggerLabel: 'Hợp đồng đã ký', status: 'PAUSED',
    isSystem: true, ready: false,
    templates: [{ nodeId: 'zz', templateCode: 'ZNS_CONTRACT_SIGNED', requireMapping: true, templateExists: true, mapped: false, providerTemplateId: null, znsStatus: null, optInKind: 'service' }],
    ...o,
  });

  it('derives the mapping state of each send_zalo step', () => {
    const t = wf().templates[0];
    expect(mappingState(t)).toBe('unmapped');
    expect(mappingState({ ...t, requireMapping: false })).toBe('fallback');
    expect(mappingState({ ...t, mapped: true, providerTemplateId: '1', znsStatus: 'PENDING_REVIEW' })).toBe('notApproved');
    expect(mappingState({ ...t, mapped: true, providerTemplateId: '1', znsStatus: 'ENABLE' })).toBe('ready');
    expect(mappingState({ ...t, templateExists: false })).toBe('missingTemplate');
    expect(canActivate(wf())).toBe(false);
    expect(canActivate(wf({ templates: [{ ...t, requireMapping: false }] }))).toBe(true);
  });

  it('lists the events, workflows and their template mapping status', async () => {
    get.mockResolvedValue([wf(), wf({ workflowId: 7, code: 'PAYMENT_CONFIRMED_FLOW', name: 'Xác nhận thanh toán', triggerEvent: 'payment.confirmed', status: 'ACTIVE', ready: true,
      templates: [{ nodeId: 'pz_z', templateCode: 'PAYMENT_CONFIRMED', requireMapping: false, templateExists: true, mapped: true, providerTemplateId: '200001', znsStatus: 'ENABLE', optInKind: 'payment' }] })]);
    await render(<ZaloNoticeWorkflowsCard />);
    await waitFor(() => !!body().querySelector('[data-workflow="ZALO_NOTICE_CONTRACT_SIGNED"]'));
    expect(get).toHaveBeenCalledWith('messaging/zalo/notice-workflows', undefined, expect.anything());
    expect(body().querySelector('[data-template="ZNS_CONTRACT_SIGNED"]')?.getAttribute('data-state')).toBe('unmapped');
    expect(body().querySelector('[data-template="PAYMENT_CONFIRMED"]')?.textContent).toContain('ZNS #200001');
    expect(body().querySelector('a[href="/automation/workflows/41"]')).not.toBeNull();
    expect(body().textContent).toContain('đăng ký thông báo dịch vụ');
  });
});

describe('SMS provider card labels', () => {
  it('names each SMS provider card and the SpeedSMS fields', () => {
    expect(smsProviderTitle('sms')).toBe('SMS (eSMS)');
    expect(smsProviderTitle('sms_speedsms')).toBe('SMS (SpeedSMS)');
    expect(smsProviderTitle('email')).toBeUndefined();
    expect(speedSmsFieldLabel('marketingSender')).toBe('Brandname quảng cáo');
    expect(speedSmsFieldLabel('accessToken')).toBe('Access token');
  });
});
