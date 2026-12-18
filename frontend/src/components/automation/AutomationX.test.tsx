// @vitest-environment jsdom
import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '@/i18n';
import { ApiError } from '@/lib/api';
import { ToastProvider } from '@/lib/toast';
import type { ExecutionDetail, ExecutionRow, WorkflowVersion } from '@/lib/automationX';

const get = vi.fn();
const post = vi.fn();
vi.mock('@/lib/api', async (orig) => ({
  ...(await orig<typeof import('@/lib/api')>()),
  api: { get: (...a: unknown[]) => get(...a), post: (...a: unknown[]) => post(...a), put: vi.fn(), del: vi.fn() },
}));
let perms = new Set<string>();
vi.mock('@/lib/auth', () => ({
  useAuth: () => ({ user: { id: 1, fullName: 'Quản trị' }, can: (p: string) => perms.has(p) }),
  useCan: () => (p: string) => perms.has(p),
}));
const { WorkflowVersionsPanel } = await import('./WorkflowVersionsPanel');
const { TriggerSettingsEditor } = await import('./TriggerSettingsEditor');
const { default: ExecutionsPage, ExecutionDetailPage } = await import('@/pages/automation/ExecutionsPage');

(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;

let root: Root;
let host: HTMLDivElement;
const render = async (el: JSX.Element, url = '/', path = '/') => {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  await act(async () => {
    root.render(
      <QueryClientProvider client={qc}><ToastProvider>
        <MemoryRouter initialEntries={[url]} future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>
          <Routes><Route path={path} element={el} /></Routes>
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
const setValue = async (el: HTMLInputElement | HTMLTextAreaElement, value: string) => {
  const proto = el instanceof HTMLTextAreaElement ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
  await act(async () => { Object.getOwnPropertyDescriptor(proto, 'value')!.set!.call(el, value); el.dispatchEvent(new Event('input', { bubbles: true })); });
};
const choose = async (el: HTMLSelectElement, value: string) => {
  await act(async () => { el.value = value; el.dispatchEvent(new Event('change', { bubbles: true })); });
};
const dialog = () => body().querySelector('[role="dialog"]') as HTMLElement | null;

const version = (no: number, o: Partial<WorkflowVersion> = {}): WorkflowVersion => ({
  id: no, versionNo: no, triggerEvent: 'lead.created', createdAt: '2026-12-0' + no + 'T02:00:00', createdByName: 'Quản trị', name: 'Chào lead mới', maxRunsPerEntityPerDay: 5,
  definition: { start: 'n1', nodes: [{ id: 'n1', type: 'notify', config: { title: `Phiên bản ${no}` }, next: 'end' }, { id: 'end', type: 'end' }] },
  publishedAt: '2026-12-0' + no + 'T02:00:00', publishedByName: 'Quản trị', isCurrent: false, ...o,
});
const exec = (o: Partial<ExecutionRow> = {}): ExecutionRow => ({
  id: 41, workflowId: 3, workflowName: 'Báo giá tự động', versionNo: 2, entityType: 'OPPORTUNITY', entityId: 9, status: 'FAILED', stepCount: 1, isTestRun: false,
  error: 'create_quotation failed', startedAt: '2026-12-18T01:00:00', triggerEvent: 'opportunity.created', ...o,
});

beforeEach(async () => {
  await i18n.changeLanguage('vi');
  perms = new Set(['automation.view', 'automation.manage', 'automation.approve']);
  host = document.createElement('div');
  document.body.appendChild(host);
  root = createRoot(host);
  get.mockReset(); post.mockReset();
});
afterEach(() => { act(() => root.unmount()); host.remove(); document.body.innerHTML = ''; });

describe('WorkflowVersionsPanel', () => {
  it('lists versions, diffs the previous version with the current one and rolls back with the row version', async () => {
    get.mockResolvedValue([version(3, { isCurrent: true, rolledBackFromVersionNo: 1, definition: version(1).definition }), version(2), version(1, { publishedAt: null })]);
    post.mockResolvedValue({ id: 3, versionNo: 4 });
    await render(<WorkflowVersionsPanel workflow={{ id: 3, versionNo: 3, rowVersion: 'AAA=', status: 'ACTIVE' }} />);
    await waitFor(() => !!body().querySelector('[data-testid="wf-diff"]'));
    expect(get).toHaveBeenCalledWith('workflows/3/versions', undefined, expect.anything());
    expect(body().textContent).toContain('Khôi phục từ v1');
    expect(body().textContent).toContain('Bản nháp');
    const changed = [...body().querySelectorAll('[data-testid="wf-diff"] tr[data-kind="changed"]')];
    expect(changed).toHaveLength(1);
    expect(changed[0].textContent).toContain('Phiên bản 2');
    expect(changed[0].textContent).toContain('Phiên bản 1');

    await choose(body().querySelector('select[name="diffLeft"]') as HTMLSelectElement, '1');
    await waitFor(() => body().textContent!.includes('Hai phiên bản giống nhau'));

    // the current version cannot be rolled back to; the others can
    expect([...body().querySelectorAll('button')].filter((b) => b.textContent?.trim() === 'Khôi phục')).toHaveLength(2);
    await click([...body().querySelectorAll('button')].filter((b) => b.textContent?.trim() === 'Khôi phục')[0]);
    await waitFor(() => !!dialog());
    expect(dialog()!.textContent).toContain('phiên bản mới v4');
    await click([...dialog()!.querySelectorAll('button')].find((b) => b.textContent?.trim() === 'Khôi phục'));
    await waitFor(() => post.mock.calls.length === 1);
    expect(post).toHaveBeenCalledWith('workflows/3/versions/2/rollback', { rowVersion: 'AAA=' });
  });

  it('hides rollback without automation.approve', async () => {
    perms = new Set(['automation.view']);
    get.mockResolvedValue([version(2, { isCurrent: true }), version(1)]);
    await render(<WorkflowVersionsPanel workflow={{ id: 3, versionNo: 2, status: 'ACTIVE' }} />);
    await waitFor(() => body().textContent!.includes('v1'));
    expect(button('Khôi phục')).toBeUndefined();
  });
});

describe('TriggerSettingsEditor', () => {
  it('shows the weekday for weekly schedules and reports changes', async () => {
    const onChange = vi.fn();
    await render(<TriggerSettingsEditor trigger="schedule.fired" value={{ frequency: 'WEEKLY', time: '08:00', dayOfWeek: 1 }} onChange={onChange} nextRunAt="2026-12-21T01:00:00Z" />);
    expect(body().querySelector('select[name="dayOfWeek"]')).not.toBeNull();
    expect(body().querySelector('input[name="dayOfMonth"]')).toBeNull();
    expect(body().textContent).toContain('Lần chạy tiếp theo');
    await choose(body().querySelector('select[name="frequency"]') as HTMLSelectElement, 'MONTHLY');
    expect(onChange).toHaveBeenLastCalledWith({ frequency: 'MONTHLY', time: '08:00', dayOfWeek: 1 });
  });

  it('edits the inactivity period and renders nothing for other triggers', async () => {
    const onChange = vi.fn();
    await render(<TriggerSettingsEditor trigger="customer.inactive" value={{ inactiveDays: 30 }} onChange={onChange} />);
    await setValue(body().querySelector('input[name="inactiveDays"]') as HTMLInputElement, '90');
    expect(onChange).toHaveBeenLastCalledWith({ inactiveDays: 90 });
    await render(<TriggerSettingsEditor trigger="lead.created" value={null} onChange={onChange} />);
    expect(body().querySelector('[data-testid="wf-trigger-settings"]')).toBeNull();
  });
});

describe('Execution log', () => {
  const page = (items: ExecutionRow[]) => ({ items, total: items.length, page: 1, pageSize: 20 });
  const routeGet = (execs: ExecutionRow[]) => get.mockImplementation((path: string) => Promise.resolve(
    path === 'workflow-executions' ? page(execs) : path === 'workflows' ? page([]) : path === 'automation/meta' ? { triggerEvents: [{ code: 'customer.inactive', label: 'x' }] } : null));

  it('filters by origin and date range and bulk re-runs the selected failed executions', async () => {
    routeGet([exec(), exec({ id: 42 }), exec({ id: 43, status: 'COMPLETED', error: null }), exec({ id: 44, isTestRun: true })]);
    post.mockResolvedValue([{ executionId: 41, newExecutionId: 51 }, { executionId: 42, newExecutionId: null, errorCode: 'execution_rerun_in_progress', error: 'x' }]);
    await render(<ExecutionsPage />, '/automation/executions', '/automation/executions');
    await waitFor(() => body().textContent!.includes('Báo giá tự động'));
    expect(body().textContent).toContain('Chạy thử');

    await choose(body().querySelector('select[name="origin"]') as HTMLSelectElement, 'RERUN');
    await setValue(body().querySelector('input[name="from"]') as HTMLInputElement, '2026-12-01');
    await waitFor(() => get.mock.calls.some(([p, q]) => p === 'workflow-executions' && q?.origin === 'RERUN' && q?.from === '2026-12-01'));

    // only failed, non-test executions are selectable
    const boxes = [...body().querySelectorAll('tbody input[type="checkbox"]')] as HTMLInputElement[];
    expect(boxes).toHaveLength(2);
    await click(body().querySelector('thead input[type="checkbox"]'));
    await click(button('Chạy lại 2 lần thực thi'));
    await waitFor(() => !!dialog());
    await setValue(dialog()!.querySelector('textarea') as HTMLTextAreaElement, 'Đã sửa cấu hình');
    await click([...dialog()!.querySelectorAll('button')].find((b) => b.textContent?.trim() === 'Chạy lại'));
    await waitFor(() => !!body().querySelector('[data-testid="rerun-summary"]'));
    expect(post).toHaveBeenCalledWith('workflow-executions/rerun', { executionIds: [41, 42], reason: 'Đã sửa cấu hình' });
    expect(dialog()!.textContent).toContain('Đã xếp hàng: 1 · Bỏ qua: 1');
    expect(dialog()!.textContent).toContain('#42: Lần thực thi này đang được chạy lại');
  });

  it('hides re-run controls without automation.manage', async () => {
    perms = new Set(['automation.view']);
    routeGet([exec()]);
    await render(<ExecutionsPage />, '/automation/executions', '/automation/executions');
    await waitFor(() => body().textContent!.includes('Báo giá tự động'));
    expect(body().querySelector('tbody input[type="checkbox"]')).toBeNull();
  });

  it('shows the detail shape of the API with created records, and re-runs one execution', async () => {
    const detail: ExecutionDetail = {
      execution: exec({ rerunOfExecutionId: 30 }), messages: [], context: { vars: { advice: 'Gọi khách' } },
      logs: [{ id: 1, nodeId: 'a1', nodeType: 'create_quotation', status: 'FAILED', message: 'create_quotation failed', createdAt: '2026-12-18T01:00:00' }],
      results: [{ id: 5, nodeId: 'a1', nodeType: 'create_quotation', resultType: 'QUOTATION', resultId: 77, summary: 'Draft quotation BG-77', createdAt: '2026-12-18T01:00:00' }],
      reruns: [exec({ id: 60, status: 'COMPLETED', error: null, rerunOfExecutionId: 41 })],
    };
    get.mockResolvedValue(detail);
    post.mockResolvedValueOnce({ ...detail, execution: exec({ id: 61, status: 'COMPLETED', rerunOfExecutionId: 41 }) });
    await render(<ExecutionDetailPage />, '/automation/executions/41', '/automation/executions/:id');
    await waitFor(() => body().textContent!.includes('Dữ liệu được tạo'));
    expect(body().textContent).toContain('Tạo báo giá nháp');
    expect((body().querySelector('a[href="/quotations/77"]') as HTMLAnchorElement).textContent).toBe('Draft quotation BG-77');
    expect(body().querySelector('a[href="/automation/executions/30"]')).not.toBeNull();
    expect(body().querySelector('a[href="/automation/executions/60"]')).not.toBeNull();
    expect(body().textContent).toContain('Gọi khách');

    await click(button('Chạy lại'));
    await waitFor(() => !!dialog());
    await click([...dialog()!.querySelectorAll('button')].find((b) => b.textContent?.trim() === 'Chạy lại'));
    // opens the new execution
    await waitFor(() => get.mock.calls.some(([p]) => p === 'workflow-executions/61'));
    expect(post).toHaveBeenCalledWith('workflow-executions/41/rerun', { reason: null });
  });

  it('shows the business error of a refused re-run', async () => {
    get.mockResolvedValue({ execution: exec(), logs: [], messages: [], context: null, results: [], reruns: [] });
    post.mockRejectedValueOnce(new ApiError(422, { title: 'x', status: 422, code: 'execution_rerun_already_succeeded' } as never));
    await render(<ExecutionDetailPage />, '/automation/executions/41', '/automation/executions/:id');
    await waitFor(() => !!button('Chạy lại'));
    await click(button('Chạy lại'));
    await click([...dialog()!.querySelectorAll('button')].find((b) => b.textContent?.trim() === 'Chạy lại'));
    await waitFor(() => body().textContent!.includes('Lần thực thi này đã được chạy lại thành công'));
  });
});
