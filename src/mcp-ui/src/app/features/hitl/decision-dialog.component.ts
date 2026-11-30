import { Component, Inject, inject } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import {
  MAT_DIALOG_DATA,
  MatDialogModule,
  MatDialogRef,
} from '@angular/material/dialog';
import { MatButtonModule } from '@angular/material/button';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatIconModule } from '@angular/material/icon';
import { A11yModule } from '@angular/cdk/a11y';

export type DecisionMode = 'approve' | 'reject';

export interface DecisionDialogData {
  mode: DecisionMode;
  requestId: string;
  intent?: string;
}

export interface DecisionDialogResult {
  reason?: string;
}

@Component({
  selector: 'app-decision-dialog',
  standalone: true,
  imports: [
    CommonModule,
    ReactiveFormsModule,
    MatDialogModule,
    MatButtonModule,
    MatFormFieldModule,
    MatInputModule,
    MatIconModule,
    A11yModule,
  ],
  templateUrl: './decision-dialog.component.html',
  styleUrl: './decision-dialog.component.scss',
})
export class DecisionDialogComponent {
  private readonly fb = inject(FormBuilder);
  private readonly dialogRef = inject(
    MatDialogRef<DecisionDialogComponent, DecisionDialogResult>,
  );

  readonly form;

  constructor(@Inject(MAT_DIALOG_DATA) readonly data: DecisionDialogData) {
    const isReject = data.mode === 'reject';
    this.form = this.fb.nonNullable.group({
      reason: [
        '',
        isReject
          ? [Validators.required, Validators.minLength(3), Validators.maxLength(500)]
          : [Validators.maxLength(500)],
      ],
    });
  }

  cancel(): void {
    this.dialogRef.close();
  }

  confirm(): void {
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      return;
    }
    const reason = this.form.controls.reason.value.trim();
    this.dialogRef.close({ reason: reason || undefined });
  }
}