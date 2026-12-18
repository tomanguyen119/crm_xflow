// @vitest-environment jsdom
import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '@/i18n';
import { ApiError } from '@/lib/api';
import { ToastProvider } from '@/lib/toast';
import { checklistError, parseChecklist, parseIds, serializeChecklist, validateTemplate, idsToCsv, teamMembers } from '@/lib/projectTasks';
import type { ProjectMember, ProjectTask, StaffSuggestion } from '@/types/delivery';

const get = vi.fn();
const post = vi.fn();
const put = vi.fn();
const del = vi.fn();
vi.mock('@/lib/api', async (orig) => ({
  ...(await orig<typeof import('@/lib/api')>()),
  api: { get: (...a: unknown[]) => get(...a), post: (...a: unknown[]) => post(...a), put: (...a: unknown[]) => put(...a), del: (...a: unknown[]) => del(...a) },
}));
let perms = new Set<string>(['projects.view', 'projects.manage', 'projects.tasks.update', 'projects.templates.manage', 'users.view']);
vi.mock('@/lib/auth', () => ({
  useAuth: () => ({ user: { id: 1, fullName: 'PM A' }, can: (p: string) => perms.has(p) }),
  useCan: () => (p: string) => perms.has(p),
}));
const { TaskDialog, ProgressDialog } = await import('./ProjectTaskDialogs');
const { TaskHistoryDialog } = await import('./ProjectTaskExtras');
const { default: ChecklistTemplatesPage } = await import('./ChecklistTemplatesPage');

