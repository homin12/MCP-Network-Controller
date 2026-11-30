import { Routes } from '@angular/router';

export const routes: Routes = [
  { path: '', pathMatch: 'full', redirectTo: 'chat' },
  {
    path: 'chat',
    loadComponent: () =>
      import('./features/chat/chat.component').then((m) => m.ChatComponent),
  },
  {
    path: 'history',
    loadComponent: () =>
      import('./features/history/history-list.component').then(
        (m) => m.HistoryListComponent,
      ),
  },
  {
    path: 'history/:id',
    loadComponent: () =>
      import('./features/history/history-detail.component').then(
        (m) => m.HistoryDetailComponent,
      ),
  },
  {
    path: 'hitl',
    loadComponent: () =>
      import('./features/hitl/hitl-page.component').then(
        (m) => m.HitlPageComponent,
      ),
  },
];