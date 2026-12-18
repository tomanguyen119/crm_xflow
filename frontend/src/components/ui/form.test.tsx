import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { Field, Input, Textarea } from './form';

(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;
let host: HTMLDivElement; let root: Root;
beforeEach(() => { host = document.createElement('div'); document.body.appendChild(host); root = createRoot(host); });
afterEach(() => { act(() => root.unmount()); host.remove(); });

const labelText = (el: Element) => (el.getAttribute('aria-labelledby') ?? '').split(' ').map((id) => document.getElementById(id)?.textContent ?? '').join(' ').trim();
const description = (el: Element) => (el.getAttribute('aria-describedby') ?? '').split(' ').map((id) => document.getElementById(id)?.textContent ?? '').join(' ').trim();

describe('Field accessibility', () => {
  it('links the label, hint and error to its single control', () => {
    act(() => root.render(<Field label="Lý do hoàn tiền" hint="Tối đa 1000 ký tự"><Textarea /></Field>));
    const box = host.querySelector('textarea')!;
    expect(labelText(box)).toBe('Lý do hoàn tiền');
    expect(description(box)).toBe('Tối đa 1000 ký tự');
    expect(box.hasAttribute('aria-invalid')).toBe(false);
    act(() => root.render(<Field label="Lý do hoàn tiền" required error="Bắt buộc"><Textarea /></Field>));
    expect(box.getAttribute('aria-invalid')).toBe('true');
    expect(description(box)).toBe('Bắt buộc');
    expect(labelText(box)).toBe('Lý do hoàn tiền*');
  });

  it('keeps an explicit aria-label and does not link several controls to one label', () => {
    act(() => root.render(<>
      <Field label="Số tiền"><Input aria-label="Số tiền hoàn" /></Field>
      <Field label="Khoảng"><Input placeholder="từ" /><Input placeholder="đến" /></Field>
    </>));
    const [money, from, to] = Array.from(host.querySelectorAll('input'));
    expect(money.hasAttribute('aria-labelledby')).toBe(false);
    expect(from.hasAttribute('aria-labelledby')).toBe(false);
    expect(to.hasAttribute('aria-labelledby')).toBe(false);
  });
});
