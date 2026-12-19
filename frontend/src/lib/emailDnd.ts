import { newBlock, type BlockType, type Design } from '@/lib/emailX';

/**
 * Drag-and-drop for the email designer. A "slot" is the position between blocks: slot i = before block i, slot length = after the last block.
 * The footer (unsubscribe link) always stays last, so no slot after it accepts a drop.
 */
export const DND_MIME = 'application/x-xflow-email-block';

export type DragPayload = { kind: 'new'; type: BlockType } | { kind: 'move'; from: number };

/** Highest slot a block may be dropped into: just before the footer, or the end when there is none. */
export function lastSlot(d: Design): number {
  const footerAt = d.blocks.findIndex((b) => b.type === 'footer');
  return footerAt >= 0 ? footerAt : d.blocks.length;
}

/** Whether a drop of the payload into the slot changes anything (drives the drop indicator). */
export function canDrop(d: Design, p: DragPayload, slot: number): boolean {
  if (slot < 0 || slot > lastSlot(d)) return false;
  if (p.kind === 'new') return p.type !== 'footer' || !d.blocks.some((b) => b.type === 'footer');
  if (d.blocks[p.from] === undefined || d.blocks[p.from].type === 'footer') return false;
  return slot !== p.from && slot !== p.from + 1;
}

/** Inserts a new block of the type at the slot (clamped before the footer); a footer is always appended, once. */
export function insertBlockAt(d: Design, type: BlockType, lang: string, slot: number): Design {
  const blocks = [...d.blocks];
  if (type === 'footer') {
    if (blocks.some((b) => b.type === 'footer')) return d;
    return { ...d, blocks: [...blocks, newBlock('footer', lang)] };
  }
  const at = Math.max(0, Math.min(slot, lastSlot(d)));
  blocks.splice(at, 0, newBlock(type, lang));
  return { ...d, blocks };
}

/** Moves block `from` into the slot (indices of the design before the move); the footer never moves and nothing passes it. */
export function reorderBlock(d: Design, from: number, slot: number): Design {
  if (!canDrop(d, { kind: 'move', from }, Math.max(0, Math.min(slot, lastSlot(d))))) return d;
  const blocks = [...d.blocks];
  const [moved] = blocks.splice(from, 1);
  const target = Math.min(slot > from ? slot - 1 : slot, lastSlot({ ...d, blocks }));
  blocks.splice(Math.max(0, target), 0, moved);
  return { ...d, blocks };
}

/** Applies a drop. */
export function applyDrop(d: Design, p: DragPayload, slot: number, lang: string): Design {
  return p.kind === 'new' ? insertBlockAt(d, p.type, lang, slot) : reorderBlock(d, p.from, slot);
}

export function encodePayload(p: DragPayload): string {
  return JSON.stringify(p);
}

/** Parses a payload from dataTransfer text; anything else (files, links dragged from outside) is ignored. */
export function decodePayload(raw: string | null | undefined, blockTypes: readonly string[]): DragPayload | null {
  if (!raw) return null;
  try {
    const v = JSON.parse(raw) as Partial<{ kind: string; type: string; from: number }>;
    if (v.kind === 'new' && typeof v.type === 'string' && blockTypes.includes(v.type)) return { kind: 'new', type: v.type as BlockType };
    if (v.kind === 'move' && Number.isInteger(v.from) && (v.from as number) >= 0) return { kind: 'move', from: v.from as number };
  } catch {
    /* not ours */
  }
  return null;
}
