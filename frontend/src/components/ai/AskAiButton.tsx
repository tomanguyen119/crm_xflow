import { useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { Sparkles } from 'lucide-react';
import { useCan } from '@/lib/auth';
import { P } from '@/lib/permissions';
import { Button } from '@/components/ui/Button';

/** Record types that have a contextual "Ask AI" entry point and the agent that answers for them. */
export const ASK_AI_AGENT = { OPPORTUNITY: 'SALES', TICKET: 'SUPPORT', PROJECT: 'PROJECT', CAMPAIGN: 'MARKETING' } as const;
export type AskAiEntity = keyof typeof ASK_AI_AGENT;

/** URL of the AI chat preloaded with the record: the agent and a prompt that cites the record (`[TYPE#id]`) so the agent reads it with its tools. */
export function askAiUrl(entityType: AskAiEntity, prompt: string): string {
  const q = new URLSearchParams({ agent: ASK_AI_AGENT[entityType], prompt });
  return `/ai?${q.toString()}`;
}

/**
 * "Ask AI" button of a detail page. Visible only to users who may use the matching agent; the chat opens with the prompt filled in and
 * nothing is sent until the user presses Send (the agent then reads the record with the user's own permissions).
 */
export function AskAiButton({ entityType, id, label }: { entityType: AskAiEntity; id: number; label?: string | null }) {
  const { t } = useTranslation();
  const can = useCan();
  const navigate = useNavigate();
  const agent = ASK_AI_AGENT[entityType];
  if (!can([P.AiUse, `ai.agents.${agent.toLowerCase()}`])) return null;
  const prompt = t(`aiX.prompt.${entityType}`, { id, label: label || `#${id}` });
  return (
    <Button size="sm" variant="secondary" icon={<Sparkles className="h-4 w-4" />} title={t('aiX.askAiTitle')} data-testid="ask-ai"
      onClick={() => navigate(askAiUrl(entityType, prompt))}>
      {t('aiX.askAi')}
    </Button>
  );
}
