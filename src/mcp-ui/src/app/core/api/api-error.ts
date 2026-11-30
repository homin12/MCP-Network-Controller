import { HttpErrorResponse } from '@angular/common/http';

/**
 * Единый форматтер ошибок FastAPI.
 */
export function formatApiError(err: HttpErrorResponse): string {
  const body = err.error;

  if (body?.detail) {
    if (typeof body.detail === 'string') return body.detail;
    if (Array.isArray(body.detail)) {
      return body.detail
        .map((d: any) => `${(d.loc ?? []).join('.')}: ${d.msg}`)
        .join('; ');
    }
  }
  if (typeof body === 'string' && body.length) return body;
  if (err.status === 0) return 'Сервис недоступен (network error)';

  return `${err.status} ${err.statusText || ''}`.trim();
}