(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;

const members: ProjectMember[] = [
  { userId: 1, fullName: 'PM A', projectRole: 'PM', allocationPercent: 100 },
  { userId: 2, fullName: 'Tư vấn B', projectRole: 'CONSULTANT', allocationPercent: 50 },
  { userId: 3, fullName: 'Lập trình C', projectRole: 'DEVELOPER', allocationPercent: 100 },
  { userId: 9, fullName: 'Khách D', projectRole: 'CUSTOMER', allocationPercent: 0 },
];
const task = (o: Partial<ProjectTask> = {}): ProjectTask => ({
  id: 41, projectId: 5, title: 'Khảo sát quy trình', sortOrder: 1, priority: 'MEDIUM', status: 'TODO', progressPercent: 0, isMilestone: false, isCustomerVisible: true,
  requiresCustomerApproval: false, skillCode: 'HRM', assigneeUserId: 2, approverUserId: null, collaboratorIdsCsv: '3',
  checklistJson: '[{"text":"Chuẩn bị tài liệu","done":false}]', rowVersion: 'AAA=', ...o,
});
const users = [{ id: 1, fullName: 'PM A' }, { id: 2, fullName: 'Tư vấn B' }, { id: 3, fullName: 'Lập trình C' }, { id: 7, fullName: 'Chuyên gia E' }];
const suggestion = (o: Partial<StaffSuggestion>): StaffSuggestion => ({
  userId: 7, fullName: 'Chuyên gia E', skillCode: 'HRM', skillLevel: 4, openTasks: 2, activeProjects: 1, score: 80, reason: '', overdueTasks: 1, allocationPercent: 120,
  productLineLevel: 5, isProjectMember: false, productLine: 'HRONLINE', ...o,
});

let root: Root;
let host: HTMLDivElement;
const render = async (el: JSX.Element) => {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  await act(async () => {
    root.render(
      <QueryClientProvider client={qc}><ToastProvider>
        <MemoryRouter future={{ v7_startTransition: true, v7_relativeSplatPath: true }}><Routes><Route path="/" element={el} /></Routes></MemoryRouter>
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
const dialogs = () => [...body().querySelectorAll('[role="dialog"]')] as HTMLElement[];
const lastDialog = () => dialogs()[dialogs().length - 1];
const button = (text: string, scope: ParentNode = body()) => [...scope.querySelectorAll('button')].find((b) => b.textContent?.trim() === text) as HTMLButtonElement | undefined;
const click = async (el: Element | undefined | null) => { if (!el) throw new Error('missing element'); await act(async () => { (el as HTMLElement).click(); }); };
const setValue = async (el: HTMLInputElement | HTMLTextAreaElement, value: string) => {
  const proto = el instanceof HTMLTextAreaElement ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
  await act(async () => { Object.getOwnPropertyDescriptor(proto, 'value')!.set!.call(el, value); el.dispatchEvent(new Event('input', { bubbles: true })); });
};
const setSelect = async (el: HTMLSelectElement, value: string) => {
  await act(async () => { Object.getOwnPropertyDescriptor(HTMLSelectElement.prototype, 'value')!.set!.call(el, value); el.dispatchEvent(new Event('change', { bubbles: true })); });
};
const fieldControl = <T extends Element>(labelText: string, selector = 'select, input, textarea') => {
  const label = [...body().querySelectorAll('label')].find((l) => l.textContent?.replace('*', '').trim() === labelText);
  if (!label) throw new Error(`no field ${labelText}`);
  return label.parentElement!.querySelector(selector) as unknown as T;
};
const checkboxByLabel = (text: string, scope: ParentNode = body()) =>
  [...scope.querySelectorAll('label')].find((l) => l.textContent?.trim() === text)?.querySelector('input[type="checkbox"]') as HTMLInputElement | undefined;

beforeEach(async () => {
  await i18n.changeLanguage('vi');
  perms = new Set(['projects.view', 'projects.manage', 'projects.tasks.update', 'projects.templates.manage', 'users.view']);
  host = document.createElement('div');
  document.body.appendChild(host);
  root = createRoot(host);
  get.mockReset(); post.mockReset(); put.mockReset(); del.mockReset();
});
afterEach(() => { act(() => root.unmount()); host.remove(); document.body.innerHTML = ''; });

describe('project task helpers', () => {
  it('parses, serializes and validates checklists and id lists', () => {
    expect(parseChecklist('[{"text":"A","done":true},{"text":"  "},{"text":"B"}]')).toEqual([{ text: 'A', done: true }, { text: 'B', done: false }]);
    expect(parseChecklist('nope')).toEqual([]);
    expect(parseChecklist('{"text":"A"}')).toEqual([]);
    expect(serializeChecklist([{ text: ' A ', done: false }, { text: '', done: true }])).toBe('[{"text":"A","done":false}]');
    expect(serializeChecklist([])).toBeNull();
    expect(checklistError([{ text: '', done: false }])).toBe('projectTasks.checklistEmptyItem');
    expect(checklistError([{ text: 'x'.repeat(501), done: false }])).toBe('projectTasks.checklistTooLong');
    expect(checklistError(Array.from({ length: 101 }, () => ({ text: 'a', done: false })))).toBe('projectTasks.checklistTooMany');
    expect(parseIds(' 3, 5,abc,3,-1')).toEqual([3, 5]);
    expect(idsToCsv([])).toBeNull();
    expect(teamMembers(members).map((m) => m.userId)).toEqual([1, 2, 3]);
  });

  it('validates a checklist template like the server', () => {
    const item = { phaseCode: 'SURVEY', title: 'Khảo sát', durationDays: 2, isMilestone: false, requiresCustomerApproval: false, isCustomerVisible: true };
    expect(validateTemplate({ code: 'HR_STD', name: 'HR', productLine: 'HRONLINE', items: [item] }, true)).toEqual({});
    const e = validateTemplate({ code: 'bad code', name: '', productLine: '', items: [{ ...item, title: '' }, { ...item, durationDays: 0 }, { ...item, requiresCustomerApproval: true }] }, true);
    expect(e.code).toBe('projectTasks.tplCodeInvalid');
    expect(e.name).toBe('projectTasks.tplNameRequired');
    expect(e.productLine).toBe('validation.required');
    expect(e.itemErrors).toEqual({ 0: 'projectTasks.tplItemTitle', 1: 'projectTasks.tplItemDuration', 2: 'projectTasks.tplItemApproval' });
    expect(validateTemplate({ code: 'x', name: 'n', productLine: 'CUSTOM', items: [] }, false).items).toBe('projectTasks.tplItemsRequired');
  });
});

describe('TaskDialog', () => {
  it('edits approver, collaborators (team only) and the checklist, and sends them to the API', async () => {
    get.mockImplementation((path: string) => (path === 'users' ? Promise.resolve(users) : Promise.resolve([])));
    put.mockResolvedValue(undefined);
    const onClose = vi.fn();
    await render(<TaskDialog open onClose={onClose} projectId={5} task={task()} phases={[]} tasks={[task()]} invalidate={[['projects']]} members={members} />);
    await waitFor(() => !!body().querySelector('[data-testid="checklist-editor"]'));
    // approver picker lists team members only (not the customer's people)
    const approver = fieldControl<HTMLSelectElement>('Người phê duyệt');
    expect([...approver.options].map((o) => o.textContent)).toEqual(['— Không chọn —', 'PM A', 'Tư vấn B', 'Lập trình C']);
    await setSelect(approver, '3');
    // collaborators: the assignee (2) is not offered, the existing collaborator (3) is ticked
    const group = body().querySelector('[role="group"]')!;
    expect(group.textContent).not.toContain('Tư vấn B');
    expect(group.textContent).not.toContain('Khách D');
    expect(checkboxByLabel('Lập trình C', group)!.checked).toBe(true);
    await click(checkboxByLabel('PM A', group));
    // checklist: tick the existing item and add one
    await click(body().querySelector('[data-testid="checklist-editor"] input[type="checkbox"]'));
    await setValue(body().querySelector('input[aria-label="Thêm mục mới…"]') as HTMLInputElement, 'Gửi khách duyệt');
    await click(button('Thêm'));
    expect(body().textContent).toContain('Đã xong 1/2 mục');
    await click(button('Lưu'));
    await waitFor(() => put.mock.calls.length === 1);
    const [path, sent] = put.mock.calls[0];
    expect(path).toBe('projects/5/tasks/41');
    expect(sent).toMatchObject({
      approverUserId: 3, collaboratorIdsCsv: '3,1', rowVersion: 'AAA=',
      checklistJson: '[{"text":"Chuẩn bị tài liệu","done":true},{"text":"Gửi khách duyệt","done":false}]',
    });
    await waitFor(() => onClose.mock.calls.length === 1);
  });

  it('suggests an assignee for the task skill with the project product line and workload', async () => {
    get.mockImplementation((path: string) => {
      if (path === 'users') return Promise.resolve(users);
      if (path === 'projects/staff-suggestions') return Promise.resolve([suggestion({}), suggestion({ userId: 3, fullName: 'Lập trình C', isProjectMember: true, productLineLevel: 0, overdueTasks: 0, allocationPercent: 100, score: 60 })]);
      return Promise.resolve([]);
    });
    post.mockResolvedValue({ id: 50 });
    await render(<TaskDialog open onClose={() => undefined} projectId={5} task={null} phases={[]} tasks={[]} invalidate={[['projects']]} members={members} />);
    await waitFor(() => !!button('Gợi ý'));
    expect(button('Gợi ý')!.disabled).toBe(true);
    await setValue(fieldControl<HTMLInputElement>('Tên công việc'), 'Cấu hình lương');
    await setValue(fieldControl<HTMLInputElement>('Kỹ năng', 'input'), 'payroll');
    await click(button('Gợi ý'));
    await waitFor(() => lastDialog().textContent!.includes('Chuyên gia E'));
    expect(get).toHaveBeenCalledWith('projects/staff-suggestions', { skillCode: 'PAYROLL', minLevel: 1, projectId: 5, productLineOnly: false }, expect.anything());
    const sugg = lastDialog();
    expect(sugg.textContent).toContain('HrOnline');
    expect(sugg.textContent).toContain('1 trễ hạn');
    expect(sugg.textContent).toContain('120%');
    expect(sugg.textContent).toContain('Trong dự án');
    await click(checkboxByLabel('Chỉ người có kỹ năng dòng sản phẩm của dự án', sugg));
    await waitFor(() => get.mock.calls.some((c) => c[0] === 'projects/staff-suggestions' && (c[1] as { productLineOnly: boolean }).productLineOnly));
    await waitFor(() => !!button('Chọn', lastDialog()));
    await click(button('Chọn', lastDialog()));
    await waitFor(() => dialogs().length === 1);
    expect(fieldControl<HTMLSelectElement>('Người thực hiện').value).toBe('7');
    await click(button('Lưu'));
    await waitFor(() => post.mock.calls.length === 1);
    expect(post.mock.calls[0][1]).toMatchObject({ title: 'Cấu hình lương', skillCode: 'PAYROLL', assigneeUserId: 7, checklistJson: null, collaboratorIdsCsv: null });
  });

  it('shows server field errors for approver / collaborators', async () => {
    get.mockImplementation((path: string) => (path === 'users' ? Promise.resolve(users) : Promise.resolve([])));
    put.mockRejectedValueOnce(new ApiError(400, { title: 'Validation', status: 400, code: 'validation_failed',
      errors: { ApproverUserId: ['The approver must be an active staff member of this project.'] } } as never));
    await render(<TaskDialog open onClose={() => undefined} projectId={5} task={task({ approverUserId: 77 })} phases={[]} tasks={[]} invalidate={[['projects']]} members={members} />);
    await waitFor(() => !!button('Lưu'));
    expect([...fieldControl<HTMLSelectElement>('Người phê duyệt').options].map((o) => o.textContent)).toContain('Người dùng #77 (không còn trong dự án)');
    await click(button('Lưu'));
    await waitFor(() => body().textContent!.includes('The approver must be an active staff member of this project.'));
  });

  it('shows the change history with readable field names and values', async () => {
    get.mockImplementation((path: string) => {
      if (path === 'projects/5/tasks/41/history') return Promise.resolve([
        { id: 3, action: 'PROGRESS', field: 'status', oldValue: 'TODO', newValue: 'IN_PROGRESS', changedByName: 'Tư vấn B', changedAt: '2026-12-18T03:00:00Z' },
        { id: 2, action: 'UPDATE', field: 'dueDate', oldValue: '2026-12-20', newValue: '2026-12-24', changedByName: 'PM A', changedAt: '2026-12-17T03:00:00Z' },
        { id: 1, action: 'CREATE', field: null, newValue: 'Khảo sát quy trình', changedByName: 'PM A', changedAt: '2026-12-16T03:00:00Z' },
      ]);
      return Promise.resolve(path === 'users' ? users : []);
    });
    await render(<TaskDialog open onClose={() => undefined} projectId={5} task={task()} phases={[]} tasks={[]} invalidate={[['projects']]} members={members} />);
    await waitFor(() => !!button('Lịch sử thay đổi'));
    await click(button('Lịch sử thay đổi'));
    await waitFor(() => !!body().querySelector('[data-testid="task-history"]'));
    const text = body().querySelector('[data-testid="task-history"]')!.textContent!;
    expect(text).toContain('Trạng thái: Chưa bắt đầu → Đang thực hiện');
    expect(text).toContain('Hạn hoàn thành: 20/12/2026 → 24/12/2026');
    expect(text).toContain('tạo công việc');
    expect(text).toContain('Tư vấn B');
  });
});

describe('ProgressDialog and history dialog', () => {
  it('lets the assignee tick checklist items only', async () => {
    post.mockResolvedValue(undefined);
    await render(<ProgressDialog task={task({ checklistJson: '[{"text":"A","done":false},{"text":"B","done":true}]' })} onClose={() => undefined} projectId={5} invalidate={[['projects']]} />);
    await waitFor(() => !!body().querySelector('[data-testid="checklist-editor"]'));
    expect(body().querySelector('[data-testid="checklist-editor"] input:not([type="checkbox"])')).toBeNull();
    await click(body().querySelector('input[aria-label="A"]'));
    await click(button('Lưu'));
    await waitFor(() => post.mock.calls.length === 1);
    expect(post.mock.calls[0]).toEqual(['projects/5/tasks/41/progress', { status: 'TODO', progressPercent: 0, checklistJson: '[{"text":"A","done":true},{"text":"B","done":true}]' }]);
  });

  it('opens the history of a task for any project viewer', async () => {
    perms = new Set(['projects.view']);
    get.mockResolvedValue([]);
    await render(<TaskHistoryDialog projectId={5} task={{ id: 41, title: 'Khảo sát' }} onClose={() => undefined} />);
    await waitFor(() => body().textContent!.includes('Chưa có thay đổi nào được ghi nhận.'));
    expect(get).toHaveBeenCalledWith('projects/5/tasks/41/history', undefined, expect.anything());
  });
});

describe('ChecklistTemplatesPage', () => {
  const list = [{ id: 1, code: 'HRONLINE_STD', name: 'Triển khai HrOnline', productLine: 'HRONLINE', isActive: true, itemsJson: '[{"Id":1},{"Id":2}]' }];

  it('lists templates, creates one with items and refuses a duplicate code client-side', async () => {
    get.mockResolvedValue(list);
    post.mockResolvedValue({ id: 2 });
    await render(<ChecklistTemplatesPage />);
    await waitFor(() => body().textContent!.includes('Triển khai HrOnline'));
    expect(get).toHaveBeenCalledWith('projects/checklist-templates');
    expect(body().textContent).toContain('Đang dùng');
    await click(button('Tạo mẫu checklist'));
    await waitFor(() => !!lastDialog());
    await setValue(fieldControl<HTMLInputElement>('Mã mẫu'), 'hronline_std');
    await setValue(fieldControl<HTMLInputElement>('Tên'), 'Mẫu rút gọn');
    await setSelect(fieldControl<HTMLSelectElement>('Dòng sản phẩm'), 'CUSTOM');
    await click(button('Lưu', lastDialog()));
    await waitFor(() => lastDialog().textContent!.includes('Mã mẫu này đã tồn tại.'));
    expect(lastDialog().textContent).toContain('Nhập tên hạng mục');
    expect(post).not.toHaveBeenCalled();

    await setValue(fieldControl<HTMLInputElement>('Mã mẫu'), 'custom_lite');
    const row = lastDialog().querySelector('[data-testid="template-item"]')!;
    await setValue(row.querySelector('input[aria-label="Tên công việc"]') as HTMLInputElement, 'Khảo sát');
    await setValue(row.querySelector('input[aria-label="Kỹ năng"]') as HTMLInputElement, 'hrm');
    await click(button('Thêm hạng mục', lastDialog()));
    const second = lastDialog().querySelectorAll('[data-testid="template-item"]')[1];
    await setSelect(second.querySelector('select[aria-label="Giai đoạn"]') as HTMLSelectElement, 'GO_LIVE');
    await setValue(second.querySelector('input[aria-label="Tên công việc"]') as HTMLInputElement, 'Go-live');
    await click(checkboxByLabel('Cần khách hàng phê duyệt', second));
    await click(button('Lưu', lastDialog()));
    expect(post).not.toHaveBeenCalled(); // approval type still missing
    await setSelect(second.querySelector('select[aria-label="Loại phê duyệt"]') as HTMLSelectElement, 'ACCEPTANCE');
    await click(button('Lưu', lastDialog()));
    await waitFor(() => post.mock.calls.length === 1);
    expect(post.mock.calls[0][0]).toBe('projects/checklist-templates');
    expect(post.mock.calls[0][1]).toMatchObject({
      code: 'CUSTOM_LITE', name: 'Mẫu rút gọn', productLine: 'CUSTOM', isActive: true,
      items: [
        { phaseCode: 'SURVEY', title: 'Khảo sát', skillCode: 'HRM', durationDays: 1, requiresCustomerApproval: false, approvalType: null },
        { phaseCode: 'GO_LIVE', title: 'Go-live', requiresCustomerApproval: true, approvalType: 'ACCEPTANCE', isCustomerVisible: true },
      ],
    });
  });

  it('edits an existing template through PUT and deactivates with DELETE', async () => {
    get.mockImplementation((path: string) => (path === 'projects/checklist-templates/1'
      ? Promise.resolve({ id: 1, code: 'HRONLINE_STD', name: 'Triển khai HrOnline', productLine: 'HRONLINE', isActive: true,
        items: [{ id: 10, sortOrder: 1, phaseCode: 'SURVEY', title: 'Khảo sát', skillCode: 'HRM', durationDays: 2, isMilestone: false, requiresCustomerApproval: false, approvalType: null, isCustomerVisible: true }] })
      : Promise.resolve(list)));
    put.mockResolvedValue({});
    del.mockResolvedValue(undefined);
    await render(<ChecklistTemplatesPage />);
    await waitFor(() => body().textContent!.includes('Triển khai HrOnline'));
    await click(body().querySelector('button[aria-label="Sửa"]'));
    await waitFor(() => !!lastDialog()?.querySelector('[data-testid="template-item"]'));
    expect(fieldControl<HTMLInputElement>('Mã mẫu').disabled).toBe(true);
    await setValue(fieldControl<HTMLInputElement>('Tên'), 'HrOnline v2');
    await click(checkboxByLabel('Đang sử dụng cho dự án mới', lastDialog()));
    await click(button('Lưu', lastDialog()));
    await waitFor(() => put.mock.calls.length === 1);
    expect(put.mock.calls[0][0]).toBe('projects/checklist-templates/1');
    expect(put.mock.calls[0][1]).toMatchObject({ name: 'HrOnline v2', productLine: 'HRONLINE', isActive: false, items: [{ title: 'Khảo sát', durationDays: 2, skillCode: 'HRM' }] });
    expect(put.mock.calls[0][1]).not.toHaveProperty('code');

    await click(body().querySelector('button[aria-label="Ngừng sử dụng"]'));
    await waitFor(() => !!button('Ngừng sử dụng', lastDialog()));
    await click(button('Ngừng sử dụng', lastDialog()));
    await waitFor(() => del.mock.calls.length === 1);
    expect(del.mock.calls[0][0]).toBe('projects/checklist-templates/1');
  });
});
