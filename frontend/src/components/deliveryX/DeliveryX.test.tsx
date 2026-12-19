// @vitest-environment jsdom
import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '@/i18n';
import { ToastProvider } from '@/lib/toast';
import type { ProjectApproval } from '@/types/delivery';
import type { ProjectDocument, ProjectFolder } from '@/types/projectDocuments';

/** GET responses by exact path; anything else is a test failure. */
let routes: Record<string, unknown> = {};
const get = vi.fn((...args: unknown[]) => {
  const path = String(args[0]);
  return path in routes ? Promise.resolve(routes[path]) : Promise.reject(new Error(`unexpected GET ${path}`));
});
const post = vi.fn();
const put = vi.fn();
const del = vi.fn();
vi.mock('@/lib/api', async (orig) => ({
  ...(await orig<typeof import('@/lib/api')>()),
  api: {
    get: (...a: unknown[]) => get(...a), post: (...a: unknown[]) => post(...a), put: (...a: unknown[]) => put(...a), del: (...a: unknown[]) => del(...a),
    download: vi.fn().mockResolvedValue(undefined),
  },
}));
let perms = new Set<string>();
vi.mock('@/lib/auth', () => ({
  useAuth: () => ({ user: { id: 7, fullName: 'PM A' }, can: (p: string) => perms.has(p) }),
  useCan: () => (p: string) => perms.has(p),
}));
const { ApprovalsPanel } = await import('@/components/delivery/ApprovalsPanel');
const { approvalFileLabel } = await import('@/components/delivery/ApprovalExtras');
const { ProjectDocumentsPanel } = await import('@/components/delivery/ProjectDocumentsPanel');
const { buildFolderTree, folderAndDescendants, folderPath } = await import('@/components/delivery/ProjectDocumentFolders');
const { ContractAcceptanceCard } = await import('./ContractAcceptanceCard');
const { CustomerAddressesPanel, sortAddresses } = await import('./CustomerAddressesPanel');
const { default: SkillMatrixPage } = await import('@/pages/system/SkillMatrixPage');

