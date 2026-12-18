/** AI Agent Center DTOs (docs/API_CONTRACT.md "AI Agent Center"). */
export interface RecordRef { entityType: string; id: number; code?: string | null; label?: string | null }

export interface AgentInfo { agentType: string; permission: string; tools: string[] }
/** Token budget of the UTC day: the caller's own and the organisation-wide one (orgLimit 0 = no organisation cap, orgRemaining null then). */
export interface AiBudget {
  usedToday: number; dailyBudget: number; remaining: number; maxToolIterations: number;
  orgUsed: number; orgLimit: number; orgRemaining: number | null;
}

export interface Conversation {
  id: number; agentType: string; title: string; status: 'ACTIVE' | 'ARCHIVED' | string; model?: string | null;
  totalInputTokens: number; totalOutputTokens: number; totalCost: number; lastMessageAt?: string | null; createdAt: string;
}

export interface ConversationMessage {
  id: number; turnId: string; role: string; kind: 'PROMPT' | 'ANSWER' | 'TOOL_USE' | 'TOOL_RESULT' | string; text?: string | null;
  outcome?: string | null; stopReason?: string | null; refusalCategory?: string | null; citations: RecordRef[]; unverifiedNumbers: string[];
  unverifiedCitations?: string[] | null;
  /** The answer failed grounding in BLOCK mode: `text` is the notice, the model's answer is only in `withheldText` (admins only). */
  withheld?: boolean; withheldText?: string | null;
  inputTokens: number; outputTokens: number; cost?: number | null; createdAt: string;
}

export interface ToolCall {
  id: number; turnId: string; toolName: string; arguments: unknown; resultSummary?: string | null; records: RecordRef[];
  isError: boolean; durationMs: number; createdAt: string;
}

export interface AgentAction {
  id: number; code: string; conversationId: number; agentType: string; actionType: string; status: string;
  entityType: string; entityId: number; entityCode?: string | null; title: string; reason?: string | null;
  payload: Record<string, unknown>; proposedBy: number; proposedByName?: string | null; decidedBy?: number | null; decidedByName?: string | null;
  decidedAt?: string | null; decisionNote?: string | null; executedAt?: string | null; result?: unknown; error?: string | null; createdAt: string;
  requiredPermissions: string[]; canConfirm: boolean;
}

export interface ConversationDetail { conversation: Conversation; messages: ConversationMessage[]; toolCalls: ToolCall[]; actions: AgentAction[] }

export interface TurnAnswer {
  messageId: number; text: string; outcome: string; stopReason?: string | null; refusalCategory?: string | null;
  citations: RecordRef[]; unverifiedCitations: string[]; unverifiedNumbers: string[];
  withheld: boolean; withheldText?: string | null;
}
export interface TurnUsage { inputTokens: number; outputTokens: number; cacheReadTokens: number; cacheWriteTokens: number; cost?: number | null; modelCalls: number }
export interface TurnResult {
  conversationId: number; turnId: string; answer: TurnAnswer; toolCalls: ToolCall[]; sources: RecordRef[]; proposedActions: AgentAction[];
  usage: TurnUsage; budget: AiBudget;
}
export interface StartConversationResult { conversation: Conversation; turn?: TurnResult | null }

export type GroundingMode = 'BLOCK' | 'WARN';
export interface AgentPolicy {
  dailyTokenBudgetPerUser: number; maxToolIterations: number; maxTokensPerResponse: number; digestEnabled: boolean;
  /** 0 = no organisation-wide cap. */
  dailyTokenBudgetOrg: number;
  groundingMode: GroundingMode;
}
export interface AiSettings { policy: AgentPolicy; provider: Record<string, unknown> | null }
export interface Insight { id: number; insightType: string; forDate: string; title: string; body: string; createdAt: string }

/** Events of `POST ai/conversations/{id}/messages/stream` (text/event-stream). */
export type StreamStatus = { phase: 'thinking' } | { phase: 'tool'; tool: string } | { phase: 'verifying' } | { phase: 'retrying' };
export interface StreamToolResult { tool: string; isError: boolean; recordCount: number }
export interface StreamError { code?: string | null; title?: string | null; status?: number | null }
