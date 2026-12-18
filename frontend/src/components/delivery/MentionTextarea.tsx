import { useMemo, useRef, useState, type KeyboardEvent } from 'react';
import { AtSign } from 'lucide-react';
import clsx from 'clsx';
import { useTranslation } from 'react-i18next';
import { Textarea } from '@/components/ui/form';
import type { MentionableUser } from './collaboration';

const fold = (s: string) => s.normalize('NFD').replace(/[\u0300-\u036f]/g, '').replace(/đ/g, 'd').replace(/Đ/g, 'D').toLowerCase();

/** The "@query" being typed right before the caret, if any. */
export function activeMention(text: string, caret: number): { start: number; query: string } | null {
  const before = text.slice(0, caret);
  const m = /(^|\s)@([^\s@]{0,30})$/.exec(before);
  return m ? { start: caret - m[2].length - 1, query: m[2] } : null;
}

/**
 * Textarea with an @mention picker: typing "@" (or the @ button) lists the people the author may mention — the
 * server only accepts those — and picking one inserts "@Full Name". `onPick` collects the picked users.
 */
export function MentionTextarea({ value, onChange, people, onPick, placeholder, rows = 3 }: {
  value: string; onChange: (v: string) => void; people: MentionableUser[]; onPick: (u: MentionableUser) => void; placeholder?: string; rows?: number;
}) {
  const { t } = useTranslation();
  const ref = useRef<HTMLTextAreaElement>(null);
  const [caret, setCaret] = useState(0);
  const [active, setActive] = useState(0);
  const [dismissed, setDismissed] = useState(false);
  const mention = people.length > 0 && !dismissed ? activeMention(value, caret) : null;
  const matches = useMemo(() => {
    if (!mention) return [];
    const q = fold(mention.query);
    return people.filter((p) => fold(p.fullName).includes(q)).slice(0, 8);
  }, [mention, people]);

  const pick = (u: MentionableUser) => {
    if (!mention) return;
    const text = `@${u.fullName} `;
    const next = value.slice(0, mention.start) + text + value.slice(caret);
    const pos = mention.start + text.length;
    onChange(next);
    onPick(u);
    setCaret(pos);
    requestAnimationFrame(() => { ref.current?.focus(); ref.current?.setSelectionRange(pos, pos); });
  };
  const insertAt = () => {
    const el = ref.current;
    const pos = el?.selectionStart ?? value.length;
    const sep = pos > 0 && !/\s/.test(value[pos - 1]) ? ' @' : '@';
    onChange(value.slice(0, pos) + sep + value.slice(pos));
    setDismissed(false);
    setCaret(pos + sep.length);
    requestAnimationFrame(() => { el?.focus(); el?.setSelectionRange(pos + sep.length, pos + sep.length); });
  };
  const onKeyDown = (e: KeyboardEvent<HTMLTextAreaElement>) => {
    if (!matches.length) return;
    if (e.key === 'ArrowDown') { e.preventDefault(); setActive((a) => (a + 1) % matches.length); }
    else if (e.key === 'ArrowUp') { e.preventDefault(); setActive((a) => (a - 1 + matches.length) % matches.length); }
    else if (e.key === 'Enter' || e.key === 'Tab') { e.preventDefault(); pick(matches[Math.min(active, matches.length - 1)]); }
    else if (e.key === 'Escape') { e.preventDefault(); setDismissed(true); }
  };

  return (
    <div className="relative">
      <Textarea ref={ref} rows={rows} value={value} placeholder={placeholder} aria-autocomplete="list"
        onChange={(e) => { onChange(e.target.value); setCaret(e.target.selectionStart ?? e.target.value.length); setActive(0); setDismissed(false); }}
        onSelect={(e) => setCaret(e.currentTarget.selectionStart ?? 0)} onKeyDown={onKeyDown} />
      {people.length > 0 && (
        <button type="button" className="absolute bottom-2 right-2 rounded p-1 text-slate-400 hover:bg-slate-100 hover:text-brand-700" title={t('collab.mention')} aria-label={t('collab.mention')} onClick={insertAt}>
          <AtSign className="h-4 w-4" />
        </button>
      )}
      {mention && (
        <ul role="listbox" aria-label={t('collab.mention')} className="absolute left-0 top-full z-20 mt-1 max-h-56 w-72 overflow-y-auto rounded-lg border border-slate-200 bg-white py-1 shadow-lg">
          {matches.length === 0 && <li className="px-3 py-1.5 text-xs text-slate-500">{t('collab.noMatch')}</li>}
          {matches.map((u, i) => (
            <li key={u.userId} role="option" aria-selected={i === active}>
              <button type="button" className={clsx('flex w-full items-center justify-between gap-2 px-3 py-1.5 text-left text-sm', i === active ? 'bg-brand-50 text-brand-800' : 'hover:bg-slate-50')}
                onMouseDown={(e) => { e.preventDefault(); pick(u); }}>
                <span className="truncate">{u.fullName}</span>
                {u.role && <span className="shrink-0 text-xs text-slate-500">{u.role}</span>}
              </button>
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}
