import { HttpContext, HttpErrorResponse } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { AssessmentProgressDto, DevelopmentService } from 'api';
import { firstValueFrom } from 'rxjs';
import { SILENT_ERRORS } from '../../core/http/error.interceptor';

/** Без тосту: екран сам показує стан. */
export const quiet = (): HttpContext => new HttpContext().set(SILENT_ERRORS, true);

export const ROLES = ['self', 'manager', 'peer', 'report'] as const;

export const statusOf = (e: unknown): number => (e instanceof HttpErrorResponse ? e.status : 0);

/** Дата `YYYY-MM-DD` за Києвом через `days` днів. */
export function kyivPlus(days: number): string {
  return new Intl.DateTimeFormat('en-CA', { timeZone: 'Europe/Kyiv', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date(Date.now() + days * 86_400_000));
}

const scoreFmt = new Intl.NumberFormat('uk-UA', { maximumFractionDigits: 2 });

/** Оцінка з комою або «—», коли відповідей замало чи немає. */
export const score = (v: number | string | null | undefined): string => (v === null || v === undefined ? '—' : scoreFmt.format(Number(v)));

export const progress = (p: AssessmentProgressDto): string => `${p.submitted} / ${p.total}`;

export const SESSION_TONE = { draft: 'neutral', active: 'accent', closed: 'ok', cancelled: 'neutral' } as const;

export const ASSESSMENT_STYLES = `
  .bar { display: flex; gap: 12px; align-items: flex-end; flex-wrap: wrap; margin-bottom: 12px; }
  .form { display: flex; flex-direction: column; gap: 12px; }
  .actions { display: flex; gap: 8px; flex-wrap: wrap; align-items: center; }
  .mute { color: var(--ui-mute); font-size: 13px; margin: 0; }
  .notice { border: 1px solid var(--ui-line); background: var(--ui-bg-2); border-radius: var(--ui-r); padding: 8px 12px; font-size: 13px; margin: 0; }
  .notice.warn { background: var(--ui-warn-2); color: var(--ui-warn); }
  h3 { font-size: 14px; font-weight: 600; margin: 8px 0 0; }
  table.t { width: 100%; border-collapse: collapse; font-size: 13px; }
  table.t th { text-align: left; font-weight: 500; color: var(--ui-mute); font-size: 12px; padding: 6px 8px; border-bottom: 1px solid var(--ui-line); }
  table.t td { padding: 7px 8px; border-bottom: 1px solid var(--ui-line); vertical-align: middle; }
  table.t small { display: block; color: var(--ui-mute); font-size: 12px; }
  .checks { border: 0; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 6px; font-size: 13px; }
  .checks legend { font-size: 12px; font-weight: 500; color: var(--ui-ink-2); margin-bottom: 6px; padding: 0; }
  .checks label { display: flex; gap: 8px; align-items: flex-start; }
  .list { max-height: 320px; overflow: auto; border: 1px solid var(--ui-line); border-radius: var(--ui-r); padding: 8px 12px; }
  .linkbtn { border: 0; background: none; color: var(--ui-ink); cursor: pointer; font: 500 13px var(--ui-sans); padding: 0; text-align: left; }
  .linkbtn:hover { color: var(--ui-acc); text-decoration: underline; }
`;

/**
 * Чи ввімкнено оцінку 360 (тогл `development.assessment`) і чи є в користувача свої анкети або результати: один тихий запит `/me/assessments`.
 * 404 — вимкнено; інша помилка стану не змінює. Бекенд лишається авторитетом.
 */
@Injectable({ providedIn: 'root' })
export class AssessmentFeatures {
  private readonly api = inject(DevelopmentService);
  private readonly state = signal<{ on: boolean; own: boolean } | null>(null);
  readonly moduleOn = computed(() => this.state()?.on === true);
  readonly hasOwn = computed(() => this.state()?.own === true);
  private pending: Promise<void> | null = null;

  load(): Promise<void> {
    this.pending ??= this.probe();
    return this.pending;
  }

  private async probe(): Promise<void> {
    try {
      const mine = await firstValueFrom(this.api.getMyAssessments({}, quiet()));
      this.state.set({ on: true, own: mine.tasks.length > 0 || mine.results.length > 0 });
    } catch (e) {
      if (statusOf(e) === 404) this.state.set({ on: false, own: false });
    }
  }
}
