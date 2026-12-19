import { describe, expect, it } from 'vitest';
import { emptyDesign, newBlock, BlockTypes, type Design } from '@/lib/emailX';
import { applyDrop, canDrop, decodePayload, encodePayload, insertBlockAt, lastSlot, reorderBlock } from '@/lib/emailDnd';

const design = (...types: Parameters<typeof newBlock>[0][]): Design => ({ version: 1, settings: {}, blocks: types.map((t) => newBlock(t, 'vi')) });
const types = (d: Design) => d.blocks.map((b) => b.type);

describe('email designer drag and drop', () => {
  it('inserts a dragged block at the slot, never after the footer', () => {
    const d = design('header', 'text', 'footer');
    expect(types(insertBlockAt(d, 'image', 'vi', 0))).toEqual(['image', 'header', 'text', 'footer']);
    expect(types(insertBlockAt(d, 'image', 'vi', 2))).toEqual(['header', 'text', 'image', 'footer']);
    expect(types(insertBlockAt(d, 'image', 'vi', 3))).toEqual(['header', 'text', 'image', 'footer']);
    expect(insertBlockAt(d, 'footer', 'vi', 0)).toBe(d);
    expect(types(insertBlockAt(design('text'), 'footer', 'vi', 0))).toEqual(['text', 'footer']);
  });

  it('reorders by slot with the footer fixed last', () => {
    const d = design('header', 'text', 'image', 'footer');
    expect(types(reorderBlock(d, 0, 3))).toEqual(['text', 'image', 'header', 'footer']);
    expect(types(reorderBlock(d, 2, 0))).toEqual(['image', 'header', 'text', 'footer']);
    expect(types(reorderBlock(d, 0, 2))).toEqual(['text', 'header', 'image', 'footer']);
    expect(reorderBlock(d, 0, 4)).not.toBe(d); // slot after the footer is clamped before it
    expect(types(reorderBlock(d, 0, 4))).toEqual(['text', 'image', 'header', 'footer']);
    expect(reorderBlock(d, 3, 0)).toBe(d); // the footer does not move
    expect(reorderBlock(d, 1, 1)).toBe(d);
    expect(reorderBlock(d, 1, 2)).toBe(d);
  });

  it('only accepts drops that change something', () => {
    const d = design('header', 'text', 'footer');
    expect(lastSlot(d)).toBe(2);
    expect(lastSlot(design('text'))).toBe(1);
    expect(canDrop(d, { kind: 'new', type: 'text' }, 3)).toBe(false);
    expect(canDrop(d, { kind: 'new', type: 'text' }, 2)).toBe(true);
    expect(canDrop(d, { kind: 'new', type: 'footer' }, 2)).toBe(false);
    expect(canDrop(d, { kind: 'move', from: 0 }, 0)).toBe(false);
    expect(canDrop(d, { kind: 'move', from: 0 }, 1)).toBe(false);
    expect(canDrop(d, { kind: 'move', from: 0 }, 2)).toBe(true);
    expect(canDrop(d, { kind: 'move', from: 2 }, 0)).toBe(false);
    expect(canDrop(d, { kind: 'move', from: 9 }, 0)).toBe(false);
    expect(types(applyDrop(emptyDesign('vi'), { kind: 'new', type: 'button' }, 0, 'vi'))[0]).toBe('button');
  });

  it('decodes only its own payloads', () => {
    expect(decodePayload(encodePayload({ kind: 'new', type: 'image' }), BlockTypes)).toEqual({ kind: 'new', type: 'image' });
    expect(decodePayload(encodePayload({ kind: 'move', from: 2 }), BlockTypes)).toEqual({ kind: 'move', from: 2 });
    expect(decodePayload('{"kind":"new","type":"script"}', BlockTypes)).toBeNull();
    expect(decodePayload('{"kind":"move","from":-1}', BlockTypes)).toBeNull();
    expect(decodePayload('https://example.com', BlockTypes)).toBeNull();
    expect(decodePayload(null, BlockTypes)).toBeNull();
  });
});
