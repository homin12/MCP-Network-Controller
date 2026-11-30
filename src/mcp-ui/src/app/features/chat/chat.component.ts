import {
  Component,
  ElementRef,
  ViewChild,
  effect,
  inject,
} from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';

import { MatButtonModule } from '@angular/material/button';
import { MatChipsModule } from '@angular/material/chips';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatIconModule } from '@angular/material/icon';
import { MatInputModule } from '@angular/material/input';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatSelectModule } from '@angular/material/select';
import { MatSnackBarModule } from '@angular/material/snack-bar';
import { MatTooltipModule } from '@angular/material/tooltip';
import { TextFieldModule } from '@angular/cdk/text-field';

import { ChatStore } from '../../core/chat/chat.store';
import { ChatMessage } from './chat-message.model';
import { IntentResultComponent } from './intent-result/intent-result.component';

@Component({
  selector: 'app-chat',
  standalone: true,
  imports: [
    CommonModule,
    FormsModule,
    MatButtonModule,
    MatChipsModule,
    MatFormFieldModule,
    MatIconModule,
    MatInputModule,
    MatProgressSpinnerModule,
    MatSelectModule,
    MatSnackBarModule,
    MatTooltipModule,
    TextFieldModule,
    IntentResultComponent,
  ],
  templateUrl: './chat.component.html',
  styleUrl: './chat.component.scss',
})
export class ChatComponent {
  private readonly store = inject(ChatStore);

  @ViewChild('scrollAnchor') scrollAnchor?: ElementRef<HTMLElement>;

  readonly messages = this.store.messages;
  readonly busy = this.store.busy;
  readonly draft = this.store.draft;

  readonly platforms = [
    { value: 'gns3', label: 'GNS3' },
    { value: 'cisco-restconf', label: 'Cisco RESTCONF' },
  ];

  trackById = (_: number, m: ChatMessage) => m.id;

  constructor() {
    effect(() => {
      this.messages();
      setTimeout(() => this.scrollToBottom(), 0);
    });
  }

  canSend(): boolean {
    return !this.busy() && this.draft().text.trim().length > 0;
  }

  send(): void {
    this.store.send();
  }

  clear(): void {
    this.store.clear();
  }

  updateText(v: string): void {
    this.store.updateDraft({ text: v });
  }

  updatePlatform(v: string): void {
    this.store.updateDraft({ platform: v });
  }

  updateProjectId(v: string): void {
    this.store.updateDraft({ projectId: v });
  }

  onKeydown(event: KeyboardEvent): void {
    if (event.key === 'Enter' && !event.shiftKey) {
      event.preventDefault();
      this.send();
    }
  }

  private scrollToBottom(): void {
    this.scrollAnchor?.nativeElement?.scrollIntoView({
      behavior: 'smooth',
      block: 'end',
    });
  }
}