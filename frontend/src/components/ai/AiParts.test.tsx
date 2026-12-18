// @vitest-environment jsdom
import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { MemoryRouter } from 'react-router-dom';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import i18n from '@/i18n';
import { TurnProgressView, UsageMeter, WithheldAnswer } from './AiParts';

(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;

let root: Root;
let host: HTMLDivElement;
const render = async (el: JSX.Element) => { await act(async () => { root.render(<MemoryRouter future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>{el}</MemoryRouter>); }); };
const q = (id: string) => host.querySelector(`[data-testid="${id}"]`);

beforeEach(async () => {
  await i18n.changeLanguage('vi');
  host = document.createElement('div');
  document.body.appendChild(host);
  root = createRoot(host);
});
afterEach(() => { act(() => root.unmount()); host.remove(); });

describe('WithheldAnswer', () => {
  it('shows the notice and the unsupported figures, without the original for non-admins', async () => {
    await render(<WithheldAnswer notice="Câu trả lời đã bị giữ lại." numbers={['1.234']} citations={['LEAD#9']} original={null} originalCitations={[]} />);
    expect(q('ai-withheld')?.textContent).toContain('Câu trả lời đã bị giữ lại.');
    expect(q('ai-withheld-list')?.textContent).toContain('1.234');
    expect(q('ai-withheld-list')?.textContent).toContain('LEAD#9');
    expect(host.textContent).not.toContain(i18n.t('ai.originalAnswer'));
  });

  it('lets admins expand the original answer', async () => {
    await render(<WithheldAnswer notice="n" numbers={[]} citations={[]} original="Doanh thu 9 tỷ [LEAD#9]" originalCitations={[]} />);
    expect(q('ai-withheld-original')).toBeNull();
    const btn = [...host.querySelectorAll('button')].find((b) => b.textContent?.includes(i18n.t('ai.originalAnswer')))!;
    await act(async () => { btn.click(); });
    expect(q('ai-withheld-original')?.textContent).toContain('Doanh thu 9 tỷ');
    expect(q('citation-unverified')).not.toBeNull();
  });
});

describe('TurnProgressView', () => {
  it('shows the phase with the tool label and the steps with record counts', async () => {
    await render(<TurnProgressView progress={{ phase: 'tool', tool: 'search_leads', steps: [
      { tool: 'get_lead', state: 'done', recordCount: 3 }, { tool: 'run_report', state: 'error', recordCount: 0 }, { tool: 'search_leads', state: 'running', recordCount: null },
    ] }} />);
    expect(q('ai-phase')?.textContent).toBe('Đang tra cứu: Tìm lead');
    const steps = q('ai-steps')?.textContent ?? '';
    expect(steps).toContain('Thông tin lead');
    expect(steps).toContain('3 bản ghi');
    expect(steps).toContain(i18n.t('ai.toolError'));
    expect(steps).toContain(i18n.t('ai.stepRunning'));
  });

  it('labels the verifying and retrying phases and falls back to the tool name', async () => {
    await render(<TurnProgressView progress={{ phase: 'verifying', tool: null, steps: [] }} />);
    expect(q('ai-phase')?.textContent).toBe('Đang kiểm chứng số liệu…');
    await render(<TurnProgressView progress={{ phase: 'retrying', tool: null, steps: [{ tool: 'new_tool', state: 'done', recordCount: 1 }] }} />);
    expect(q('ai-phase')?.textContent).toBe('Đang yêu cầu AI sửa lại…');
    expect(q('ai-steps')?.textContent).toContain('new_tool');
  });
});

describe('UsageMeter', () => {
  const budget = { usedToday: 10, dailyBudget: 100, remaining: 90, maxToolIterations: 8, orgUsed: 600, orgLimit: 1000, orgRemaining: 400 };
  it('shows the organisation usage only when there is an organisation cap', async () => {
    await render(<UsageMeter budget={budget} />);
    expect(q('ai-usage-org')?.textContent).toContain('400');
    await render(<UsageMeter budget={{ ...budget, orgLimit: 0, orgRemaining: null }} />);
    expect(q('ai-usage-org')).toBeNull();
  });
});
