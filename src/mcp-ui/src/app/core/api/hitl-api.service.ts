import { Injectable, inject } from '@angular/core';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Observable, throwError } from 'rxjs';
import { catchError, map } from 'rxjs/operators';

import {
  ApproveRequest,
  RejectRequest,
  PendingApproval,
  HitlStatusResponse,
} from './models';
import { formatApiError } from './api-error';

const API_BASE = '/api';

@Injectable({ providedIn: 'root' })
export class HitlApiService {
  private readonly http = inject(HttpClient);

listPending(): Observable<PendingApproval[]> {
  return this.http.get<unknown>(`${API_BASE}/hitl/pending`).pipe(
    map((raw) => {
      const items = this.extractItems(raw);
      return items
        .map((it) => this.normalize(it))
        .filter((it): it is PendingApproval => it !== null);
    }),
    catchError(this.handleError),
  );
}

private extractItems(raw: unknown): unknown[] {
  if (Array.isArray(raw)) return raw;
  const obj = raw as Record<string, unknown> | null;
  if (Array.isArray(obj?.['pending'])) return obj!['pending'] as unknown[];
  if (Array.isArray(obj?.['items'])) return obj!['items'] as unknown[];
  return [];
}

private normalize(raw: unknown): PendingApproval | null {
  if (!raw || typeof raw !== 'object') {
    console.warn('[HITL] Malformed pending item:', raw);
    return null;
  }
  const obj = raw as Record<string, unknown>;
  const id = (obj['id'] ?? obj['request_id']) as string | undefined;
  if (!id || typeof id !== 'string') {
    console.warn('[HITL] Pending item without id/request_id:', obj);
    return null;
  }
  return { ...(obj as unknown as PendingApproval), id };
}

  approve(req: ApproveRequest): Observable<unknown> {
    return this.http
      .post(`${API_BASE}/hitl/approve`, req)
      .pipe(catchError(this.handleError));
  }

  reject(req: RejectRequest): Observable<unknown> {
    return this.http
      .post(`${API_BASE}/hitl/reject`, req)
      .pipe(catchError(this.handleError));
  }

  getStatus(requestId: string): Observable<HitlStatusResponse> {
  return this.http
    .get<HitlStatusResponse>(
      `${API_BASE}/hitl/status/${encodeURIComponent(requestId)}`,
    )
    .pipe(catchError(this.handleError));
}

  private handleError = (err: HttpErrorResponse) =>
    throwError(() => new Error(formatApiError(err)));
}