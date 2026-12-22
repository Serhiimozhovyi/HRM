import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, inject, output, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { MilitaryQuotaDto, ReportsService } from 'api';
import { UiButton, UiDrawer, UiEmptyState, UiToastService } from 'ui';
import { num, quiet } from '../hr-control/control-common';
import { problemCode } from '../payroll/payroll-common';

/** Квоти бронювання за підприємствами (`settings.setting.write`): порожнє поле — діє спільна квота. Лічильників обліку тут немає. */
@Component({
  selector: 'app-military-quotas',
  imports: [TranslocoPipe, UiDrawer, UiButton, UiEmptyState],
  template: `
    <ui-drawer [title]="'settingsValues.quotas.title' | transloco" (closed)="closed.emit()">
      @if (failure()) { <ui-empty-state [icon]="failure() === 'off' ? 'info' : 'alert'" [title]="'settingsValues.quotas.' + failure() | transloco" data-test="quotas-failure" /> }
      @else if (loading()) { <p class="mute" aria-live="polite">{{ 'app.loading' | transloco }}</p> }
      @else {
        <p class="mute">{{ 'settingsValues.quotas.text' | transloco: { common: common() } }}</p>
        @if (error()) { <p class="err" role="alert" data-test="quota-error">{{ error() }}</p> }
        <ul>
          @for (x of items(); track x.enterpriseId) {
            <li data-test="quota-row">
              <label [for]="'quota-' + x.enterpriseId">{{ x.enterpriseName }}</label>
              <form class="row" novalidate (submit)="$event.preventDefault(); save(x)">
                <input [id]="'quota-' + x.enterpriseId" type="number" min="1" max="100" step="1" [placeholder]="common()" [value]="text(x)" [disabled]="saving() !== ''"
                       (input)="edit(x, $any($event.target))" data-test="quota-input" /> %
                <button uiButton size="sm" type="submit" [disabled]="saving() !== '' || !changed(x)" data-test="quota-save">{{ 'settingsValues.quotas.save' | transloco }}</button>
                <span class="mute">{{ (x.percent === null ? 'settingsValues.quotas.common' : 'settingsValues.quotas.own') | transloco }}</span>
              </form>
            </li>
          } @empty { <li class="mute" data-test="quotas-empty">{{ 'settingsValues.quotas.empty' | transloco }}</li> }
        </ul>
      }
    </ui-drawer>
  `,
  styles: `p { margin: 0 0 8px; font-size: 13px; } .mute { color: var(--ui-mute); } .err { color: var(--ui-bad); } .row { display: flex; gap: 8px; align-items: center; flex-wrap: wrap; } input { width: 80px; }
    ul { list-style: none; margin: 8px 0; padding: 0; } li { border-top: 1px solid var(--ui-line); padding: 8px 0; font-size: 13px; } label { display: block; margin-bottom: 4px; font-weight: 600; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class MilitaryQuotas implements OnInit {
  readonly closed = output<void>();
  private readonly api = inject(ReportsService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly items = signal<MilitaryQuotaDto[]>([]);
  protected readonly common = signal(50);
  protected readonly loading = signal(true);
  protected readonly failure = signal<'' | 'off' | 'error'>('');
  protected readonly saving = signal('');
  protected readonly error = signal('');
  private readonly draft = signal<Record<string, string>>({});

  ngOnInit(): void {
    this.api.listMilitaryQuotas({}, quiet()).subscribe({
      next: (r) => { this.common.set(num(r.commonPercent)); this.items.set(r.items); this.loading.set(false); },
      error: (e: unknown) => { this.loading.set(false); this.failure.set(e instanceof HttpErrorResponse && problemCode(e) === 'feature_disabled' ? 'off' : 'error'); },
    });
  }

  protected text = (x: MilitaryQuotaDto): string => this.draft()[x.enterpriseId] ?? this.own(x);
  protected changed = (x: MilitaryQuotaDto): boolean => this.text(x) !== this.own(x);
  private own = (x: MilitaryQuotaDto): string => (x.percent === null ? '' : String(x.percent));

  /** Нечислове в `type=number` браузер віддає порожнім рядком: це помилка, а не «повернути спільну». */
  protected edit(x: MilitaryQuotaDto, input: HTMLInputElement): void {
    this.draft.update((d) => ({ ...d, [x.enterpriseId]: input.validity?.badInput ? '?' : input.value.trim() }));
  }

  protected save(x: MilitaryQuotaDto): void {
    if (this.saving() || !this.changed(x)) return;
    const text = this.text(x);
    const percent = text === '' ? null : Number(text);
    this.error.set('');
    if (percent !== null && (!Number.isInteger(percent) || percent < 1 || percent > 100)) { this.error.set(this.i18n.translate('settingsValues.quotas.invalid')); return; }
    this.saving.set(x.enterpriseId);
    this.api.setMilitaryQuota({ enterpriseId: x.enterpriseId, body: { percent } }, quiet()).subscribe({
      next: (saved) => {
        this.saving.set('');
        this.items.update((l) => l.map((i) => (i.enterpriseId === saved.enterpriseId ? saved : i)));
        this.draft.update((d) => Object.fromEntries(Object.entries(d).filter(([k]) => k !== x.enterpriseId)));
        this.toast.success(this.i18n.translate('settingsValues.quotas.saved'));
      },
      error: (e: unknown) => {
        this.saving.set('');
        this.error.set(problemCode(e) === 'feature_disabled' ? this.i18n.translate('settingsValues.quotas.off') : (e instanceof HttpErrorResponse && e.error?.title) || this.i18n.translate('errors.generic'));
      },
    });
  }
}
