import { HttpErrorResponse, HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { Router } from '@angular/router';
import { TranslocoService } from '@jsverse/transloco';
import { UiToastService } from 'ui';
import { catchError, throwError } from 'rxjs';
import { AuthService } from '../auth/auth.service';

/** Запуск AI-задачі: 404 тут означає «тип вимкнено» (тогл), а не «не знайдено». */
const AI_START_URL = /\/ai\/(resume-parse|shortlist|interview-questions)(\/|\?|$)/;

/** Показує toast із `title` ProblemDetails; 401 → вхід. `/bff/user` керує guard, toast не потрібен. */
export const errorInterceptor: HttpInterceptorFn = (req, next) => {
  const toast = inject(UiToastService);
  const i18n = inject(TranslocoService);
  const auth = inject(AuthService);
  const router = inject(Router);

  return next(req).pipe(
    catchError((err: unknown) => {
      if (err instanceof HttpErrorResponse && !req.url.startsWith('/bff/user')) {
        if (err.status === 401) {
          auth.redirectToLogin(router.url || '/');
        } else {
          const title = (err.error as { title?: string } | null)?.title;
          const aiOff = err.status === 404 && AI_START_URL.test(req.url);
          const fallback = aiOff ? 'ai.unavailable' : err.status === 0 ? 'errors.network' : err.status === 403 ? 'errors.forbidden'
            : err.status === 404 ? 'errors.notFound' : 'errors.generic';
          toast.error(aiOff ? i18n.translate(fallback) : title || i18n.translate(fallback), (err.error as { detail?: string } | null)?.detail);
        }
      }
      return throwError(() => err);
    }),
  );
};
