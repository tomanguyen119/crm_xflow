// @vitest-environment jsdom
import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '@/i18n';
import { ToastProvider } from '@/lib/toast';
import type { PortalDocument, ProjectDocument } from '@/types/projectDocuments';

const get = vi.fn();
const post = vi.fn();
const put = vi.fn();
const del = vi.fn();
const download = vi.fn();
vi.mock('@/lib/api', async (orig) => ({
  ...(await orig<typeof import('@/lib/api')>()),
  api: {
    // folders are covered by DeliveryX.test.tsx; here the project has none
    get: (...a: unknown[]) => (String(a[0]).endsWith('/document-folders') ? Promise.resolve([]) : get(...a)), post: (...a: unknown[]) => post(...a), put: (...a: unknown[]) => put(...a), del: (...a: unknown[]) => del(...a),
    download: (...a: unknown[]) => download(...a),
  },
}));
let perms = new Set<string>(['projects.view', 'projects.manage']);
vi.mock('@/lib/auth', () => ({
  useAuth: () => ({ user: { id: 7, fullName: 'PM A' }, can: (p: string) => perms.has(p) }),
  useCan: () => (p: string) => perms.has(p),
}));
const { ProjectDocumentsPanel, groupDocuments } = await import('./ProjectDocumentsPanel');
const { PortalDocumentsPanel } = await import('./PortalDocumentsPanel');

