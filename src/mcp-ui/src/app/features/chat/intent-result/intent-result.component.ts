import { Component, Input, computed } from '@angular/core';
import { CommonModule } from '@angular/common';

import { MatCardModule } from '@angular/material/card';
import { MatChipsModule } from '@angular/material/chips';
import { MatExpansionModule } from '@angular/material/expansion';
import { MatIconModule } from '@angular/material/icon';
import { MatTableModule } from '@angular/material/table';
import { MatTooltipModule } from '@angular/material/tooltip';

import { IntentResult, ReActStep } from '../../../core/api/models';

@Component({
  selector: 'app-intent-result',
  standalone: true,
  imports: [
    CommonModule,
    MatCardModule,
    MatChipsModule,
    MatExpansionModule,
    MatIconModule,
    MatTableModule,
    MatTooltipModule,
  ],
  templateUrl: './intent-result.component.html',
  styleUrl: './intent-result.component.scss',
})
export class IntentResultComponent {
  @Input({ required: true }) result!: IntentResult;

  readonly deviceColumns = ['name', 'type', 'status', 'console'] as const;
  readonly commandColumns = ['device', 'cli', 'tool'] as const;

  readonly isSuccess = computed(() => this.result?.status === 'success');

  statusColor(status: string): 'primary' | 'accent' | 'warn' | undefined {
    if (status === 'success') return 'primary';
    if (status === 'error') return 'warn';
    return undefined;
  }

  asJson(v: unknown): string {
    try {
      return JSON.stringify(v, null, 2);
    } catch {
      return String(v);
    }
  }

  stepTitle(step: ReActStep, index: number): string {
    return step.tool ? `${index + 1}. ${step.tool}` : `Шаг ${index + 1}`;
  }

  get summaryText(): string | null {
    const r = this.result?.result;
    if (!r || typeof r !== 'object') return null;
    const s = (r as Record<string, unknown>)['summary'];
    return typeof s === 'string' && s.trim().length > 0 ? s : null;
  }

  get messageText(): string | null {
    const m = this.result?.message;
    if (typeof m !== 'string' || !m.trim()) return null;
    return m === this.summaryText ? null : m;
  }
}