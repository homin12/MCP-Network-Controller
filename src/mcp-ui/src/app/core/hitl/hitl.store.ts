import { Injectable, computed, inject, signal } from '@angular/core';
import { Subscription, interval } from 'rxjs';
import { MatSnackBar } from '@angular/material/snack-bar';

import { HitlApiService } from '../api/hitl-api.service';
import { PendingApproval } from '../api/models';

const DEFAULT_POLL_MS = 8_000;

/** Сколько секунд "скрывать" недавно обработанный сценарий из списка,
 *  даже если backend ещё не успел его убрать (race между UI и poll-циклом). */
const RECENT_TTL_MS = 30_000;

@Injectable({ providedIn: 'root' })
export class HitlStore {
  private readonly api = inject(HitlApiService);
  private readonly snackBar = inject(MatSnackBar);

  private readonly _pending = signal<PendingApproval[]>([]);
  private readonly _loading = signal(false);
  private readonly _error = signal<string | null>(null);
  private readonly _busyIds = signal<ReadonlySet<string>>(new Set());
  private readonly _polling = signal(false);

  readonly pending = this._pending.asReadonly();
  readonly loading = this._loading.asReadonly();
  readonly error = this._error.asReadonly();
  readonly busyIds = this._busyIds.asReadonly();
  readonly polling = this._polling.asReadonly();
  readonly count = computed(() => this._pending().length);

  private pollSub?: Subscription;
  private readonly recentlyActioned = new Map<string, number>();

  /** Идемпотентно: запускает опрос только если он ещё не идёт. */
  ensurePolling(intervalMs = DEFAULT_POLL_MS): void {
    if (this.pollSub) return;
    this._polling.set(true);
    this.refresh();
    this.pollSub = interval(intervalMs).subscribe(() =>
      this.refresh({ silent: true }),
    );
  }

  stopPolling(): void {
    this.pollSub?.unsubscribe();
    this.pollSub = undefined;
    this._polling.set(false);
  }

  togglePolling(intervalMs = DEFAULT_POLL_MS): void {
    this._polling() ? this.stopPolling() : this.ensurePolling(intervalMs);
  }

  refresh(opts: { silent?: boolean } = {}): void {
    if (!opts.silent) this._loading.set(true);

    this.api.listPending().subscribe({
      next: (list) => {
        this._pending.set(this.filterRecentlyActioned(list));
        this._error.set(null);
        this._loading.set(false);
      },
      error: (err: Error) => {
        this._error.set(err.message);
        this._loading.set(false);
      },
    });
  }

  approve(id: string, reason?: string): void {
  if (this._busyIds().has(id)) return;
  this.setBusy(id, true);

  this.api
    .approve({ request_id: id, reason: reason ?? null })
    .subscribe({
      next: () => {
        this.markActioned(id);
        this.removeFromPending(id);
        this.snackBar.open('Сценарий одобрен, деплой запущен', 'OK', {
          duration: 4000,
        });
      },
      error: (err: Error) => {
        this.snackBar.open(`Не удалось одобрить: ${err.message}`, 'Закрыть', {
          duration: 6000,
        });
      },
      complete: () => this.setBusy(id, false),
    });
}

reject(id: string, reason: string): void {
  if (this._busyIds().has(id)) return;
  this.setBusy(id, true);

  this.api
    .reject({ request_id: id, reason })
    .subscribe({
      next: () => {
        this.markActioned(id);
        this.removeFromPending(id);
        this.snackBar.open('Сценарий отклонён', 'OK', { duration: 4000 });
      },
      error: (err: Error) => {
        this.snackBar.open(`Не удалось отклонить: ${err.message}`, 'Закрыть', {
          duration: 6000,
        });
      },
      complete: () => this.setBusy(id, false),
    });
}

private removeFromPending(id: string): void {
  this._pending.update((list) => list.filter((p) => p.id !== id));
}

  private setBusy(id: string, busy: boolean): void {
    this._busyIds.update((set) => {
      const next = new Set(set);
      busy ? next.add(id) : next.delete(id);
      return next;
    });
  }

  private markActioned(id: string): void {
    this.recentlyActioned.set(id, Date.now());
  }

  private filterRecentlyActioned(list: PendingApproval[]): PendingApproval[] {
  const now = Date.now();
  return list.filter((p) => {
    const t = this.recentlyActioned.get(p.id);
    if (t === undefined) return true;
    if (now - t > RECENT_TTL_MS) {
      this.recentlyActioned.delete(p.id);
      return true;
    }
    return false;
  });
}
}