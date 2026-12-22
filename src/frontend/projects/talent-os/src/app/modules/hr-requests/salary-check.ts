import { ChangeDetectionStrategy, Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { HrRequestCardDto, HrRequestSalaryCheckDto, HrRequestsService } from 'api';
import { UiButton, UiStatusBadge } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { PERMISSIONS } from '../../core/permissions';
import { quiet } from './hr-requests-common';

/**
 * Новий оклад проти діапазону посади й бюджету ФОП (БВ-3): попередження для HR і C&B, рішення не блокує. Чисел немає.
 * 403 і 404 (ініціатор, вимкнений тогл) блок просто ховають.
 */
@Component({
  selector: 'app-salary-check',
  imports: [TranslocoPipe, UiButton, UiStatusBadge],
  template: `
    @if (result(); as r) {
      <section aria-labelledby="salary-check-title" data-test="salary-check">
        <h2 id="salary-check-title">{{ 'hrRequests.salaryCheck.title' | transloco }}</h2>
        <div class="row">
          <ui-status-badge [tone]="tones[r.range] ?? 'neutral'" data-test="salary-check-range">{{ 'hrRequests.salaryCheck.range.' + r.range | transloco }}</ui-status-badge>
          <ui-status-badge [tone]="tones[r.budget] ?? 'neutral'" data-test="salary-check-budget">{{ 'hrRequests.salaryCheck.budget.' + r.budget | transloco }}</ui-status-badge>
        </div>
        @if (month(); as m) { <p class="mute">{{ 'hrRequests.salaryCheck.month' | transloco: { month: m } }}</p> }
        @if (r.budgetTestData) { <p data-test="salary-check-test-data">{{ 'hrRequests.salaryCheck.testData' | transloco }}</p> }
        <p class="mute">{{ 'hrRequests.salaryCheck.hint' | transloco }}</p>
      </section>
    } @else if (failed()) {
      <section data-test="salary-check-error">
        <div class="row">
          <span role="alert">{{ 'hrRequests.salaryCheck.error' | transloco }}</span>
          <button uiButton type="button" (click)="load()">{{ 'hrRequests.salaryCheck.retry' | transloco }}</button>
        </div>
      </section>
    }
  `,
  styles: `
    section { border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 14px 16px; margin-bottom: 16px; display: flex; flex-direction: column; gap: 10px; font-size: 13px; }
    .row { display: flex; gap: 8px; align-items: center; flex-wrap: wrap; }
    h2 { font-size: 14px; font-weight: 600; margin: 0; }
    p { margin: 0; }
    .mute { color: var(--ui-mute); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class SalaryCheck {
  readonly card = input.required<HrRequestCardDto>();

  private readonly api = inject(HrRequestsService);
  private readonly auth = inject(AuthService);

  protected readonly tones: Record<string, 'ok' | 'warn' | 'neutral'> = { within: 'ok', below: 'warn', above: 'warn', over: 'warn' };
  protected readonly result = signal<HrRequestSalaryCheckDto | null>(null);
  protected readonly failed = signal(false);
  protected readonly month = computed(() => {
    const m = this.result()?.budgetMonth;
    return m ? `${m.slice(5, 7)}.${m.slice(0, 4)}` : null;
  });

  /** Ідентифікатор запиту, який варто перевірити; null — не той вид, рішення вже є або немає права на оклад. */
  private readonly target = computed(() => {
    const c = this.card();
    return c.typeCode === 'salary_change' && (c.status === 'submitted' || c.status === 'in_approval') && this.auth.hasPermission(PERMISSIONS.hrEventPay) ? c.id : null;
  });

  constructor() {
    effect(() => { this.target(); untracked(() => this.load()); });
  }

  protected load(): void {
    const id = this.target();
    this.result.set(null);
    this.failed.set(false);
    if (!id) return;
    this.api.getHrRequestSalaryCheck({ id }, quiet()).subscribe({
      next: (r) => { if (this.target() === id) this.result.set(r); },
      error: (e: { status?: number }) => { if (this.target() === id) this.failed.set(e.status !== 403 && e.status !== 404); },
    });
  }
}
