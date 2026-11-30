import { Component, OnInit, inject } from '@angular/core';
import { CommonModule } from '@angular/common';
import { MatButtonModule } from '@angular/material/button';
import { MatCardModule } from '@angular/material/card';
import { MatChipsModule } from '@angular/material/chips';
import { MatDialog, MatDialogModule } from '@angular/material/dialog';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatSlideToggleModule } from '@angular/material/slide-toggle';
import { MatTooltipModule } from '@angular/material/tooltip';

import { HitlStore } from '../../core/hitl/hitl.store';
import { PendingApproval } from '../../core/api/models';
import { ApprovalDetailDialogComponent } from './approval-detail-dialog.component';
import {
  DecisionDialogComponent,
  DecisionDialogData,
  DecisionDialogResult,
  DecisionMode,
} from './decision-dialog.component';

@Component({
  selector: 'app-hitl-page',
  standalone: true,
  imports: [
    CommonModule,
    MatButtonModule,
    MatCardModule,
    MatChipsModule,
    MatDialogModule,
    MatIconModule,
    MatProgressSpinnerModule,
    MatSlideToggleModule,
    MatTooltipModule,
  ],
  templateUrl: './hitl-page.component.html',
  styleUrl: './hitl-page.component.scss',
})
export class HitlPageComponent implements OnInit {
  private readonly store = inject(HitlStore);
  private readonly dialog = inject(MatDialog);

  readonly pending = this.store.pending;
  readonly loading = this.store.loading;
  readonly error = this.store.error;
  readonly polling = this.store.polling;
  readonly busyIds = this.store.busyIds;

  ngOnInit(): void {
    this.store.ensurePolling();
  }

  refresh(): void {
    this.store.refresh();
  }

  togglePolling(): void {
    this.store.togglePolling();
  }

  trackByRequestId = (_: number, p: PendingApproval) => p.id;

  isBusy(p: PendingApproval): boolean {
  return this.busyIds().has(p.id);
    }

  openDetails(p: PendingApproval): void {
    this.dialog.open(ApprovalDetailDialogComponent, {
      data: p,
      width: '900px',
      maxWidth: '95vw',
      maxHeight: '90vh',
    });
  }

  askApprove(p: PendingApproval): void {
    this.openDecision('approve', p);
  }

  askReject(p: PendingApproval): void {
    this.openDecision('reject', p);
  }
  
private openDecision(mode: DecisionMode, p: PendingApproval): void {
  const data: DecisionDialogData = {
    mode,
    requestId: p.id,
    intent: p.intent ?? p.summary,
  };

    this.dialog
    .open<DecisionDialogComponent, DecisionDialogData, DecisionDialogResult>(
      DecisionDialogComponent,
      { data, width: '520px', maxWidth: '95vw' },
    )
    .afterClosed()
    .subscribe((res) => {
      if (!res) return;
      if (mode === 'approve') {
        this.store.approve(p.id, res.reason);
      } else {
        this.store.reject(p.id, res.reason!);
      }
    });
}
}