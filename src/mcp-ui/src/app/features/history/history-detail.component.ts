import {
  Component,
  DestroyRef,
  OnInit,
  computed,
  inject,
  signal,
} from '@angular/core';
import { CommonModule } from '@angular/common';
import { ActivatedRoute, Router } from '@angular/router';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';

import { MatButtonModule } from '@angular/material/button';
import { MatCardModule } from '@angular/material/card';
import { MatChipsModule } from '@angular/material/chips';
import { MatExpansionModule } from '@angular/material/expansion';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatTableModule } from '@angular/material/table';
import { MatTabsModule } from '@angular/material/tabs';
import { MatTooltipModule } from '@angular/material/tooltip';

import { HistoryApiService } from '../../core/api/history-api.service';
import {
  HitlDecisionRecord,
  SessionDetailResponse,
  ToolCallRecord,
  ValidationRecord,
} from '../../core/api/models';
import {
  formatDuration,
  prettyJson,
  safeJsonParse,
} from '../../core/utils/json.util';

interface ValidationIssue {
  severity?: string;
  message?: string;
  device?: string | null;
  line?: number | null;
  suggestion?: string | null;
  rule_name?: string | null;
}

@Component({
  selector: 'app-history-detail',
  standalone: true,
  imports: [
    CommonModule,
    MatButtonModule,
    MatCardModule,
    MatChipsModule,
    MatExpansionModule,
    MatIconModule,
    MatProgressSpinnerModule,
    MatTableModule,
    MatTabsModule,
    MatTooltipModule,
  ],
  templateUrl: './history-detail.component.html',
  styleUrl: './history-detail.component.scss',
})
export class HistoryDetailComponent implements OnInit {
  private readonly api = inject(HistoryApiService);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly destroyRef = inject(DestroyRef);

  readonly loading = signal(true);
  readonly error = signal<string | null>(null);
  readonly data = signal<SessionDetailResponse | null>(null);

  readonly session = computed(() => this.data()?.session ?? null);
  readonly toolCalls = computed(() => this.data()?.tool_calls ?? []);
  readonly validations = computed(() => this.data()?.validations ?? []);
  readonly hitlDecisions = computed(() => this.data()?.hitl_decisions ?? []);
  readonly checkpoints = computed(() => this.data()?.checkpoints ?? []);

  readonly hitlColumns = [
    'request_id',
    'tool_name',
    'priority',
    'status',
    'reason',
    'requested_at',
    'decided_at',
    'wait',
  ] as const;

  readonly validationColumns = [
    'passed',
    'tool_name',
    'issues',
    'duration',
    'created_at',
  ] as const;

  readonly validationIssueColumns = [
    'severity',
    'device',
    'message',
    'rule_name',
  ] as const;

  ngOnInit(): void {
    this.route.paramMap
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe((params) => {
        const id = params.get('id');
        if (id) this.load(id);
      });
  }

  back(): void {
    this.router.navigate(['/history']);
  }

  refresh(): void {
    const id = this.session()?.session_id;
    if (id) this.load(id);
  }

  formatDuration = formatDuration;
  prettyJson = prettyJson;

  trackById = (_: number, item: { id: number }) => item.id;
  trackHitl = (_: number, item: HitlDecisionRecord) => item.id;
  trackValidation = (_: number, item: ValidationRecord) => item.id;

  statusColor(status: string): 'primary' | 'accent' | 'warn' | undefined {
    const s = (status || '').toLowerCase();
    if (s === 'success' || s === 'approved' || s === 'completed') return 'primary';
    if (s === 'error' || s === 'failed' || s === 'rejected') return 'warn';
    if (s === 'running' || s === 'pending' || s === 'in_progress') return 'accent';
    return undefined;
  }

  severityColor(
    sev: string | undefined,
  ): 'primary' | 'accent' | 'warn' | undefined {
    const s = (sev || '').toLowerCase();
    if (s === 'error' || s === 'critical') return 'warn';
    if (s === 'warning') return 'accent';
    return undefined;
  }

  parseIssues(v: ValidationRecord): ValidationIssue[] {
    return safeJsonParse<ValidationIssue[]>(v.issues) ?? [];
  }

  toolCallSuccessColor(tc: ToolCallRecord): 'primary' | 'warn' | undefined {
    return tc.success ? 'primary' : 'warn';
  }

  private load(id: string): void {
    this.loading.set(true);
    this.error.set(null);

    this.api.getSession(id).subscribe({
      next: (res) => {
        this.data.set(res);
        this.loading.set(false);
      },
      error: (err: Error) => {
        this.error.set(err.message);
        this.loading.set(false);
      },
    });
  }
}