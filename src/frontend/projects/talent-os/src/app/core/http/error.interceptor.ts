import { HttpContextToken, HttpErrorResponse, HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { Router } from '@angular/router';
import { TranslocoService } from '@jsverse/transloco';
import { UiToastService } from 'ui';
import { catchError, throwError } from 'rxjs';
import { AuthService } from '../auth/auth.service';

/** Службові запити (перевірка доступності функції): помилку обробляє викликач, toast не потрібен. 401 усе одно веде на вхід. */
export const SILENT_ERRORS = new HttpContextToken<boolean>(() => false);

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
        } else if (!req.context.get(SILENT_ERRORS)) {
          const title = (err.error as { title?: string } | null)?.title;
          const aiOff = err.status === 404 && AI_START_URL.test(req.url);
          const psychCode = err.status === 503 ? (err.error as { code?: string } | null)?.code : undefined;
          if (psychCode === 'psych_unavailable' || psychCode === 'psych_isolation_broken') {
            toast.error(i18n.translate('psych.unavailable.title'), i18n.translate(`psych.unavailable.${psychCode}`));
            return throwError(() => err);
          }
          const fallback = aiOff ? 'ai.unavailable' : err.status === 0 ? 'errors.network' : err.status === 403 ? 'errors.forbidden'
            : err.status === 404 ? 'errors.notFound' : 'errors.generic';
          toast.error(aiOff ? i18n.translate(fallback) : title || i18n.translate(fallback), (err.error as { detail?: string } | null)?.detail);
        }
      }
      return throwError(() => err);
    }),
  );
};
