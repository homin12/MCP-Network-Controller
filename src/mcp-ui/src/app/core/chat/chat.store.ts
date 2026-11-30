import { Injectable, inject, signal } from '@angular/core';
import { MatSnackBar } from '@angular/material/snack-bar';

import { McpClientApiService } from '../api/mcp-client-api.service';
import { ChatMessage } from '../../features/chat/chat-message.model';

const SESSION_KEY = 'mcp.chat.history.v1';

export interface ChatDraft {
  text: string;
  platform: string;
  projectId: string;
}

@Injectable({ providedIn: 'root' })
export class ChatStore {
  private readonly api = inject(McpClientApiService);
  private readonly snackBar = inject(MatSnackBar);

  private readonly _messages = signal<ChatMessage[]>(this.loadFromSession());
  private readonly _busy = signal(false);
  private readonly _draft = signal<ChatDraft>({
    text: '',
    platform: 'gns3',
    projectId: '',
  });

  readonly messages = this._messages.asReadonly();
  readonly busy = this._busy.asReadonly();
  readonly draft = this._draft.asReadonly();

  updateDraft(patch: Partial<ChatDraft>): void {
    this._draft.update((d) => ({ ...d, ...patch }));
  }

  clear(): void {
    if (this._busy()) return;
    this._messages.set([]);
    this.persist();
  }

  send(): void {
    const draft = this._draft();
    const text = draft.text.trim();
    if (!text || this._busy()) return;

    const platform = draft.platform;
    const projectId = draft.projectId.trim() || null;

    const userMsg: ChatMessage = {
      id: crypto.randomUUID(),
      role: 'user',
      timestamp: new Date(),
      text,
      platform,
      projectId,
    };
    const pendingMsg: ChatMessage = {
      id: crypto.randomUUID(),
      role: 'assistant',
      timestamp: new Date(),
      pending: true,
    };

    this._messages.update((m) => [...m, userMsg, pendingMsg]);
    this._draft.update((d) => ({ ...d, text: '' }));
    this._busy.set(true);
    this.persist();

    this.api.processIntent({ text, platform, project_id: projectId }).subscribe({
      next: (result) => {
        this._messages.update((list) =>
          list.map((m) =>
            m.id === pendingMsg.id
              ? { ...m, pending: false, response: result }
              : m,
          ),
        );
        this._busy.set(false);
        this.persist();
      },
      error: (err: Error) => {
        this._messages.update((list) =>
          list.map((m) =>
            m.id === pendingMsg.id
              ? { ...m, pending: false, error: err.message }
              : m,
          ),
        );
        this._busy.set(false);
        this.persist();
        this.snackBar.open(`Ошибка: ${err.message}`, 'Закрыть', {
          duration: 6000,
        });
      },
    });
  }


  private persist(): void {
    try {
      const serializable = this._messages().map((m) => ({
        ...m,
        timestamp: m.timestamp.toISOString(),
      }));
      sessionStorage.setItem(SESSION_KEY, JSON.stringify(serializable));
    } catch {
    }
  }

  private loadFromSession(): ChatMessage[] {
    try {
      const raw = sessionStorage.getItem(SESSION_KEY);
      if (!raw) return [];
      const parsed = JSON.parse(raw) as Array<Record<string, unknown>>;
      return parsed
        .filter((m) => m && !m['pending'])
        .map((m) => ({
          ...(m as unknown as ChatMessage),
          timestamp: new Date(m['timestamp'] as string),
        }));
    } catch {
      return [];
    }
  }
}