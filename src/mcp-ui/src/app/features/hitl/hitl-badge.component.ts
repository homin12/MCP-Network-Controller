import { Component, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { MatBadgeModule } from '@angular/material/badge';
import { MatButtonModule } from '@angular/material/button';
import { MatIconModule } from '@angular/material/icon';
import { MatTooltipModule } from '@angular/material/tooltip';

import { HitlStore } from '../../core/hitl/hitl.store';

@Component({
  selector: 'app-hitl-badge',
  standalone: true,
  imports: [RouterLink, MatBadgeModule, MatButtonModule, MatIconModule, MatTooltipModule],
  template: `
    <a
      mat-button
      routerLink="/hitl"
      routerLinkActive="active"
      matTooltip="Сценарии, ожидающие подтверждения"
      [matBadge]="count() || null"
      matBadgeColor="warn"
      matBadgeSize="small"
    >
      <mat-icon>approval</mat-icon>
      HITL
    </a>
  `,
  styles: [
    `
      :host {
        display: inline-flex;
      }
    `,
  ],
})
export class HitlBadgeComponent {
  private readonly store = inject(HitlStore);
  readonly count = this.store.count;
}