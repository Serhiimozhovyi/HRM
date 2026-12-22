import { HttpContext, HttpErrorResponse, HttpResponse } from '@angular/common/http';
import { Injectable, inject, signal } from '@angular/core';
import { DepartmentDto, DevelopmentService, LearningCourseDto, OrgService } from 'api';
import { Observable, catchError, map, of } from 'rxjs';
import { AuthService } from '../../../core/auth/auth.service';
import { SILENT_ERRORS } from '../../../core/http/error.interceptor';
import { ListState } from '../../../core/list-state';
import { PERMISSIONS } from '../../../core/permissions';

export const quiet = (): HttpContext => new HttpContext().set(SILENT_ERRORS, true);

/** Код помилки з ProblemDetails (або власного тіла 409). */
export function errorCode(e: unknown): string {
  return e instanceof HttpErrorResponse ? String((e.error as { code?: string } | null)?.code ?? '') : '';
}

/** Запис змінили в іншому вікні: дані на екрані застаріли. */
export const isStale = (e: unknown): boolean => e instanceof HttpErrorResponse && e.status === 409 && errorCode(e) === 'concurrency';

/** Заголовок помилки від сервера для показу поруч із дією; `null` — показати загальний текст. */
export function errorTitle(e: unknown): string | null {
  const body = e instanceof HttpErrorResponse ? (e.error as { title?: string; message?: string } | null) : null;
  return body?.title ?? body?.message ?? null;
}

/** Число з поля вводу: порожнє чи нечислове — `null`. */
export function numOrNull(v: unknown): number | null {
  if (v === null || v === undefined || String(v).trim() === '') return null;
  const n = Number(v);
  return Number.isFinite(n) ? n : null;
}

/** Ціле в межах або порожньо. */
export const daysOk = (n: number | null, max = 730): boolean => n === null || (Number.isInteger(n) && n >= 1 && n <= max);

