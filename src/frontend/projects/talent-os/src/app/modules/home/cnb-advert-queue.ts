import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { TranslocoPipe } from '@jsverse/transloco';
import { AdvertSalaryQueueItemDto, RecruitingService } from 'api';
import { UiButton, UiEmptyState, UiToastService } from 'ui';
import { TranslocoService } from '@jsverse/transloco';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { quiet } from '../manager/manager-common';

interface Draft { min: number | null; max: number | null; note: string; error: string | null; busy: boolean }

/**
 * Черга C&B «Заявки без вилки в моїй області» (Q-282, рішення Сергія 2026-12-14): лише посада, підрозділ і дата
 * та вбудований редактор вилки (існуючий PUT). Без кандидатів, опису, автора, окладу й посилання на картку заявки.
 */
@Component({
  selector: 'app-cnb-advert-queue',
  imports: [FormsModule, TranslocoPipe, UiButton, UiEmptyState, KyivDatePipe],
  template: `
    @if (!off()) {
    <section class="queue" data-test="cnb-advert-queue">
      <h2>{{ 'home.advertQueue.title' | transloco }}</h2>
      <p class="ui-mute">{{ 'home.advertQueue.hint' | transloco }}</p>
      @if (error()) {
        <p role="alert" data-test="advert-queue-error">{{ 'home.advertQueue.error' | transloco }}</p>
      } @else if (rows() === null) {
        <p class="ui-mute">{{ 'home.advertQueue.loading' | transloco }}</p>
      } @else if (!rows()!.length) {
        <ui-empty-state icon="check" [title]="'home.advertQueue.empty' | transloco" data-test="advert-queue-empty" />
      } @else {
        <ul>
          @for (r of rows(); track r.id) {
            @let d = drafts[r.id];
            <li data-test="advert-queue-row">
              <div class="head">
                <strong>{{ r.positionName }}</strong>
                <span class="ui-mute">{{ r.departmentName }} · {{ r.date | kyivDate }}</span>
              </div>
              <form class="edit" (ngSubmit)="save(r)">
                <label>{{ 'requisitions.advert.min' | transloco }}
                  <input type="number" min="0" step="100" [name]="'min-' + r.id" [(ngModel)]="d.min" data-test="queue-min" /></label>
                <label>{{ 'requisitions.advert.max' | transloco }}
                  <input type="number" min="0" step="100" [name]="'max-' + r.id" [(ngModel)]="d.max" data-test="queue-max" /></label>
                <label>{{ 'requisitions.advert.note' | transloco }}
                  <input type="text" maxlength="200" [name]="'note-' + r.id" [(ngModel)]="d.note" data-test="queue-note"
                         [placeholder]="'requisitions.advert.notePlaceholder' | transloco" /></label>
                <button uiButton variant="primary" type="submit" [disabled]="d.busy" data-test="queue-save">{{ 'requisitions.advert.save' | transloco }}</button>
              </form>
              @if (d.error; as e) { <p class="error" role="alert" data-test="queue-error">{{ e | transloco }}</p> }
            </li>
          }
        </ul>
      }
    </section>
    }
  `,
  styles: `
    .queue { margin-bottom: 12px; max-width: 900px; border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 16px 20px; }
    h2 { font-size: 16px; font-weight: 600; margin: 0 0 4px; }
    p { margin: 0 0 8px; font-size: 13px; }
    ul { list-style: none; margin: 0; padding: 0; }
    li { padding: 10px 0; border-top: 1px solid var(--ui-line); }
    .head { display: flex; gap: 12px; align-items: baseline; margin-bottom: 6px; }
    .edit { display: flex; gap: 8px; align-items: flex-end; flex-wrap: wrap; }
    label { display: flex; flex-direction: column; font-size: 12px; color: var(--ui-ink-2); gap: 2px; }
    input { width: 140px; }
    input[type=text] { width: 220px; }
    .error { color: var(--ui-danger); margin-top: 4px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CnbAdvertQueue implements OnInit {
  private readonly api = inject(RecruitingService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly rows = signal<AdvertSalaryQueueItemDto[] | null>(null);
  protected readonly error = signal(false);
  /** Модуль рекрутингу (тогл заявок) вимкнено: сервер відповідає 404 — віджет не показуємо. */
  protected readonly off = signal(false);
  protected drafts: Record<string, Draft> = {};

  ngOnInit(): void { this.load(); }

  private load(): void {
    this.api.getAdvertSalaryQueue(undefined, quiet()).subscribe({
      next: (rows) => {
        for (const r of rows) this.drafts[r.id] ??= { min: null, max: null, note: '', error: null, busy: false };
        this.rows.set(rows);
      },
      error: (e: unknown) => (e instanceof HttpErrorResponse && e.status === 404 ? this.off.set(true) : this.error.set(true)),
    });
  }

  private patch(id: string, p: Partial<Draft>): void {
    this.drafts = { ...this.drafts, [id]: { ...this.drafts[id], ...p } };
    this.rows.update((r) => (r ? [...r] : r));
  }

  protected save(r: AdvertSalaryQueueItemDto): void {
    const d = this.drafts[r.id];
    const lo = d.min === null || (d.min as unknown) === '' ? null : Number(d.min);
    const hi = d.max === null || (d.max as unknown) === '' ? null : Number(d.max);
    if (lo === null && hi === null) return this.patch(r.id, { error: 'home.advertQueue.required' });
    if ((lo !== null && lo < 0) || (hi !== null && hi < 0)) return this.patch(r.id, { error: 'requisitions.advert.negative' });
    if (lo !== null && hi !== null && lo > hi) return this.patch(r.id, { error: 'requisitions.advert.minGreaterThanMax' });
    this.patch(r.id, { error: null, busy: true });
    this.api.setRequisitionAdvertSalary({ id: r.id, body: { min: lo, max: hi, note: d.note.trim() || null } }).subscribe({
      next: () => {
        this.toast.success(this.i18n.translate('requisitions.advert.saved'));
        this.rows.update((rows) => rows?.filter((x) => x.id !== r.id) ?? rows);
      },
      // Тост із заголовком ProblemDetails показує інтерсептор; у рядку — пояснення для 409 (заявку відхилено) і 403 (немає права).
      error: (e: unknown) => {
        const status = e instanceof HttpErrorResponse ? e.status : 0;
        const error = status === 409 ? 'home.advertQueue.conflict' : status === 403 ? 'home.advertQueue.forbidden' : null;
        this.patch(r.id, { busy: false, error });
      },
    });
  }
}
