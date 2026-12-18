import { describe, expect, it } from 'vitest';
import { readSseStream, SseParser, type SseEvent } from './sse';

function parse(chunks: string[]): SseEvent[] {
  const out: SseEvent[] = [];
  const p = new SseParser((e) => out.push(e));
  chunks.forEach((c) => p.push(c));
  p.end();
  return out;
}

function byteStream(parts: Uint8Array[]): ReadableStream<Uint8Array> {
  return new ReadableStream({ start(c) { parts.forEach((p) => c.enqueue(p)); c.close(); } });
}

describe('SseParser', () => {
  it('parses named events and defaults to "message"', () => {
    expect(parse(['event: status\ndata: {"phase":"thinking"}\n\ndata: plain\n\n'])).toEqual([
      { event: 'status', data: '{"phase":"thinking"}' },
      { event: 'message', data: 'plain' },
    ]);
  });

  it('handles events and lines split across chunks, even mid-field', () => {
    const text = 'event: tool_result\ndata: {"tool":"search_leads","isError":false,"recordCount":3}\n\nevent: answer\ndata: {"a":1}\n\n';
    const expected = [
      { event: 'tool_result', data: '{"tool":"search_leads","isError":false,"recordCount":3}' },
      { event: 'answer', data: '{"a":1}' },
    ];
    for (let size = 1; size <= 7; size++) {
      const chunks: string[] = [];
      for (let i = 0; i < text.length; i += size) chunks.push(text.slice(i, i + size));
      expect(parse(chunks)).toEqual(expected);
    }
    expect(parse(['eve', 'nt: sta', 'tus\nda', 'ta: {"phase":"verifying"}', '\n', '\n'])).toEqual([{ event: 'status', data: '{"phase":"verifying"}' }]);
  });

  it('dispatches several events of one chunk in order', () => {
    const out = parse(['event: status\ndata: 1\n\nevent: status\ndata: 2\n\nevent: answer\ndata: 3\n\n']);
    expect(out.map((e) => `${e.event}:${e.data}`)).toEqual(['status:1', 'status:2', 'answer:3']);
  });

  it('accepts CRLF and CR line endings, including a CRLF split between chunks', () => {
    expect(parse(['event: status\r\ndata: a\r\n\r\n'])).toEqual([{ event: 'status', data: 'a' }]);
    expect(parse(['event: status\rdata: b\r\r'])).toEqual([{ event: 'status', data: 'b' }]);
    // "\r" ends one chunk and "\n" starts the next: one line break, not two (which would dispatch early / drop the event name)
    expect(parse(['event: status\r', '\ndata: c\r', '\n\r', '\n'])).toEqual([{ event: 'status', data: 'c' }]);
  });

  it('joins multi-line data, strips one leading space, ignores comments, ids and unknown fields', () => {
    expect(parse([': keep-alive\n\nid: 7\nretry: 1000\nfoo: bar\nevent: answer\ndata:  two spaces\ndata:x\ndata\n\n'])).toEqual([
      { event: 'answer', data: ' two spaces\nx\n', id: '7' },
    ]);
  });

  it('does not dispatch events without data and drops an unterminated event at the end', () => {
    expect(parse(['event: status\n\n', 'event: answer\ndata: {"partial":true}'])).toEqual([]);
  });

  it('removes a leading BOM', () => {
    expect(parse(['\uFEFFdata: x\n\n'])).toEqual([{ event: 'message', data: 'x' }]);
  });
});

describe('readSseStream', () => {
  it('decodes UTF-8 split inside a multi-byte character', async () => {
    const bytes = new TextEncoder().encode('event: status\ndata: {"title":"Đang suy nghĩ…"}\n\n');
    const cut = bytes.indexOf(0xc4) + 1; // inside "Đ" (0xC4 0x90)
    const out: SseEvent[] = [];
    await readSseStream(byteStream([bytes.slice(0, cut), bytes.slice(cut)]), (e) => { out.push(e); });
    expect(out).toEqual([{ event: 'status', data: '{"title":"Đang suy nghĩ…"}' }]);
  });

  it('stops reading when the handler returns false', async () => {
    const enc = new TextEncoder();
    const out: string[] = [];
    await readSseStream(byteStream([enc.encode('data: 1\n\ndata: 2\n\n'), enc.encode('data: 3\n\n')]), (e) => { out.push(e.data); return e.data !== '2'; });
    expect(out).toEqual(['1', '2']);
  });
});