(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;

const phases = [{ id: 2, name: 'Khảo sát', sortOrder: 2 }, { id: 1, name: 'Khởi động', sortOrder: 1 }];
const doc = (o: Partial<ProjectDocument> = {}): ProjectDocument => ({
  fileId: 10, projectId: 5, rootFileId: 10, fileName: 'hop-dong.pdf', contentType: 'application/pdf', sizeBytes: 2048, scanStatus: 'CLEAN', versionNo: 1,
  docType: 'CONTRACT', phaseId: 1, phaseName: 'Khởi động', phaseSortOrder: 1, title: 'Hợp đồng triển khai', visibility: 'INTERNAL', uploadedByCustomer: false,
  createdAt: '2026-12-10T02:00:00Z', createdByName: 'PM A', rowVersion: 'AAAAAAAAB9E=', ...o,
});

let root: Root;
let host: HTMLDivElement;
const render = async (el: JSX.Element) => {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  await act(async () => { root.render(<QueryClientProvider client={qc}><ToastProvider>{el}</ToastProvider></QueryClientProvider>); });
};
const body = () => document.body;
const tick = async () => { await act(async () => { await new Promise((r) => setTimeout(r, 10)); }); };
const waitFor = async (check: () => boolean, ms = 2000) => {
  const end = Date.now() + ms;
  while (!check()) { if (Date.now() > end) throw new Error(`timed out; html: ${body().innerHTML.slice(0, 1500)}`); await tick(); }
};
const button = (text: string) => [...body().querySelectorAll('button')].find((b) => b.textContent?.trim() === text) as HTMLButtonElement | undefined;
const click = async (el: Element | undefined | null) => { if (!el) throw new Error('missing element'); await act(async () => { (el as HTMLElement).click(); }); };
const switches = () => [...body().querySelectorAll('button[role="switch"]')] as HTMLButtonElement[];
const select = async (el: HTMLSelectElement, value: string) => {
  await act(async () => { Object.getOwnPropertyDescriptor(HTMLSelectElement.prototype, 'value')!.set!.call(el, value); el.dispatchEvent(new Event('change', { bubbles: true })); });
};

beforeEach(async () => {
  await i18n.changeLanguage('vi');
  perms = new Set(['projects.view', 'projects.manage']);
  host = document.createElement('div');
  document.body.appendChild(host);
  root = createRoot(host);
  get.mockReset(); post.mockReset(); put.mockReset(); del.mockReset(); download.mockReset();
  download.mockResolvedValue(undefined);
});
afterEach(() => { act(() => root.unmount()); host.remove(); document.body.innerHTML = ''; });

describe('groupDocuments', () => {
  it('files documents by phase order, then fixed type order, with no-phase and unclassified folders last', () => {
    const folders = groupDocuments([
      doc({ fileId: 1, docType: 'BRD', phaseId: 2 }), doc({ fileId: 2, docType: 'CONTRACT', phaseId: 2 }), doc({ fileId: 3, docType: 'APPENDIX', phaseId: 1 }),
      doc({ fileId: 4, docType: 'OTHER', phaseId: null }), doc({ fileId: 5, docType: null, phaseId: null }),
    ], phases);
    expect(folders.map((f) => f.key)).toEqual(['phase-1', 'phase-2', 'no-phase', 'unclassified']);
    expect(folders[1].types.map((g) => g.docType)).toEqual(['CONTRACT', 'BRD']);
    expect(folders[3].unclassified).toBe(true);
  });
});

describe('ProjectDocumentsPanel', () => {
  it('shows the folder view and only lets CLEAN documents be shared', async () => {
    get.mockResolvedValue([
      doc(), doc({ fileId: 11, docType: 'SURVEY', phaseId: 2, scanStatus: 'PENDING', title: null, fileName: 'khao-sat.docx' }),
      doc({ fileId: 12, docType: null, phaseId: null, fileName: 'du-lieu.csv', uploadedByCustomer: true, visibility: 'CUSTOMER', title: null }),
    ]);
    post.mockResolvedValue(doc({ visibility: 'CUSTOMER' }));
    await render(<ProjectDocumentsPanel projectId={5} phases={phases} projectManagerId={7} />);
    await waitFor(() => body().textContent!.includes('Hợp đồng triển khai'));
    expect(get).toHaveBeenCalledWith('projects/5/documents');
    const folders = [...body().querySelectorAll('section[data-folder]')].map((s) => s.getAttribute('data-folder'));
    expect(folders).toEqual(['phase-1', 'phase-2', 'unclassified']);
    expect(body().textContent).toContain('Khảo sát');
    expect(body().textContent).toContain('Chưa phân loại');
    expect(body().textContent).toContain('Khách hàng tải lên');

    const [contractSwitch, surveySwitch] = switches();
    expect(switches()).toHaveLength(2);
    expect(surveySwitch.disabled).toBe(true);
    await click(contractSwitch);
    await waitFor(() => post.mock.calls.length > 0);
    expect(post).toHaveBeenCalledWith('projects/5/documents/10/share', { shared: true, rowVersion: 'AAAAAAAAB9E=' });
  });

  it('filters by type', async () => {
    get.mockResolvedValue([doc(), doc({ fileId: 11, docType: 'SURVEY', phaseId: 2, title: 'Phiếu khảo sát' })]);
    await render(<ProjectDocumentsPanel projectId={5} phases={phases} projectManagerId={7} />);
    await waitFor(() => body().textContent!.includes('Phiếu khảo sát'));
    await select(body().querySelector('select[aria-label="Loại tài liệu"]') as HTMLSelectElement, 'SURVEY');
    expect(body().textContent).not.toContain('Hợp đồng triển khai');
    expect(body().textContent).toContain('Phiếu khảo sát');
  });

  it('uploads a document with its type and phase', async () => {
    get.mockResolvedValue([]);
    post.mockResolvedValue(doc());
    await render(<ProjectDocumentsPanel projectId={5} phases={phases} projectManagerId={7} />);
    await waitFor(() => body().textContent!.includes('Chưa có tài liệu nào'));
    await click(button('Tải tài liệu lên'));
    const file = new File(['abc'], 'brd.docx');
    const input = body().querySelector('#doc-file') as HTMLInputElement;
    await act(async () => { Object.defineProperty(input, 'files', { value: [file] }); input.dispatchEvent(new Event('change', { bubbles: true })); });
    await select(body().querySelector('#doc-type') as HTMLSelectElement, 'BRD');
    await select(body().querySelector('#doc-phase') as HTMLSelectElement, '2');
    await click(button('Lưu'));
    await waitFor(() => post.mock.calls.length > 0);
    const [path, fd] = post.mock.calls[0] as [string, FormData];
    expect(path).toBe('projects/5/documents');
    expect(fd.get('docType')).toBe('BRD');
    expect(fd.get('phaseId')).toBe('2');
    expect((fd.get('file') as File).name).toBe('brd.docx');
  });

  it('a project member without manage rights only reads', async () => {
    perms = new Set(['projects.view']);
    get.mockResolvedValue([doc()]);
    await render(<ProjectDocumentsPanel projectId={5} phases={phases} projectManagerId={99} />);
    await waitFor(() => body().textContent!.includes('Hợp đồng triển khai'));
    expect(switches()).toHaveLength(0);
    expect(button('Tải tài liệu lên')).toBeUndefined();
    expect(body().textContent).toContain('Nội bộ');
  });

  it('the project manager without projects.manage can share but not upload', async () => {
    perms = new Set(['projects.view']);
    get.mockResolvedValue([doc()]);
    await render(<ProjectDocumentsPanel projectId={5} phases={phases} projectManagerId={7} />);
    await waitFor(() => body().textContent!.includes('Hợp đồng triển khai'));
    expect(switches()).toHaveLength(1);
    expect(button('Tải tài liệu lên')).toBeUndefined();
  });
});

describe('PortalDocumentsPanel', () => {
  const shared = (o: Partial<PortalDocument> = {}): PortalDocument => ({
    fileId: 20, fileName: 'huong-dan.pdf', contentType: 'application/pdf', sizeBytes: 4096, versionNo: 2, docType: 'USER_GUIDE', phaseId: 2, phaseName: 'Khảo sát',
    phaseSortOrder: 2, title: 'Hướng dẫn sử dụng HrOnline', sharedAt: '2026-12-12T03:00:00Z', createdAt: '2026-12-11T03:00:00Z', ...o,
  });

  it('lists shared documents by phase and downloads through the secured file API', async () => {
    get.mockResolvedValue([shared()]);
    await render(<PortalDocumentsPanel projectId={5} phases={phases} />);
    await waitFor(() => body().textContent!.includes('Hướng dẫn sử dụng HrOnline'));
    expect(get).toHaveBeenCalledWith('portal/projects/5/documents');
    expect(body().textContent).toContain('v2');
    expect(switches()).toHaveLength(0);
    await click(button('Hướng dẫn sử dụng HrOnline'));
    expect(download).toHaveBeenCalledWith('files/20/download', 'huong-dan.pdf');
  });

  it('shows an empty state when nothing is shared', async () => {
    get.mockResolvedValue([]);
    await render(<PortalDocumentsPanel projectId={5} phases={phases} />);
    await waitFor(() => body().textContent!.includes('Chưa có tài liệu nào được chia sẻ'));
  });
});
