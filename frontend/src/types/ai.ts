/** AI Agent Center DTOs (docs/API_CONTRACT.md "AI Agent Center"). */
export interface RecordRef { entityType: string; id: number; code?: string | null; label?: string | null }

export interface AgentInfo { agentType: string; permission: string; tools: string[] }
export interface AiBudget { usedToday: number; dailyBudget: number; remaining: number; maxToolIterations: number }

export interface Conversation {
  id: number; agentType: string; title: string; status: 'ACTIVE' | 'ARCHIVED' | string; model?: string | null;
  totalInputTokens: number; totalOutputTokens: number; totalCost: number; lastMessageAt?: string | null; createdAt: string;
}

export interface ConversationMessage {
  id: number; turnId: string; role: string; kind: 'PROMPT' | 'ANSWER' | 'TOOL_USE' | 'TOOL_RESULT' | string; text?: string | null;
  outcome?: string | null; stopReason?: string | null; refusalCategory?: string | null; citations: RecordRef[]; unverifiedNumbers: string[];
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
}
export interface TurnUsage { inputTokens: number; outputTokens: number; cacheReadTokens: number; cacheWriteTokens: number; cost?: number | null; modelCalls: number }
export interface TurnResult {
  conversationId: number; turnId: string; answer: TurnAnswer; toolCalls: ToolCall[]; sources: RecordRef[]; proposedActions: AgentAction[];
  usage: TurnUsage; budget: AiBudget;
}
export interface StartConversationResult { conversation: Conversation; turn?: TurnResult | null }

export interface AgentPolicy { dailyTokenBudgetPerUser: number; maxToolIterations: number; maxTokensPerResponse: number; digestEnabled: boolean }
export interface AiSettings { policy: AgentPolicy; provider: Record<string, unknown> | null }
export interface Insight { id: number; insightType: string; forDate: string; title: string; body: string; createdAt: string }
