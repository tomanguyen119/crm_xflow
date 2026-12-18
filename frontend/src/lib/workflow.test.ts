import { describe, expect, it } from 'vitest';
import { parseConfigSchema, validateWorkflow, type WfDefinition } from './workflow';

describe('workflow validator (mirror of backend)', () => {
  it('accepts the seeded website intake workflow', () => {
    const def: WfDefinition = {
      start: 'c1',
      nodes: [
        { id: 'c1', type: 'condition', config: { field: 'lead.sourceChannel', op: 'eq', value: 'WEBSITE' }, next: 'e1', else: 't1' },
        { id: 'e1', type: 'send_email', config: { to: 'lead.email', template: 'LEAD_RECEIVED' }, next: 't1' },
        { id: 't1', type: 'create_task', config: { title: 'Call' }, next: 'end' },
        { id: 'end', type: 'end', config: {} },
      ],
    };
    expect(validateWorkflow(def)).toEqual([]);
  });

  it('flags missing next, missing config and loops without delay', () => {
    expect(validateWorkflow({ start: 'a', nodes: [{ id: 'a', type: 'notify', config: {} }] }).map((e) => e.key)).toEqual(['automation.missingNext', 'automation.missingField']);
    const loop: WfDefinition = { start: 'a', nodes: [{ id: 'a', type: 'notify', config: { title: 'x' }, next: 'b' }, { id: 'b', type: 'notify', config: { title: 'y' }, next: 'a' }] };
    expect(validateWorkflow(loop).map((e) => e.key)).toEqual(['automation.cycle']);
    const delayed: WfDefinition = { start: 'a', nodes: [{ id: 'a', type: 'notify', config: { title: 'x' }, next: 'd' }, { id: 'd', type: 'delay', config: { hours: 1 }, next: 'a' }] };
    expect(validateWorkflow(delayed)).toEqual([]);
  });

  it('requires https webhooks', () => {
    const d: WfDefinition = { start: 'w', nodes: [{ id: 'w', type: 'webhook', config: { url: 'http://x' }, next: 'e' }, { id: 'e', type: 'end', config: {} }] };
    expect(validateWorkflow(d).map((e) => e.key)).toEqual(['automation.webhookHttps']);
  });

  it('parses the different configSchema shapes', () => {
    expect(parseConfigSchema({ properties: { to: { type: 'string' }, n: { type: 'integer' } }, required: ['to'] })).toEqual([
      { key: 'to', type: 'string', required: true, options: undefined, label: undefined },
      { key: 'n', type: 'number', required: false, options: undefined, label: undefined },
    ]);
    expect(parseConfigSchema([{ name: 'title', type: 'string', required: true }])?.[0]).toMatchObject({ key: 'title', required: true });
    expect(parseConfigSchema({ minutes: 'number' })).toEqual([{ key: 'minutes', type: 'number', required: false }]);
  });
});
