import { Injectable, inject } from '@angular/core';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Observable, throwError } from 'rxjs';
import { catchError } from 'rxjs/operators';
import { IntentRequest, IntentResult } from './models';
import { formatApiError } from './api-error';

const API_BASE = '/api';

@Injectable({ providedIn: 'root' })
export class McpClientApiService {
  private readonly http = inject(HttpClient);

  processIntent(req: IntentRequest): Observable<IntentResult> {
    return this.http
      .post<IntentResult>(`${API_BASE}/intent`, req)
      .pipe(catchError(this.handleError));
  }

  health(): Observable<unknown> {
    return this.http
      .get(`${API_BASE}/health`)
      .pipe(catchError(this.handleError));
  }

  listTools(): Observable<unknown> {
    return this.http
      .get(`${API_BASE}/tools`)
      .pipe(catchError(this.handleError));
  }

  private handleError = (err: HttpErrorResponse) =>
   throwError(() => new Error(formatApiError(err)));
}