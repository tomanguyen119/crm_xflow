import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { Link, useNavigate, useParams, useSearchParams } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { useQueryClient } from '@tanstack/react-query';
import { Archive, ArchiveRestore, Bot, ChevronDown, ChevronRight, MessageSquarePlus, Send, Square, User } from 'lucide-react';
import clsx from 'clsx';
import { api, ApiError } from '@/lib/api';
import { AI_BUDGET_ERROR_CODES, answerGrounding, budgetBlock, groupTurns, MAX_MESSAGE_LENGTH, type Turn } from '@/lib/ai';
import { initialProgress, streamTurn, type TurnProgress } from '@/lib/aiStream';
import { formatDateTime, formatNumber } from '@/lib/format';
import { useApiMutation, useApiQuery, usePaged } from '@/lib/hooks';
import { enumLabel, tx } from '@/lib/i18n-helpers';
import type { AgentInfo, AiBudget, Conversation, ConversationDetail, StartConversationResult, TurnResult } from '@/types/ai';
import { ActionCard, aiErrorMessage, AnswerText, GroundingWarnings, OutcomeNotice, ToolTrace, TurnProgressView, UsageMeter, WithheldAnswer } from '@/components/ai/AiParts';
import { Badge } from '@/components/ui/Badge';
import { Button } from '@/components/ui/Button';
import { Textarea, Toggle } from '@/components/ui/form';
import { EmptyState, ErrorState, LoadingState, Spinner } from '@/components/ui/states';

const USAGE_KEY = ['ai', 'usage'];
const AGENTS_KEY = ['ai', 'agents'];
const detailKey = (id: number) => ['ai', 'conversation', id];

function AgentPicker({ agents, value, onChange }: { agents: AgentInfo[]; value: string; onChange: (a: string) => void }) {
  const { t } = useTranslation();
  const [toolsOf, setToolsOf] = useState<string | null>(null);
  return (
    <div className="grid grid-cols-1 gap-3 sm:grid-cols-2 xl:grid-cols-3" data-testid="agent-picker">
      {agents.map((a) => (
        <div key={a.agentType} role="button" tabIndex={0} onClick={() => onChange(a.agentType)} onKeyDown={(e) => { if (e.key === 'Enter' || e.key === ' ') onChange(a.agentType); }}
          className={clsx('cursor-pointer rounded-xl border p-4 text-left transition', value === a.agentType ? 'border-brand-500 bg-brand-50 ring-2 ring-brand-200' : 'border-slate-200 bg-white hover:border-brand-300')}>
          <div className="flex items-center gap-2 font-semibold text-slate-900"><Bot className="h-5 w-5 text-brand-600" />{enumLabel('aiAgent', a.agentType)}</div>
          <p className="mt-1 text-sm text-slate-600">{tx(`ai.agentDesc.${a.agentType}`, { defaultValue: '' })}</p>
          <button type="button" className="mt-2 inline-flex items-center gap-1 text-xs text-slate-500 hover:text-slate-800"
            onClick={(e) => { e.stopPropagation(); setToolsOf(toolsOf === a.agentType ? null : a.agentType); }}>
            {toolsOf === a.agentType ? <ChevronDown className="h-3 w-3" /> : <ChevronRight className="h-3 w-3" />}{t('ai.tools', { count: a.tools.length })}
          </button>
          {toolsOf === a.agentType && <div className="mt-1 flex flex-wrap gap-1">{a.tools.map((tool) => <span key={tool} className="rounded bg-slate-100 px-1.5 py-0.5 font-mono text-[11px] text-slate-600">{tool}</span>)}</div>}
        </div>
      ))}
    </div>
  );
}