(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;

let root: Root;
let host: HTMLDivElement;
const render = async (el: JSX.Element) => {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  await act(async () => { root.render(<MemoryRouter><QueryClientProvider client={qc}><ToastProvider>{el}</ToastProvider></QueryClientProvider></MemoryRouter>); });
};
const body = () => document.body;
const text = () => body().textContent ?? '';
const tick = async () => { await act(async () => { await new Promise((r) => setTimeout(r, 10)); }); };
const waitFor = async (check: () => boolean, ms = 2000) => {
  const end = Date.now() + ms;
  while (!check()) { if (Date.now() > end) throw new Error(`timed out; html: ${body().innerHTML.slice(0, 2000)}`); await tick(); }
};
const button = (label: string) => [...body().querySelectorAll('button')].find((b) => b.textContent?.trim() === label || b.getAttribute('aria-label') === label) as HTMLButtonElement | undefined;
const click = async (el: Element | undefined | null) => { if (!el) throw new Error('missing element'); await act(async () => { (el as HTMLElement).click(); }); };
const select = async (el: Element | null, value: string) => {
  const s = el as HTMLSelectElement;
  await act(async () => { Object.getOwnPropertyDescriptor(HTMLSelectElement.prototype, 'value')!.set!.call(s, value); s.dispatchEvent(new Event('change', { bubbles: true })); });
};
const type = async (el: Element | null, value: string) => {
  const i = el as HTMLInputElement;
  const proto = i instanceof HTMLTextAreaElement ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
  await act(async () => { Object.getOwnPropertyDescriptor(proto, 'value')!.set!.call(i, value); i.dispatchEvent(new Event('input', { bubbles: true })); });
};
const pickFile = async (el: Element | null, name: string) => {
  const input = el as HTMLInputElement;
  await act(async () => { Object.defineProperty(input, 'files', { value: [new File(['x'], name)], configurable: true }); input.dispatchEvent(new Event('change', { bubbles: true })); });
};

beforeEach(async () => {
  await i18n.changeLanguage('vi');
  routes = {};
  perms = new Set();
  host = document.createElement('div');
  document.body.appendChild(host);
  root = createRoot(host);
  get.mockClear(); post.mockReset(); put.mockReset(); del.mockReset();
});
afterEach(() => { act(() => root.unmount()); host.remove(); document.body.innerHTML = ''; });

const approval = (o: Partial<ProjectApproval> = {}): ProjectApproval => ({
  id: 1, approvalType: 'ACCEPTANCE', title: 'Nghiệm thu giai đoạn 1', status: 'PENDING', requestedAt: '2026-12-10T02:00:00Z', requestedByName: 'PM A',
  fileId: 30, fileVersionNo: 2, fileName: 'bien-ban.pdf', ...o,
});
const doc = (o: Partial<ProjectDocument> = {}): ProjectDocument => ({
  fileId: 10, projectId: 5, rootFileId: 10, fileName: 'brd.pdf', contentType: 'application/pdf', sizeBytes: 100, scanStatus: 'CLEAN', versionNo: 1,
  docType: 'BRD', phaseId: null, title: 'Tài liệu BRD', visibility: 'CUSTOMER', uploadedByCustomer: false, createdAt: '2026-12-10T02:00:00Z', ...o,
});
const folder = (o: Partial<ProjectFolder>): ProjectFolder => ({ id: 1, projectId: 5, parentId: null, name: 'A', depth: 1, sortOrder: 0, documentCount: 0, childCount: 0, ...o });

describe('helpers', () => {
  it('labels the approval file with its version', () => {
    expect(approvalFileLabel({ fileName: 'a.pdf', fileVersionNo: 3 })).toBe('a.pdf · v3');
    expect(approvalFileLabel({ fileName: null, fileVersionNo: null })).toBeNull();
  });
  it('builds the folder tree, its paths and sub-folder sets', () => {
    const list = [folder({ id: 1, name: 'B', sortOrder: 2 }), folder({ id: 2, name: 'A', sortOrder: 1 }), folder({ id: 3, name: 'C', parentId: 1, depth: 2 }), folder({ id: 4, name: 'D', parentId: 3, depth: 3 })];
    const tree = buildFolderTree(list);
    expect(tree.map((n) => n.name)).toEqual(['A', 'B']);
    expect(tree[1].children[0].children[0].name).toBe('D');
    expect(folderPath(list, 4)).toBe('B / C / D');
    expect([...folderAndDescendants(list, 1)].sort()).toEqual([1, 3, 4]);
  });
  it('sorts addresses by type with the default first', () => {
    const base = { customerId: 1, line1: 'x', createdAt: '', fullAddress: 'x' };
    const sorted = sortAddresses([
      { ...base, id: 1, addressType: 'SHIPPING', isDefault: true }, { ...base, id: 2, addressType: 'BILLING', isDefault: false },
      { ...base, id: 3, addressType: 'BILLING', isDefault: true }, { ...base, id: 4, addressType: 'HEADQUARTERS', isDefault: true },
    ]);
    expect(sorted.map((a) => a.id)).toEqual([4, 3, 2, 1]);
  });
});

describe('ApprovalsPanel (deliveryX)', () => {
  it('shows the file version, the history and reminds the customer', async () => {
    routes['projects/5/approvals/1/history'] = [
      { id: 1, approvalId: 1, approvalTitle: 'Nghiệm thu giai đoạn 1', eventType: 'REQUESTED', createdAt: '2026-12-10T02:00:00Z', actorName: 'PM A', actorIsCustomer: false, fileVersionNo: 2, fileName: 'bien-ban.pdf' },
      { id: 2, approvalId: 1, approvalTitle: 'Nghiệm thu giai đoạn 1', eventType: 'REMINDED', createdAt: '2026-12-11T02:00:00Z', actorName: 'PM A', actorIsCustomer: false },
    ];
    post.mockResolvedValue(undefined);
    await render(<ApprovalsPanel approvals={[approval()]} mode="staff" projectId={5} canManage invalidate={[['projects', 5]]} />);
    expect(body().querySelector('[data-testid="approval-file"]')?.textContent).toBe('bien-ban.pdf · v2');
    await click(button('Nhắc khách hàng'));
    await waitFor(() => post.mock.calls.length > 0);
    expect(post).toHaveBeenCalledWith('projects/5/approvals/1/remind', {});
    await click(button('Lịch sử'));
    await waitFor(() => !!body().querySelector('[data-testid="approval-history"]'));
    expect(text()).toContain('Gửi yêu cầu');
    expect(text()).toContain('Nhắc nhở');
    expect(text()).toContain('Tệp: bien-ban.pdf · v2');
  });

  it('re-sends a rejected request once, with a version picked from the project documents', async () => {
    routes['projects/5/documents'] = [doc({ fileId: 12, rootFileId: 10, versionNo: 2 })];
    routes['projects/5/documents/12/versions'] = [doc({ fileId: 12, rootFileId: 10, versionNo: 2 }), doc({ fileId: 10, versionNo: 1, visibility: 'INTERNAL' })];
    post.mockResolvedValue({ id: 2 });
    const rejected = approval({ status: 'REJECTED', responseNote: 'Sai số liệu' });
    await render(<ApprovalsPanel approvals={[rejected]} mode="staff" projectId={5} canManage invalidate={[['projects', 5]]} />);
    await click(button('Gửi lại'));
    expect(text()).toContain('Sai số liệu');
    await select(body().querySelector('#rr-source'), 'document');
    await waitFor(() => !!body().querySelector('#approval-doc option[value="10"]'));
    await select(body().querySelector('#approval-doc'), '10');
    await waitFor(() => !!body().querySelector('#approval-version option[value="12"]'));
    // a version not shared with the customer cannot be picked
    expect((body().querySelector('#approval-version option[value="10"]') as HTMLOptionElement).disabled).toBe(true);
    await select(body().querySelector('#approval-version'), '12');
    await click([...body().querySelectorAll('button')].find((b) => b.textContent === 'Gửi'));
    await waitFor(() => post.mock.calls.length > 0);
    expect(post).toHaveBeenCalledWith('projects/5/approvals/1/re-request', { title: 'Nghiệm thu giai đoạn 1', content: null, fileId: 12 });
  });

  it('hides re-send when the request was already re-sent, and staff actions on the portal', async () => {
    await render(<ApprovalsPanel approvals={[approval({ id: 2, previousApprovalId: 1 }), approval({ status: 'REJECTED' })]} mode="staff" projectId={5} canManage invalidate={[]} />);
    expect(button('Gửi lại')).toBeUndefined();
    await render(<ApprovalsPanel approvals={[approval()]} mode="portal" projectId={5} canRespond invalidate={[]} />);
    expect(button('Nhắc khách hàng')).toBeUndefined();
    expect(button('Lịch sử')).toBeDefined();
    expect(body().querySelector('[data-testid="approval-file"]')?.textContent).toBe('bien-ban.pdf · v2');
  });

  it('requests an approval for an existing document version', async () => {
    routes['projects/5/documents'] = [doc()];
    routes['projects/5/documents/10/versions'] = [doc()];
    post.mockResolvedValue({ id: 3 });
    await render(<ApprovalsPanel approvals={[]} mode="staff" projectId={5} canManage invalidate={[]} />);
    await click(button('Gửi yêu cầu phê duyệt') ?? [...body().querySelectorAll('button')].find((b) => b.textContent?.includes('phê duyệt')));
    await type(body().querySelectorAll('.fixed input:not([type=file])')[0], 'Xác nhận BRD');
    await waitFor(() => !!body().querySelector('#approval-doc option[value="10"]'));
    await select(body().querySelector('#approval-doc'), '10');
    await waitFor(() => !!body().querySelector('#approval-version option[value="10"]'));
    await select(body().querySelector('#approval-version'), '10');
    await click([...body().querySelectorAll('button')].find((b) => b.textContent === 'Gửi'));
    await waitFor(() => post.mock.calls.length > 0);
    expect(post.mock.calls[0][0]).toBe('projects/5/approvals');
    expect(post.mock.calls[0][1]).toMatchObject({ title: 'Xác nhận BRD', fileId: 10 });
  });
});

describe('ProjectDocumentsPanel folders and access', () => {
  it('filters by folder, creates a sub-folder and restricts a document', async () => {
    perms = new Set(['projects.view', 'projects.manage']);
    routes['projects/5/documents'] = [doc({ folderId: 2, folderName: 'Hợp đồng' }), doc({ fileId: 11, rootFileId: 11, title: 'Ghi chú họp tuần', docType: 'MEETING_MINUTES', folderId: null })];
    routes['projects/5/document-folders'] = [folder({ id: 1, name: 'Pháp lý', documentCount: 0, childCount: 1 }), folder({ id: 2, name: 'Hợp đồng', parentId: 1, depth: 2, documentCount: 1 })];
    routes['projects/5'] = { members: [{ userId: 8, fullName: 'Dev B', projectRole: 'DEVELOPER' }, { userId: 7, fullName: 'PM A', projectRole: 'PM' }] };
    post.mockResolvedValue({});
    put.mockResolvedValue(doc());
    await render(<ProjectDocumentsPanel projectId={5} phases={[]} projectManagerId={7} />);
    await waitFor(() => text().includes('Ghi chú họp tuần') && text().includes('Pháp lý'));
    await click(body().querySelector('[data-folder-id="1"]'));
    expect(text()).not.toContain('Ghi chú họp tuần');
    expect(text()).toContain('Tài liệu BRD');

    await click(button('Tạo thư mục con'));
    await type(body().querySelector('#folder-name'), 'Phụ lục');
    expect((body().querySelector('#folder-parent') as HTMLSelectElement).value).toBe('1');
    await click(button('Lưu'));
    await waitFor(() => post.mock.calls.length > 0);
    expect(post).toHaveBeenCalledWith('projects/5/document-folders', { name: 'Phụ lục', parentId: 1, sortOrder: 0 });

    await click(button('Phân quyền xem'));
    await waitFor(() => text().includes('Dev B'));
    expect(text()).not.toContain('PM A · ');
    const devBox = [...body().querySelectorAll('label')].find((l) => l.textContent?.startsWith('Dev B'))!.querySelector('input')!;
    await click(devBox);
    await click(button('Lưu'));
    await waitFor(() => put.mock.calls.length > 0);
    expect(put).toHaveBeenCalledWith('projects/5/documents/10/access', { roles: [], userIds: [8] });
  });
});

describe('ContractAcceptanceCard', () => {
  it('shows a portal acceptance with the approval and minutes version', async () => {
    routes['contracts/9/acceptance'] = {
      contractId: 9, contractCode: 'HD-9', contractStatus: 'IN_PROGRESS', accepted: true, acceptedAt: '2026-12-12T03:00:00Z', acceptedDate: '2026-12-12T00:00:00',
      source: 'PORTAL', acceptedByName: 'Khách A', approvalId: 4, approvalTitle: 'Nghiệm thu', projectId: 5, projectCode: 'PRJ-5', fileId: 30, fileName: 'bb.pdf', fileVersionNo: 2, canRecord: false,
    };
    await render(<ContractAcceptanceCard contractId={9} customerId={3} />);
    await waitFor(() => !!body().querySelector('[data-testid="contract-accepted"]'));
    expect(text()).toContain('Khách hàng xác nhận trên cổng');
    expect(text()).toContain('bb.pdf · v2');
    expect(body().querySelector('a[href="/projects/5?tab=approvals"]')?.textContent).toBe('PRJ-5 · Nghiệm thu');
    expect(button('Ghi nhận nghiệm thu')).toBeUndefined();
  });

  it('records a manual acceptance: signer and minutes file are required, the file is filed on the contract', async () => {
    perms = new Set(['contracts.update', 'contracts.acceptance']);
    routes['contracts/9/acceptance'] = { contractId: 9, contractCode: 'HD-9', contractStatus: 'SIGNED', accepted: false, canRecord: true, deploymentProjectId: null };
    post.mockImplementation((path: string) => Promise.resolve(path === 'files' ? { id: 77 } : {}));
    await render(<ContractAcceptanceCard contractId={9} customerId={3} />);
    await waitFor(() => !!body().querySelector('[data-testid="contract-not-accepted"]'));
    await click(button('Ghi nhận nghiệm thu'));
    await click(button('Lưu'));
    expect(post).not.toHaveBeenCalled();
    expect(text()).toContain('Nhập người ký hoặc chọn người liên hệ');
    await type(body().querySelector('#acc-signer'), 'Nguyễn Văn A');
    await pickFile(body().querySelector('#acc-file'), 'bien-ban.pdf');
    await click(button('Lưu'));
    await waitFor(() => post.mock.calls.length > 1);
    const fd = post.mock.calls[0][1] as FormData;
    expect(fd.get('entityType')).toBe('CONTRACT');
    expect(fd.get('entityId')).toBe('9');
    expect(post.mock.calls[1][0]).toBe('contracts/9/acceptance');
    expect(post.mock.calls[1][1]).toMatchObject({ acceptedByName: 'Nguyễn Văn A', fileId: 77, contactId: null });
  });

  it('is hidden for a draft contract', async () => {
    routes['contracts/9/acceptance'] = { contractId: 9, contractCode: 'HD-9', contractStatus: 'DRAFT', accepted: false, canRecord: false };
    await render(<ContractAcceptanceCard contractId={9} customerId={3} />);
    await tick(); await tick();
    expect(text()).not.toContain('Nghiệm thu hợp đồng');
  });
});

describe('CustomerAddressesPanel', () => {
  it('lists addresses and adds a default billing address', async () => {
    perms = new Set(['customers.view', 'customers.update']);
    routes['customers/3/addresses'] = [
      { id: 1, customerId: 3, addressType: 'HEADQUARTERS', line1: '1 Lê Lợi', province: 'TP HCM', isDefault: true, createdAt: '', fullAddress: '1 Lê Lợi, TP HCM' },
    ];
    post.mockResolvedValue({});
    await render(<CustomerAddressesPanel customerId={3} />);
    await waitFor(() => text().includes('1 Lê Lợi, TP HCM'));
    expect(text()).toContain('Trụ sở');
    expect(text()).toContain('Mặc định');
    await click(button('Thêm địa chỉ'));
    await click(button('Lưu'));
    expect(post).not.toHaveBeenCalled();
    await type(body().querySelector('#addr-line1'), '2 Hai Bà Trưng');
    await type(body().querySelector('#addr-province'), 'Hà Nội');
    await click(button('Lưu'));
    await waitFor(() => post.mock.calls.length > 0);
    expect(post.mock.calls[0][0]).toBe('customers/3/addresses');
    expect(post.mock.calls[0][1]).toMatchObject({ addressType: 'BILLING', line1: '2 Hai Bà Trưng', province: 'Hà Nội', isDefault: true, label: null });
  });
});

describe('SkillMatrixPage', () => {
  const skill = (code: string, name: string) => ({ code, name, skillGroup: 'PRODUCT', productLine: 'HRONLINE', isActive: true, sortOrder: 0, holderCount: 1 });
  const matrix = {
    skills: [skill('HRM', 'HRM'), skill('PAYROLL', 'Tính lương')],
    people: [{ userId: 8, fullName: 'Dev B', title: 'Tư vấn', departmentId: 2, departmentName: 'Triển khai', skills: [{ skillCode: 'HRM', level: 4 }] }],
  };

  it('shows people × skills and edits a level in place', async () => {
    perms = new Set(['skills.view', 'skills.manage']);
    routes['skills/catalog'] = matrix.skills;
    routes['skills/matrix'] = matrix;
    put.mockResolvedValue({ skillCode: 'PAYROLL', level: 3 });
    await render(<SkillMatrixPage />);
    await waitFor(() => !!body().querySelector('[data-testid="skill-matrix"]'));
    expect(body().querySelector('[data-cell="8-HRM"]')?.textContent).toBe('4');
    expect(text()).toContain('Triển khai');
    await click(body().querySelector('[data-cell="8-PAYROLL"]'));
    await select(body().querySelector('select[aria-label^="Dev B · Tính lương"]'), '3');
    await waitFor(() => put.mock.calls.length > 0);
    expect(put).toHaveBeenCalledWith('skills/matrix/8/PAYROLL', { level: 3, yearsOfExperience: null, note: null });
    await select(body().querySelector('select[aria-label="Dòng sản phẩm"]'), 'HRONLINE');
    await waitFor(() => get.mock.calls.some(([, q]) => (q as { productLine?: string } | undefined)?.productLine === 'HRONLINE'));
  });

  it('is read-only without skills.manage and denied without skills.view', async () => {
    perms = new Set(['skills.view']);
    routes['skills/catalog'] = matrix.skills;
    routes['skills/matrix'] = matrix;
    await render(<SkillMatrixPage />);
    await waitFor(() => !!body().querySelector('[data-testid="skill-matrix"]'));
    expect(body().querySelector('button[data-cell]')).toBeNull();
    perms = new Set();
    await render(<SkillMatrixPage />);
    expect(body().querySelector('[data-testid="skill-matrix"]')).toBeNull();
  });
});
