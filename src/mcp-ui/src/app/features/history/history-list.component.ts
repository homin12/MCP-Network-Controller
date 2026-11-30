import {
  Component,
  OnInit,
  inject,
  signal,
} from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { Subscription } from 'rxjs';

import { MatButtonModule } from '@angular/material/button';
import { MatChipsModule } from '@angular/material/chips';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatIconModule } from '@angular/material/icon';
import { MatPaginatorModule, PageEvent } from '@angular/material/paginator';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatSelectModule } from '@angular/material/select';
import { MatTableModule } from '@angular/material/table';
import { MatTooltipModule } from '@angular/material/tooltip';

import { HistoryApiService } from '../../core/api/history-api.service';
import { SessionSummary } from '../../core/api/models';
import { formatDuration, prettyJson } from '../../core/utils/json.util';

@Component({
  selector: 'app-history-list',
  standalone: true,
  imports: [
    CommonModule,
    FormsModule,
    MatButtonModule,
    MatChipsModule,
    MatFormFieldModule,
    MatIconModule,
    MatPaginatorModule,
    MatProgressSpinnerModule,
    MatSelectModule,
    MatTableModule,
    MatTooltipModule,
  ],
  templateUrl: './history-list.component.html',
  styleUrl: './history-list.component.scss',
})
export class HistoryListComponent implements OnInit {
  private readonly api = inject(HistoryApiService);
  private readonly router = inject(Router);

  readonly sessions = signal<SessionSummary[]>([]);
  readonly total = signal(0);
  readonly loading = signal(false);
  readonly error = signal<string | null>(null);

  readonly filterPlatform = signal<string | null>(null);
  readonly filterStatus = signal<string | null>(null);
  readonly pageIndex = signal(0);
  readonly pageSize = signal(25);

  readonly columns = [
    'intent',
    'platform',
    'task_type',
    'status',
    'started_at',
    'duration',
    'counters',
  ] as const;

  private loadSub?: Subscription;

  ngOnInit(): void {
    this.load();
  }

  trackBySessionId = (_: number, s: SessionSummary) => s.session_id;

  onFilterChange(): void {
    this.pageIndex.set(0);
    this.load();
  }

  onPage(event: PageEvent): void {
    this.pageIndex.set(event.pageIndex);
    this.pageSize.set(event.pageSize);
    this.load();
  }

  openSession(s: SessionSummary): void {
    this.router.navigate(['/history', s.session_id]);
  }

  refresh(): void {
    this.load();
  }

  formatDuration = formatDuration;

  statusColor(status: string): 'primary' | 'accent' | 'warn' | undefined {
    const s = (status || '').toLowerCase();
    if (s === 'success' || s === 'completed') return 'primary';
    if (s === 'error' || s === 'failed') return 'warn';
    if (s === 'running' || s === 'in_progress') return 'accent';
    return undefined;
  }

  metadataSource(s: SessionSummary): string {
    const parsed = prettyJson(s.metadata);
    return parsed === '—' ? '' : parsed;
  }

  private load(): void {
    this.loadSub?.unsubscribe();
    this.loading.set(true);
    this.error.set(null);

    this.loadSub = this.api
      .listSessions({
        platform: this.filterPlatform(),
        status: this.filterStatus(),
        limit: this.pageSize(),
        offset: this.pageIndex() * this.pageSize(),
      })
      .subscribe({
        next: (res) => {
          this.sessions.set(res.sessions ?? []);
          this.total.set(res.count ?? 0);
          this.loading.set(false);
        },
        error: (err: Error) => {
          this.error.set(err.message);
          this.loading.set(false);
        },
      });
  }
}