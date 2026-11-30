import {
  Component,
  Inject,
  OnInit,
  computed,
  inject,
  signal,
} from '@angular/core';
import { CommonModule } from '@angular/common';
import { MAT_DIALOG_DATA, MatDialogModule } from '@angular/material/dialog';
import { MatButtonModule } from '@angular/material/button';
import { MatChipsModule } from '@angular/material/chips';
import { MatExpansionModule } from '@angular/material/expansion';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatTableModule } from '@angular/material/table';
import { MatTooltipModule } from '@angular/material/tooltip';

import { HitlApiService } from '../../core/api/hitl-api.service';
import {
  HitlStatusResponse,
  PendingApproval,
} from '../../core/api/models';

const PENDING_KEYS = new Set<string>([
  'id', 'intent', 'project_id', 'commands_count', 'priority', 'created_at',
  'expires_in', 'validation_passed', 'has_issues', 'status', 'platform',
  'task_type', 'summary', 'reason', 'commands', 'devices',
]);

const REQUEST_KEYS = new Set<string>([
  'id', 'session_id', 'intent', 'project_id', 'commands', 'validation_result',
  'status', 'priority', 'created_at', 'expires_at', 'approved_at',
  'rejected_at', 'approved_by', 'reason', 'metadata',
]);

@Component({
  selector: 'app-approval-detail-dialog',
  standalone: true,
  imports: [
    CommonModule,
    MatDialogModule,
    MatButtonModule,
    MatChipsModule,
    MatExpansionModule,
    MatIconModule,
    MatProgressSpinnerModule,
    MatTableModule,
    MatTooltipModule,
  ],
  templateUrl: './approval-detail-dialog.component.html',
  styleUrl: './approval-detail-dialog.component.scss',
})
export class ApprovalDetailDialogComponent implements OnInit {
  private readonly api = inject(HitlApiService);

  readonly loading = signal(false);
  readonly loadError = signal<string | null>(null);
  readonly statusResponse = signal<HitlStatusResponse | null>(null);

  readonly detail = computed(() => this.statusResponse()?.request ?? null);

  readonly effectiveStatus = computed<string>(() => {
    const raw = this.statusResponse()?.status;
    if (typeof raw === 'string' && !this.isCoroutineStatus(raw)) return raw;
    return this.detail()?.status ?? (this.data.status as string) ?? 'pending';
  });

  readonly priority = computed(
    () => this.detail()?.priority ?? this.data.priority ?? null,
  );
  readonly projectId = computed(
    () => this.detail()?.project_id ?? this.data.project_id ?? null,
  );
  readonly intent = computed(
    () => this.detail()?.intent ?? this.data.intent ?? this.data.summary ?? null,
  );
  readonly reason = computed(
    () => this.detail()?.reason ?? this.data.reason ?? null,
  );
  readonly createdAt = computed(
    () => this.detail()?.created_at ?? this.data.created_at ?? null,
  );
  readonly expiresAt = computed(() => this.detail()?.expires_at ?? null);
  readonly approvedAt = computed(() => this.detail()?.approved_at ?? null);
  readonly rejectedAt = computed(() => this.detail()?.rejected_at ?? null);
  readonly approvedBy = computed(() => this.detail()?.approved_by ?? null);

  readonly validation = computed(() => this.detail()?.validation_result ?? null);
  readonly commands = computed(() => this.detail()?.commands ?? []);

  readonly metadataEntries = computed<[string, unknown][]>(() => {
    const meta = this.detail()?.metadata;
    return meta ? Object.entries(meta) : [];
  });

  readonly extras = computed<Record<string, unknown>>(() => {
    const out: Record<string, unknown> = {};
    const addExtras = (
      obj: Record<string, unknown>,
      known: Set<string>,
    ): void => {
      for (const [k, v] of Object.entries(obj)) {
        if (!known.has(k)) out[k] = v;
      }
    };
    addExtras(this.data as unknown as Record<string, unknown>, PENDING_KEYS);
    const req = this.detail();
    if (req) addExtras(req as unknown as Record<string, unknown>, REQUEST_KEYS);
    return out;
  });

  readonly hasExtras = computed(() => Object.keys(this.extras()).length > 0);

  readonly validationColumns = [
    'severity',
    'device',
    'message',
    'rule_name',
  ] as const;

  constructor(@Inject(MAT_DIALOG_DATA) readonly data: PendingApproval) {}

  ngOnInit(): void {
    this.loadStatus();
  }

  loadStatus(): void {
    this.loading.set(true);
    this.loadError.set(null);

    this.api.getStatus(this.data.id).subscribe({
      next: (res) => {
        this.statusResponse.set(res);
        this.loading.set(false);
      },
      error: (err: Error) => {
        this.loadError.set(err.message);
        this.loading.set(false);
      },
    });
  }


  isCoroutineStatus(s: unknown): boolean {
    return typeof s === 'string' && s.includes('<coroutine');
  }

  statusColor(
    status: string,
  ): 'primary' | 'accent' | 'warn' | undefined {
    const s = (status || '').toLowerCase();
    if (s === 'pending' || s === 'awaiting') return 'accent';
    if (s === 'approved' || s === 'success') return 'primary';
    if (s === 'rejected' || s === 'error' || s === 'expired') return 'warn';
    return undefined;
  }

  statusIcon(status: string): string {
    const s = (status || '').toLowerCase();
    if (s === 'pending' || s === 'awaiting') return 'hourglass_top';
    if (s === 'approved' || s === 'success') return 'check_circle';
    if (s === 'rejected' || s === 'error') return 'cancel';
    if (s === 'expired') return 'timer_off';
    return 'help_outline';
  }

  severityColor(
    severity: string,
  ): 'primary' | 'accent' | 'warn' | undefined {
    const s = (severity || '').toLowerCase();
    if (s === 'error' || s === 'critical') return 'warn';
    if (s === 'warning') return 'accent';
    return undefined;
  }

  parseArgs(args: unknown): string {
    if (args == null) return '—';
    if (typeof args === 'string') {
      try {
        return JSON.stringify(JSON.parse(args), null, 2);
      } catch {
        return args;
      }
    }
    try {
      return JSON.stringify(args, null, 2);
    } catch {
      return String(args);
    }
  }

  formatDuration(ms: number | null | undefined): string {
    if (ms == null) return '—';
    if (ms < 1000) return `${ms.toFixed(1)} ms`;
    return `${(ms / 1000).toFixed(2)} s`;
  }

  stringify(v: unknown): string {
    if (v == null) return '—';
    if (typeof v === 'object') {
      try {
        return JSON.stringify(v);
      } catch {
        return String(v);
      }
    }
    return String(v);
  }
}