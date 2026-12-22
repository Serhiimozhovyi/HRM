import { HttpContext, HttpErrorResponse } from '@angular/common/http';
import { Injectable, inject, signal } from '@angular/core';
import { TranslocoService } from '@jsverse/transloco';
import { DepartmentDto, DevelopmentService, OrgService } from 'api';
import { Observable, catchError, map, of } from 'rxjs';
import { UiToastService } from 'ui';
import { AuthService } from '../../../core/auth/auth.service';
import { SILENT_ERRORS } from '../../../core/http/error.interceptor';
import { PERMISSIONS } from '../../../core/permissions';
import { kyivDay } from '../kyiv-time';

/** Запит без загального повідомлення про помилку: її показує сам екран. */
export const quiet = () => new HttpContext().set(SILENT_ERRORS, true);
export const today = () => kyivDay(new Date().toISOString());

interface Problem { code?: string; title?: string; detail?: string; [extra: string]: unknown }
export const problemOf = (e: unknown): Problem => (e instanceof HttpErrorResponse ? ((e.error as Problem | null) ?? {}) : {});

/** Чому дані не відкрилися: розділ вимкнено, запису немає (або немає доступу — сервер їх не розрізняє), збій. */
export type LoadProblem = 'off' | 'missing' | 'failed';
export function loadProblem(e: unknown): LoadProblem {
  if (!(e instanceof HttpErrorResponse) || e.status !== 404) return 'failed';
  const code = problemOf(e).code;
  return code && code !== 'feature_disabled' ? 'missing' : 'off';
}

export interface PickOption { id: string; label: string; hint?: string | null }

/** Помилки змін: чужа паралельна зміна пояснюється словами, решта — заголовком сервера. */
@Injectable({ providedIn: 'root' })
export class DevErrors {
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  isConflict(e: unknown): boolean { return e instanceof HttpErrorResponse && e.status === 409 && problemOf(e).code === 'concurrency'; }
  text(e: unknown): string {
    if (this.isConflict(e)) return this.i18n.translate('devTeam.conflict');
    if (e instanceof HttpErrorResponse && e.status === 0) return this.i18n.translate('errors.network');
    return problemOf(e).title ?? this.i18n.translate('errors.generic');
  }
  show(e: unknown): void { this.toast.error(this.text(e)); }
}

/** Підказки для полів вибору й перелік підрозділів. Прізвища шукаються в запиті до сервера, в адресу сторінки не потрапляють. */
@Injectable({ providedIn: 'root' })
export class DevLookups {
  private readonly api = inject(DevelopmentService);
  private readonly org = inject(OrgService);
  private readonly auth = inject(AuthService);
  readonly departments = signal<DepartmentDto[]>([]);

  loadDepartments(): void {
    if (this.departments().length > 0 || !this.auth.hasPermission(PERMISSIONS.orgRead)) return;
    this.org.listDepartments({}, quiet()).pipe(catchError(() => of([] as DepartmentDto[]))).subscribe((d) => this.departments.set(d));
  }

  readonly people = (q: string): Observable<PickOption[]> =>
    this.api.listLearningTeam({ q }, quiet()).pipe(map((p) => p.items.map((x) => ({ id: x.personId, label: x.fullName, hint: x.positionName }))));
  readonly courses = (q: string): Observable<PickOption[]> =>
    this.api.listLearningCourses({ status: 'active', q: q || undefined, limit: 20 }, quiet()).pipe(map((p) => p.items.map((x) => ({ id: x.id, label: x.title, hint: x.provider }))));
  readonly programs = (q: string): Observable<PickOption[]> =>
    this.api.listLearningPrograms({ status: 'active', q: q || undefined }, quiet()).pipe(map((p) => p.items.map((x) => ({ id: x.id, label: x.title }))));
}

/** Плитки з числами й прості таблиці сторінок розвитку. */
export const DEV_STYLES = `
  .tiles { display: grid; grid-template-columns: repeat(auto-fit, minmax(120px, 1fr)); gap: 12px; margin-bottom: 16px; }
  .tile { background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 12px 14px; display: flex; flex-direction: column; gap: 2px; }
  .tile small { color: var(--ui-mute); font-size: 12px; }
  .tile b { font-size: 22px; font-weight: 700; }
  .bad { color: var(--ui-bad); }
  .check { display: flex; gap: 8px; align-items: center; font-size: 13px; }
  .form { display: flex; flex-direction: column; gap: 14px; }
  .hint { color: var(--ui-mute); font-size: 13px; margin: 0; }
  .error { color: var(--ui-bad); font-size: 13px; margin: 0; }
  .row { display: flex; gap: 8px; align-items: center; flex-wrap: wrap; }
  .list { list-style: none; margin: 0; padding: 0; font-size: 13px; }
  .list li { display: flex; gap: 12px; align-items: center; padding: 8px 0; border-top: 1px solid var(--ui-line); }
  .list li:first-child { border-top: 0; }
  .grow { flex: 1; min-width: 0; overflow-wrap: anywhere; display: flex; flex-direction: column; gap: 2px; }
  h3 { font-size: 14px; font-weight: 600; margin: 0; }
  .facts { display: grid; grid-template-columns: 170px 1fr; gap: 6px 12px; margin: 0; font-size: 13px; }
  .facts dt { color: var(--ui-mute); }
  .facts dd { margin: 0; overflow-wrap: anywhere; }
`;
