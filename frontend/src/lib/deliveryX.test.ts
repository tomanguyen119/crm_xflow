import { describe, expect, it } from 'vitest';
import { validateExtNode } from './automationX';
import { FALLBACK_SCHEMAS, KNOWN_NODE_TYPES } from './workflow';
import { skillOptions } from './skillCatalog';

const node = (config: Record<string, unknown> = {}) => ({ id: 'p1', type: 'create_project', config }) as Parameters<typeof validateExtNode>[0];

describe('create_project automation node', () => {
  it('is known to the builder with a fallback form', () => {
    expect(KNOWN_NODE_TYPES).toContain('create_project');
    expect(FALLBACK_SCHEMAS.create_project.map((f) => f.key)).toEqual(['contract']);
  });
  it('needs a contract / payment trigger or the contract path', () => {
    expect(validateExtNode(node(), 'contract.signed')).toEqual([]);
    expect(validateExtNode(node(), 'payment.confirmed')).toEqual([]);
    expect(validateExtNode(node(), 'lead.created').map((i) => i.key)).toEqual(['deliveryX.automation.needsContract']);
    expect(validateExtNode(node({ contract: 'project.contract' }), 'lead.created')).toEqual([]);
  });
});

describe('skillOptions', () => {
  const s = (code: string, isActive = true) => ({ code, name: code, skillGroup: 'PRODUCT', isActive, sortOrder: 0, holderCount: 0 });
  it('offers active skills and keeps the current (inactive or unknown) value', () => {
    expect(skillOptions([s('HRM'), s('OLD', false)]).map((x) => x.code)).toEqual(['HRM']);
    expect(skillOptions([s('HRM'), s('OLD', false)], 'OLD').map((x) => x.code)).toEqual(['HRM', 'OLD']);
    expect(skillOptions([s('HRM')], 'LEGACY').map((x) => x.code)).toEqual(['HRM', 'LEGACY']);
  });
});