/** Сьогодні за Києвом, `YYYY-MM-DD`. */
export function kyivToday(): string {
  return new Intl.DateTimeFormat('en-CA', { timeZone: 'Europe/Kyiv', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date());
}

/** Зберігає відповідь-файл; ім'я — із заголовка, якщо воно є. */
export function saveFile(r: HttpResponse<unknown>, fallback: string): void {
  const star = /filename\*=(?:UTF-8'')?([^;]+)/i.exec(r.headers?.get('Content-Disposition') ?? '');
  const url = URL.createObjectURL(r.body as Blob);
  const a = document.createElement('a');
  a.href = url;
  a.download = star ? decodeURIComponent(star[1].trim().replace(/^"|"$/g, '')) : fallback;
  a.click();
  URL.revokeObjectURL(url);
}

export type ListProblem = 'off' | 'forbidden' | 'error';

/**
 * Список із «Показати ще»: стани, захист від запізнілих відповідей і відновлення довжини з адреси. Після зміни рядка список перечитується з початку.
 */
export class PagedList<T> {
  readonly rows = signal<T[]>([]);
  readonly cursor = signal<string | null>(null);
  readonly loading = signal(false);
  readonly loaded = signal(false);
  readonly problem = signal<ListProblem | null>(null);
  private request = 0;

  constructor(private readonly fetch: (cursor?: string) => Observable<{ items: T[]; nextCursor: string | null }>, private readonly state?: ListState) {}

  load(more = false): void {
    const id = ++this.request;
    this.loading.set(true);
    this.fetch(more ? (this.cursor() ?? undefined) : undefined).subscribe({
      next: (p) => {
        if (id !== this.request) return;
        this.rows.update((r) => (more ? [...r, ...p.items] : p.items));
        this.cursor.set(p.nextCursor ?? null);
        this.loading.set(false);
        this.loaded.set(true);
        this.problem.set(null);
        if (this.state?.pageLoaded(!more, !!p.nextCursor)) this.load(true);
      },
      error: (e: unknown) => {
        if (id !== this.request) return;
        this.loading.set(false);
        const status = e instanceof HttpErrorResponse ? e.status : 0;
        this.problem.set(status === 404 && errorCode(e) === 'feature_disabled' ? 'off' : status === 403 ? 'forbidden' : 'error');
      },
    });
  }

  /** Відповіді попередніх запитів більше не застосовуються (список іншого запису). */
  reset(): void { this.request++; this.rows.set([]); this.cursor.set(null); this.loaded.set(false); this.loading.set(false); this.problem.set(null); }
}

export interface PickOption { id: string; label: string; hint?: string | null }

export interface AdminDepartment { id: string; name: string; depth: number }

const byPath = (list: DepartmentDto[]): AdminDepartment[] =>
  [...list].sort((a, b) => (a.path < b.path ? -1 : a.path > b.path ? 1 : 0)).map((d) => ({ id: d.id, name: d.name, depth: Math.max(0, d.path.split('/').filter(Boolean).length - 1) }));

/** Довідники для форм керування навчанням: курси, програми, люди, підрозділи. Свого пошуку людей у призначень немає, тож беремо пошук заходів. */
@Injectable({ providedIn: 'root' })
export class AdminDirectory {
  private readonly api = inject(DevelopmentService);
  private readonly org = inject(OrgService);
  private readonly auth = inject(AuthService);

  readonly courses = (q: string): Observable<PickOption[]> =>
    this.api.listLearningCourses({ q: q || undefined, status: 'active', limit: 20 }, quiet()).pipe(map((p) => p.items.map(courseOption)));

  readonly programs = (q: string): Observable<PickOption[]> =>
    this.api.listLearningPrograms({ q: q || undefined, status: 'active' }, quiet()).pipe(map((p) => p.items.slice(0, 20).map((x) => ({ id: x.id, label: x.title }))));

  readonly people = (q: string): Observable<PickOption[]> =>
    this.api.searchTrainingEventPeople({ q }, quiet()).pipe(
      map((l) => l.map((h) => ({ id: h.personId, label: h.fullName, hint: [h.positionName, h.departmentName].filter(Boolean).join(', ') }))));

  /** Підрозділи своєї області; якщо заходи вимкнено чи недоступні, уся оргструктура (чужий підрозділ відхилить сервер). */
  departments(): Observable<AdminDepartment[]> {
    const has = (p: string) => this.auth.hasPermission(p);
    const org = () => (has(PERMISSIONS.orgRead) ? this.org.listDepartments({}, quiet()).pipe(map(byPath), catchError(() => of([]))) : of([]));
    if (!has(PERMISSIONS.learningEventsManage) && !has(PERMISSIONS.learningEventsFact)) return org();
    return this.api.listTrainingEventDepartments({}, quiet()).pipe(
      map((l) => l.map((d) => ({ id: d.id, name: d.name, depth: Number(d.depth) }))), catchError(org));
  }
}

export const courseOption = (c: LearningCourseDto): PickOption => ({ id: c.id, label: c.title, hint: c.provider });

/** Спільні стилі форм і панелей (компоненти маленькі, щоб не дублювати їх у кожному). */
export const ADMIN_STYLES = `
  .form { display: flex; flex-direction: column; gap: 14px; }
  .two { display: grid; grid-template-columns: 1fr 1fr; gap: 12px; }
  .row { display: flex; gap: 8px; align-items: center; flex-wrap: wrap; }
  .note { font-size: 13px; color: var(--ui-mute); margin: 0; }
  .warn { border: 1px solid var(--ui-warn); border-radius: var(--ui-r-2); padding: 10px 12px; font-size: 13px; margin: 0; }
  .err { color: var(--ui-bad); font-size: 13px; margin: 0; }
  .push { margin-left: auto; }
  fieldset { border: 0; padding: 0; margin: 0; display: flex; flex-direction: column; gap: 6px; }
  legend { font-size: 12px; font-weight: 500; color: var(--ui-ink-2); padding: 0 0 5px; }
  .check { display: flex; gap: 8px; align-items: center; font-size: 13px; }
  h3 { font-size: 14px; font-weight: 600; margin: 0; }
  dl { display: grid; grid-template-columns: 180px 1fr; gap: 6px 12px; margin: 0; font-size: 13px; }
  dt { color: var(--ui-mute); } dd { margin: 0; overflow-wrap: anywhere; }
`;
