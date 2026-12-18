/**
 * Minimal Server-Sent Events parser (WHATWG "event stream interpretation") for responses read with fetch + ReadableStream,
 * because EventSource cannot POST or send the Authorization header.
 * - Lines end with CRLF, LF or CR; a CRLF split across two chunks counts as one line break.
 * - `event:` sets the event name (default "message"), `data:` lines are joined with "\n", `id:` is kept, `:` lines are comments.
 * - One leading space after the colon is removed. A blank line dispatches the event; an event without data is not dispatched.
 * - An unterminated event at the end of the stream is discarded (as browsers do).
 */
export interface SseEvent {
  event: string;
  data: string;
  id?: string;
}

export class SseParser {
  private buffer = '';
  private skipLeadingLf = false;
  private started = false;
  private eventName = '';
  private data: string[] = [];
  private lastId: string | undefined;

  constructor(private readonly onEvent: (e: SseEvent) => void) {}

  /** Feeds decoded text; complete events are dispatched synchronously. */
  push(chunk: string): void {
    let s = chunk;
    if (!this.started && s.length > 0) {
      this.started = true;
      if (s.charCodeAt(0) === 0xfeff) s = s.slice(1);
    }
    if (this.skipLeadingLf && s.length > 0) {
      if (s[0] === '\n') s = s.slice(1);
      this.skipLeadingLf = false;
    }
    const buf = this.buffer + s;
    let start = 0;
    for (let i = 0; i < buf.length; i++) {
      const c = buf[i];
      if (c !== '\r' && c !== '\n') continue;
      const line = buf.slice(start, i);
      if (c === '\r') {
        if (i + 1 < buf.length) {
          if (buf[i + 1] === '\n') i++;
        } else {
          this.skipLeadingLf = true;
        }
      }
      this.processLine(line);
      start = i + 1;
    }
    this.buffer = buf.slice(start);
  }

  /** End of stream: a pending, not blank-line-terminated event is dropped. */
  end(): void {
    this.buffer = '';
    this.data = [];
    this.eventName = '';
  }

  private processLine(line: string) {
    if (line === '') {
      this.dispatch();
      return;
    }
    if (line[0] === ':') return;
    const colon = line.indexOf(':');
    const field = colon < 0 ? line : line.slice(0, colon);
    let value = colon < 0 ? '' : line.slice(colon + 1);
    if (value[0] === ' ') value = value.slice(1);
    switch (field) {
      case 'event': this.eventName = value; break;
      case 'data': this.data.push(value); break;
      case 'id': if (!value.includes('\0')) this.lastId = value; break;
      default: break; // retry and unknown fields are ignored
    }
  }

  private dispatch() {
    const name = this.eventName || 'message';
    const data = this.data;
    this.eventName = '';
    this.data = [];
    if (data.length === 0) return;
    this.onEvent({ event: name, data: data.join('\n'), ...(this.lastId !== undefined ? { id: this.lastId } : {}) });
  }
}

/**
 * Reads a UTF-8 event stream to the end (or until `onEvent` returns `false`) and dispatches each event.
 * Multi-byte characters split across network chunks are decoded correctly.
 */
export async function readSseStream(body: ReadableStream<Uint8Array>, onEvent: (e: SseEvent) => boolean | void): Promise<void> {
  const reader = body.getReader();
  const decoder = new TextDecoder('utf-8');
  let stop = false;
  const parser = new SseParser((e) => {
    if (!stop && onEvent(e) === false) stop = true;
  });
  try {
    while (!stop) {
      const { done, value } = await reader.read();
      if (done) {
        parser.push(decoder.decode());
        break;
      }
      parser.push(decoder.decode(value, { stream: true }));
    }
    parser.end();
  } finally {
    if (stop) await reader.cancel().catch(() => undefined);
    try { reader.releaseLock(); } catch { /* already released */ }
  }
}
