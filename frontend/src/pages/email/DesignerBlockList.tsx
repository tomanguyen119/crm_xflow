import { useState, type DragEvent, type ReactNode } from 'react';
import clsx from 'clsx';
import { ArrowDown, ArrowUp, GripVertical, Plus, Trash2 } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { Button } from '@/components/ui/Button';
import { addBlock, BlockTypes, moveBlock, removeBlock, type Block, type Design } from '@/lib/emailX';
import { applyDrop, canDrop, decodePayload, DND_MIME, encodePayload, lastSlot, type DragPayload } from '@/lib/emailDnd';

/**
 * Block list of the email designer with drag and drop: drag a block type from the palette to any position, or drag a block by its handle
 * to reorder. The up / down / delete buttons and the click-to-add palette stay as the keyboard-accessible way to do the same.
 */
export function DesignerBlockList({ design, lang, onChange, renderBlock }: {
  design: Design; lang: string; onChange: (d: Design) => void; renderBlock: (block: Block, index: number) => ReactNode;
}) {
  const { t } = useTranslation();
  const [drag, setDrag] = useState<DragPayload | null>(null);
  const [over, setOver] = useState<number | null>(null);
  const [announce, setAnnounce] = useState('');

  const start = (e: DragEvent, p: DragPayload, image?: HTMLElement | null) => {
    e.dataTransfer.effectAllowed = p.kind === 'new' ? 'copy' : 'move';
    e.dataTransfer.setData(DND_MIME, encodePayload(p));
    e.dataTransfer.setData('text/plain', encodePayload(p));
    if (image && typeof e.dataTransfer.setDragImage === 'function') e.dataTransfer.setDragImage(image, 16, 16);
    setDrag(p);
  };
  const end = () => { setDrag(null); setOver(null); };
  const payloadOf = (e: DragEvent): DragPayload | null =>
    drag ?? decodePayload(e.dataTransfer.getData(DND_MIME) || e.dataTransfer.getData('text/plain'), BlockTypes);

  const slotHandlers = (slot: number) => ({
    onDragOver: (e: DragEvent) => {
      const p = drag; // dataTransfer data is not readable during dragover; the drag started in this list
      if (!p || !canDrop(design, p, slot)) return;
      e.preventDefault();
      e.dataTransfer.dropEffect = p.kind === 'new' ? 'copy' : 'move';
      if (over !== slot) setOver(slot);
    },
    onDragLeave: () => { if (over === slot) setOver(null); },
    onDrop: (e: DragEvent) => {
      e.preventDefault();
      const p = payloadOf(e);
      end();
      if (!p || !canDrop(design, p, slot)) return;
      onChange(applyDrop(design, p, slot, lang));
      const type = p.kind === 'new' ? p.type : design.blocks[p.from].type;
      setAnnounce(t(p.kind === 'new' ? 'messagingX.dnd.added' : 'messagingX.dnd.moved', { block: t(`emailX.block.${type}`), position: (p.kind === 'new' ? Math.min(slot, lastSlot(design)) : slot > p.from ? slot - 1 : slot) + 1 }));
    },
  });

  /** A drop target between blocks; it opens up while something droppable is dragged over it. */
  const slotEl = (slot: number) => {
    const active = drag !== null && canDrop(design, drag, slot);
    return (
      <div key={`slot-${slot}`} data-slot={slot} {...slotHandlers(slot)}
        className={clsx('rounded border-2 border-dashed transition-all', !active && 'h-1 border-transparent',
          active && over !== slot && 'h-3 border-slate-200', active && over === slot && 'flex h-10 items-center justify-center border-brand-400 bg-brand-50 text-xs text-brand-700')}>
        {active && over === slot ? t('messagingX.dnd.dropHere') : null}
      </div>
    );
  };

  return (
    <>
      <div className="space-y-1" onDragEnd={end}>
        {design.blocks.map((b, i) => (
          <div key={i}>
            {slotEl(i)}
            <div id={`designer-block-${i}`} className={clsx('rounded-md border border-slate-200 p-3', drag?.kind === 'move' && drag.from === i && 'opacity-50')} data-block={b.type}>
              <div className="mb-2 flex items-center justify-between">
                <span className="flex items-center gap-1 text-sm font-semibold text-slate-700">
                  {b.type !== 'footer' && (
                    <span draggable data-drag-handle={i} title={t('messagingX.dnd.handle')} aria-hidden="true"
                      className="cursor-grab rounded p-0.5 text-slate-400 hover:bg-slate-100 hover:text-slate-600 active:cursor-grabbing"
                      onDragStart={(e) => start(e, { kind: 'move', from: i }, document.getElementById(`designer-block-${i}`))}>
                      <GripVertical className="h-4 w-4" />
                    </span>
                  )}
                  {i + 1}. {t(`emailX.block.${b.type}`)}
                  {b.type === 'footer' && <span className="ml-2 text-xs font-normal text-slate-500">{t('emailX.designer.footerLocked')}</span>}
                </span>
                {b.type !== 'footer' && (
                  <div className="flex gap-1">
                    <Button size="sm" variant="ghost" icon={<ArrowUp className="h-4 w-4" />} disabled={i === 0} onClick={() => onChange(moveBlock(design, i, -1))} aria-label={t('emailX.designer.moveUp')} />
                    <Button size="sm" variant="ghost" icon={<ArrowDown className="h-4 w-4" />} onClick={() => onChange(moveBlock(design, i, 1))} aria-label={t('emailX.designer.moveDown')} />
                    <Button size="sm" variant="ghost" icon={<Trash2 className="h-4 w-4 text-red-500" />} onClick={() => onChange(removeBlock(design, i))} aria-label={t('common.delete')} />
                  </div>
                )}
              </div>
              {renderBlock(b, i)}
            </div>
          </div>
        ))}
        {slotEl(design.blocks.length)}
      </div>
      <div className="mt-3 border-t border-slate-100 pt-3">
        <div className="flex flex-wrap gap-2">
          <span className="self-center text-xs text-slate-500">{t('emailX.designer.addBlock')}:</span>
          {BlockTypes.filter((x) => x !== 'footer' || !design.blocks.some((b) => b.type === 'footer')).map((bt) => (
            <Button key={bt} size="sm" variant="secondary" icon={<Plus className="h-3.5 w-3.5" />} draggable data-palette={bt}
              onDragStart={(e) => start(e, { kind: 'new', type: bt })} onDragEnd={end}
              onClick={() => onChange(addBlock(design, bt, lang))}>{t(`emailX.block.${bt}`)}</Button>
          ))}
        </div>
        <p className="mt-2 text-xs text-slate-500">{t('messagingX.dnd.hint')}</p>
      </div>
      <p className="sr-only" aria-live="polite">{announce}</p>
    </>
  );
}
