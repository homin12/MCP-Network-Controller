import { IntentResult } from '../../core/api/models';

export type ChatRole = 'user' | 'assistant' | 'system';

export interface ChatMessage {
  id: string;
  role: ChatRole;
  timestamp: Date;

  text?: string;
  platform?: string;
  projectId?: string | null;

  response?: IntentResult;
  error?: string;
  pending?: boolean;
}