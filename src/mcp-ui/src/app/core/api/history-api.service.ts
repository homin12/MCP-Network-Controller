import { Injectable, inject } from '@angular/core';
import { HttpClient, HttpErrorResponse, HttpParams } from '@angular/common/http';
import { Observable, throwError } from 'rxjs';
import { catchError } from 'rxjs/operators';

import {
  HistoryQuery,
  SessionDetailResponse,
  SessionListResponse,
} from './models';
import { formatApiError } from './api-error';

const API_BASE = '/api';

@Injectable({ providedIn: 'root' })
export class HistoryApiService {
  private readonly http = inject(HttpClient);

  listSessions(query: HistoryQuery = {}): Observable<SessionListResponse> {
    let params = new HttpParams();

    if (query.platform) params = params.set('platform', query.platform);
    if (query.status) params = params.set('status', query.status);
    if (query.limit != null) params = params.set('limit', String(query.limit));
    if (query.offset != null) params = params.set('offset', String(query.offset));

    return this.http
      .get<SessionListResponse>(`${API_BASE}/history/sessions`, { params })
      .pipe(catchError(this.handleError));
  }

  getSession(sessionId: string): Observable<SessionDetailResponse> {
    return this.http
      .get<SessionDetailResponse>(
        `${API_BASE}/history/sessions/${encodeURIComponent(sessionId)}`,
      )
      .pipe(catchError(this.handleError));
  }

  private handleError = (err: HttpErrorResponse) =>
    throwError(() => new Error(formatApiError(err)));
}