function ConversationList({ activeId }: { activeId?: number }) {
  const { t } = useTranslation();
  const [archived, setArchived] = useState(false);
  const list = usePaged<Conversation>('ai/conversations', { status: archived ? 'ARCHIVED' : 'ACTIVE', pageSize: 50, page: 1 });
  return (
    <div className="flex min-h-0 flex-1 flex-col">
      <div className="mb-2 flex items-center justify-between">
        <h2 className="text-sm font-semibold text-slate-700">{t('ai.conversations')}</h2>
        <Toggle checked={archived} onChange={setArchived} label={<span className="text-xs">{t('ai.showArchived')}</span>} />
      </div>
      {list.isLoading ? <Spinner /> : list.error ? <ErrorState error={list.error} onRetry={() => void list.refetch()} /> : (
        <ul className="-mx-2 min-h-0 flex-1 space-y-0.5 overflow-y-auto" data-testid="conversation-list">
          {list.data?.items.length === 0 && <li className="px-2 text-sm text-slate-400">{t('ai.noConversations')}</li>}
          {list.data?.items.map((c) => (
            <li key={c.id}>
              <Link to={`/ai/c/${c.id}`} className={clsx('block rounded-md px-2 py-1.5 text-sm', c.id === activeId ? 'bg-brand-50 text-brand-800' : 'text-slate-700 hover:bg-slate-100')}>
                <div className="truncate font-medium">{c.title || `#${c.id}`}</div>
                <div className="flex items-center gap-1 text-xs text-slate-500"><span>{enumLabel('aiAgent', c.agentType)}</span>·<span>{formatDateTime(c.lastMessageAt ?? c.createdAt)}</span></div>
              </Link>
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}

function TurnView({ turn, last }: { turn: Turn; last: TurnResult | null }) {
  const { t } = useTranslation();
  const a = turn.answer;
  const fromLast = last && last.turnId === turn.turnId ? last : null;
  const grounding = a ? answerGrounding(a, fromLast?.answer) : { numbers: [], citations: [] };
  const withheld = !!(a?.withheld || fromLast?.answer.withheld);
  const withheldText = a?.withheldText ?? fromLast?.answer.withheldText ?? null;
  return (
    <div className="space-y-3" data-testid="ai-turn">
      {turn.prompt && (
        <div className="flex justify-end gap-2">
          <div className="max-w-[80%] whitespace-pre-wrap break-words rounded-2xl rounded-tr-sm bg-brand-600 px-4 py-2 text-sm text-white">{turn.prompt.text}</div>
          <User className="mt-1 h-6 w-6 shrink-0 rounded-full bg-slate-200 p-1 text-slate-600" aria-label={t('ai.you')} />
        </div>
      )}
      {a && (
        <div className="flex gap-2">
          <Bot className="mt-1 h-6 w-6 shrink-0 rounded-full bg-brand-100 p-1 text-brand-700" />
          <div className={clsx('min-w-0 max-w-[85%] rounded-2xl rounded-tl-sm border px-4 py-3 shadow-sm', withheld ? 'border-2 border-amber-400 bg-amber-50' : 'border-slate-200 bg-white')}>
            {withheld ? (
              <WithheldAnswer notice={a.text} numbers={grounding.numbers} citations={grounding.citations} original={withheldText} originalCitations={a.citations} />
            ) : (
              <>
                <AnswerText text={a.text} citations={a.citations} />
                <GroundingWarnings numbers={grounding.numbers} citations={grounding.citations} />
              </>
            )}
            <OutcomeNotice outcome={a.outcome} refusalCategory={a.refusalCategory} />
            <ToolTrace calls={turn.toolCalls} />
            {turn.actions.length > 0 && (
              <div className="mt-3 space-y-2">
                <div className="text-xs font-semibold uppercase tracking-wide text-slate-500">{t('ai.proposedActions')}</div>
                {turn.actions.map((x) => <ActionCard key={x.id} action={x} compact />)}
              </div>
            )}
            <div className="mt-2 text-[11px] text-slate-400">
              {formatDateTime(a.createdAt)}
              {fromLast ? ` · ${t('ai.usageTurn', { tokens: formatNumber(fromLast.usage.inputTokens + fromLast.usage.outputTokens + fromLast.usage.cacheReadTokens + fromLast.usage.cacheWriteTokens), calls: fromLast.usage.modelCalls })}`
                : a.inputTokens + a.outputTokens > 0 ? ` · ${formatNumber(a.inputTokens + a.outputTokens)} token` : ''}
            </div>
          </div>
        </div>
      )}
    </div>
  );
}

export function AiChatPage() {
  const { t } = useTranslation();
  const params = useParams();
  const id = params.id ? Number(params.id) : undefined;
  const navigate = useNavigate();
  const qc = useQueryClient();
  const agents = useApiQuery<AgentInfo[]>(AGENTS_KEY, 'ai/agents');
  const usage = useApiQuery<AiBudget>(USAGE_KEY, 'ai/usage');
  const detail = useApiQuery<ConversationDetail>(detailKey(id ?? 0), id ? `ai/conversations/${id}` : null, undefined, !!id);
  const [agentType, setAgentType] = useState('');
  const [text, setText] = useState('');
  /** The turn being streamed: its conversation (null until a new one is created), the prompt and the live progress. */
  const [run, setRun] = useState<{ conversationId: number | null; prompt: string; progress: TurnProgress } | null>(null);
  const [chatError, setChatError] = useState<{ message: string; code?: string } | null>(null);
  const [stopped, setStopped] = useState(false);
  const [last, setLast] = useState<TurnResult | null>(null);
  const abortRef = useRef<AbortController | null>(null);
  const bottom = useRef<HTMLDivElement>(null);

  const available = useMemo(() => agents.data ?? [], [agents.data]);
  // "Ask AI" from a record page: /ai?agent=SALES&prompt=… preselects the agent and fills the prompt (nothing is sent automatically)
  const [search] = useSearchParams();
  const presetAgent = search.get('agent');
  const presetPrompt = search.get('prompt');
  useEffect(() => {
    if (!agentType && available.length) setAgentType(available.find((a) => a.agentType === presetAgent)?.agentType ?? available[0].agentType);
  }, [available, agentType, presetAgent]);
  useEffect(() => { if (!id && presetPrompt) setText((cur) => cur || presetPrompt.slice(0, MAX_MESSAGE_LENGTH)); }, [id, presetPrompt]);
  useEffect(() => { setChatError(null); setStopped(false); setLast((l) => (l && l.conversationId === id ? l : null)); }, [id]);

  const conv = detail.data?.conversation;
  const turns = useMemo(() => (detail.data ? groupTurns(detail.data.messages, detail.data.toolCalls, detail.data.actions) : []), [detail.data]);
  const running = !!run;
  const showRun = run && (run.conversationId === null ? !id : run.conversationId === id) ? run : null;
  // the prompt of the running turn may already be stored (and refetched): show it once, in the live bubble
  const visibleTurns = showRun ? turns.filter((x) => x.answer || x.prompt?.text !== showRun.prompt) : turns;
  useEffect(() => { bottom.current?.scrollIntoView({ block: 'end' }); }, [turns.length, showRun?.progress.steps.length, showRun?.progress.phase]);

  const invalidateAfterTurn = useCallback(async (conversationId: number | null) => {
    void qc.invalidateQueries({ queryKey: ['ai/conversations'] });
    void qc.invalidateQueries({ queryKey: ['ai/actions'] });
    if (conversationId) await qc.invalidateQueries({ queryKey: detailKey(conversationId) });
  }, [qc]);

  /** Streams a turn: creates the conversation first when needed, shows live progress, then refreshes history, budget and actions. */
  const runTurn = async (message: string) => {
    const ctrl = new AbortController();
    abortRef.current = ctrl;
    setRun({ conversationId: id ?? null, prompt: message, progress: initialProgress });
    let conversationId = id ?? null;
    try {
      if (!conversationId) {
        const created = await api.post<StartConversationResult>('ai/conversations', { agentType, title: message.slice(0, 80) }, { signal: ctrl.signal });
        conversationId = created.conversation.id;
        const cid = conversationId;
        setRun((r) => (r ? { ...r, conversationId: cid } : r));
        void qc.invalidateQueries({ queryKey: ['ai/conversations'] });
        navigate(`/ai/c/${cid}`);
      }
      const result = await streamTurn(api, conversationId, message, {
        signal: ctrl.signal,
        onProgress: (progress) => setRun((r) => (r ? { ...r, progress } : r)),
      });
      setLast(result);
      if (result.budget) qc.setQueryData(USAGE_KEY, result.budget);
      await invalidateAfterTurn(conversationId);
    } catch (err) {
      setText((cur) => cur || message);
      if (ctrl.signal.aborted) setStopped(true);
      else setChatError({ message: aiErrorMessage(err), code: err instanceof ApiError ? err.code : undefined });
      void qc.invalidateQueries({ queryKey: USAGE_KEY });
      await invalidateAfterTurn(conversationId);
    } finally {
      abortRef.current = null;
      setRun(null);
    }
  };
  const stop = () => abortRef.current?.abort();

  const setStatus = useApiMutation({
    fn: (status: 'ACTIVE' | 'ARCHIVED') => api.post<Conversation>(`ai/conversations/${id}/status`, { status }),
    success: false, invalidate: [['ai/conversations'], ['ai', 'conversation']],
  });

  const archived = conv?.status === 'ARCHIVED';
  const blocked = budgetBlock(usage.data);
  const blockedMessage = blocked === 'org' ? t('ai.errors.ai_org_token_budget_exceeded') : blocked === 'user' ? t('ai.errors.ai_token_budget_exceeded') : undefined;
  const tooLong = text.length > MAX_MESSAGE_LENGTH;
  const canSend = !!text.trim() && !tooLong && !running && !blocked && !archived && (!!id || !!agentType);
  const submit = () => {
    if (!canSend) return;
    const m = text.trim();
    setChatError(null);
    setStopped(false);
    setText('');
    void runTurn(m);
  };

  if (agents.isLoading) return <LoadingState />;
  if (agents.error) return <ErrorState error={agents.error} onRetry={() => void agents.refetch()} />;

  return (
    <div className="flex h-[calc(100vh-7rem)] min-h-[32rem] gap-4">
      <aside className="flex w-72 shrink-0 flex-col gap-4 rounded-xl border border-slate-200 bg-white p-4">
        <Button icon={<MessageSquarePlus className="h-4 w-4" />} onClick={() => navigate('/ai')} disabled={!available.length}>{t('ai.newChat')}</Button>
        <UsageMeter budget={usage.data} />
        <ConversationList activeId={id} />
      </aside>

      <section className="flex min-w-0 flex-1 flex-col rounded-xl border border-slate-200 bg-slate-50">
        <header className="flex items-center gap-2 border-b border-slate-200 bg-white px-4 py-3">
          <Bot className="h-5 w-5 text-brand-600" />
          <h1 className="truncate text-base font-semibold text-slate-900">{conv ? conv.title || `#${conv.id}` : t('ai.chatTitle')}</h1>
          {conv && <Badge tone="brand">{enumLabel('aiAgent', conv.agentType)}</Badge>}
          {conv && archived && <Badge tone="neutral">{enumLabel('aiConvStatus', 'ARCHIVED')}</Badge>}
          {conv && (
            <Button className="ml-auto" size="sm" variant="ghost" loading={setStatus.isPending}
              icon={archived ? <ArchiveRestore className="h-4 w-4" /> : <Archive className="h-4 w-4" />}
              onClick={() => setStatus.mutate(archived ? 'ACTIVE' : 'ARCHIVED')}>{archived ? t('ai.unarchive') : t('ai.archive')}</Button>
          )}
        </header>

        <div className="min-h-0 flex-1 space-y-5 overflow-y-auto p-4" data-testid="chat-log">
          {!id && (
            available.length === 0 ? <EmptyState message={t('ai.noAgents')} /> : (
              <div className="space-y-3">
                <h2 className="text-sm font-semibold text-slate-700">{t('ai.chooseAgent')}</h2>
                <AgentPicker agents={available} value={agentType} onChange={setAgentType} />
                <p className="text-sm text-slate-500">{t('ai.startHint')}</p>
              </div>
            )
          )}
          {id && detail.isLoading && <LoadingState />}
          {id && detail.error && <ErrorState error={detail.error} onRetry={() => void detail.refetch()} />}
          {visibleTurns.map((turn) => <TurnView key={turn.turnId} turn={turn} last={last} />)}
          {showRun && (
            <div className="space-y-3" data-testid="ai-pending">
              <div className="flex justify-end"><div className="max-w-[80%] whitespace-pre-wrap rounded-2xl rounded-tr-sm bg-brand-600/80 px-4 py-2 text-sm text-white">{showRun.prompt}</div></div>
              <div className="flex gap-2">
                <Bot className="mt-1 h-6 w-6 shrink-0 rounded-full bg-brand-100 p-1 text-brand-700" />
                <div className="min-w-0 max-w-[85%] rounded-2xl rounded-tl-sm border border-dashed border-slate-300 bg-white px-4 py-3">
                  <TurnProgressView progress={showRun.progress} />
                </div>
              </div>
            </div>
          )}
          {stopped && !running && <div role="status" data-testid="ai-stopped" className="rounded-md border border-slate-300 bg-white p-3 text-sm text-slate-700">{t('ai.stopped')}</div>}
          {chatError && (
            <div role="alert" data-testid="ai-error" className={clsx('rounded-md border p-3 text-sm',
              chatError.code && AI_BUDGET_ERROR_CODES.includes(chatError.code) ? 'border-red-300 bg-red-50 font-medium text-red-800' : 'border-amber-300 bg-amber-50 text-amber-900')}>
              {chatError.message}
            </div>
          )}
          <div ref={bottom} />
        </div>

        <footer className="border-t border-slate-200 bg-white p-3">
          {archived ? <p className="text-sm text-slate-500">{t('ai.archivedNotice')}</p> : (
            <form className="flex items-end gap-2" onSubmit={(e) => { e.preventDefault(); submit(); }}>
              <div className="flex-1">
                <Textarea rows={2} value={text} onChange={(e) => setText(e.target.value)} placeholder={t('ai.placeholder')} disabled={running || (!id && !available.length)}
                  invalid={tooLong} aria-label={t('ai.placeholder')}
                  onKeyDown={(e) => { if (e.key === 'Enter' && (e.ctrlKey || e.metaKey)) { e.preventDefault(); submit(); } }} />
                <div className={clsx('mt-0.5 text-right text-[11px]', tooLong ? 'text-red-600' : 'text-slate-400')}>
                  {tooLong ? t('ai.tooLong', { max: formatNumber(MAX_MESSAGE_LENGTH) }) : `${formatNumber(text.length)} / ${formatNumber(MAX_MESSAGE_LENGTH)}`}
                </div>
              </div>
              {running ? (
                <Button type="button" variant="danger" icon={<Square className="h-4 w-4" />} onClick={stop} data-testid="ai-stop">{t('ai.stop')}</Button>
              ) : (
                <Button type="submit" icon={<Send className="h-4 w-4" />} disabled={!canSend} title={blockedMessage}>{t('ai.send')}</Button>
              )}
            </form>
          )}
          {blockedMessage && !archived && <p className="mt-1 text-xs font-medium text-red-600" data-testid="ai-budget-blocked">{blockedMessage}</p>}
        </footer>
      </section>
    </div>
  );
}
