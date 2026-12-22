import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, inject, input, signal } from '@angular/core';
import { FormControl, FormGroup, ReactiveFormsModule } from '@angular/forms';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { OfferDto, OfferViewDto, RecruitingService } from 'api';
import { UiButton, UiFormField, UiStatusBadge, UiToastService, UiDateInput } from 'ui';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { quiet } from '../../psych/psych-common';

/**
 * Блок «Офер» у карті найму (TDD offer-approval, PR 1): чернетка умов з версіями. Оклад — лише з `org.salary.read`
 * на підрозділ вакансії; без права сервер віддає `salaryAmount = null`, а блок показує «прихований» (Q-302).
 * Тогл `recruiting.offer` вимкнено (404) — блоку немає. Погодження — PR 2.
 */
@Component({
  selector: 'app-offer-block',
  imports: [UiDateInput, ReactiveFormsModule, TranslocoPipe, UiButton, UiFormField, UiStatusBadge, KyivDatePipe],
  template: `
    @if (view(); as v) {
      <section class="card wide" aria-labelledby="offer-h" data-test="offer-block">
        <header class="row">
          <h2 id="offer-h">{{ 'hiring.offer.title' | transloco }}</h2>
          @if (v.current; as cur) {
            <ui-status-badge [tone]="cur.status === 'cancelled' ? 'bad' : 'neutral'" data-test="offer-status">{{ 'hiring.offer.status.' + cur.status | transloco }}</ui-status-badge>
            <span class="chip" data-test="offer-version">{{ 'hiring.offer.version' | transloco: { n: +cur.version } }}</span>
          }
        </header>
        @if (!v.current) { <p class="ui-mute" data-test="offer-none">{{ 'hiring.offer.none' | transloco }}</p> }

        @if (v.canEdit) {
          <form [formGroup]="form" class="grid" (ngSubmit)="save(v)" novalidate>
            <ui-form-field #pn [label]="'hiring.offer.position' | transloco">
              <input [id]="pn.controlId" formControlName="positionName" [placeholder]="v.defaultPositionName" data-test="offer-position" />
            </ui-form-field>
            <ui-form-field #sd [label]="'hiring.offer.startDate' | transloco">
              <ui-date-input [inputId]="sd.controlId" formControlName="startDate" data-test="offer-start" />
            </ui-form-field>
            <ui-form-field #sa [label]="'hiring.offer.salary' | transloco">
              @if (v.salaryVisible) {
                <input [id]="sa.controlId" type="number" min="1" step="0.01" formControlName="salaryAmount" data-test="offer-salary" />
              } @else {
                <input [id]="sa.controlId" [value]="hiddenSalary(v.current)" disabled data-test="offer-salary-hidden" />
              }
            </ui-form-field>
            <ui-form-field #pm [label]="'hiring.offer.probation' | transloco">
              <select [id]="pm.controlId" formControlName="probationMonths" data-test="offer-probation">
                <option value="">—</option>
                @for (m of months; track m) { <option [value]="m">{{ 'hiring.offer.months' | transloco: { n: m } }}</option> }
              </select>
            </ui-form-field>
            <ui-form-field #rb [label]="'hiring.offer.respondBy' | transloco">
              <ui-date-input [inputId]="rb.controlId" formControlName="respondBy" data-test="offer-respond-by" />
            </ui-form-field>
            <ui-form-field #cd class="wide" [label]="'hiring.offer.conditions' | transloco">
              <textarea [id]="cd.controlId" formControlName="conditions" rows="3" maxlength="2000" data-test="offer-conditions"></textarea>
            </ui-form-field>
            <div class="row wide">
              <button uiButton variant="primary" type="submit" [disabled]="busy()" data-test="offer-save">
                {{ (v.current?.status === 'draft' ? 'hiring.offer.save' : 'hiring.offer.create') | transloco }}
              </button>
              @if (v.current?.status === 'draft') {
                <button uiButton variant="danger" type="button" [disabled]="busy()" (click)="cancel()" data-test="offer-cancel">{{ 'hiring.offer.cancel' | transloco }}</button>
              }
            </div>
          </form>
        } @else if (v.current; as cur) {
          <dl class="grid" data-test="offer-readonly">
            <div><dt>{{ 'hiring.offer.position' | transloco }}</dt><dd>{{ cur.positionName }}</dd></div>
            <div><dt>{{ 'hiring.offer.startDate' | transloco }}</dt><dd>{{ cur.startDate ? (cur.startDate | kyivDate) : '—' }}</dd></div>
            <div><dt>{{ 'hiring.offer.salary' | transloco }}</dt><dd data-test="offer-salary-text">{{ salaryText(cur) }}</dd></div>
            <div><dt>{{ 'hiring.offer.probation' | transloco }}</dt><dd>{{ cur.probationMonths ?? '—' }}</dd></div>
            <div class="wide"><dt>{{ 'hiring.offer.conditions' | transloco }}</dt><dd>{{ cur.conditions ?? '—' }}</dd></div>
          </dl>
        }

        @if (v.versions.length > 1) {
          <details data-test="offer-versions">
            <summary>{{ 'hiring.offer.history' | transloco: { n: v.versions.length - 1 } }}</summary>
            @for (o of v.versions.slice(1); track o.id) {
              <p class="ui-mute" data-test="offer-old-version">
                {{ 'hiring.offer.version' | transloco: { n: +o.version } }} · {{ 'hiring.offer.status.' + o.status | transloco }} ·
                {{ o.positionName }} · {{ salaryText(o) }} · {{ o.createdAt | kyivDate }}
              </p>
            }
          </details>
        }
      </section>
    }
  `,
  styles: `
    .card { background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 14px 16px; display: flex; flex-direction: column; gap: 10px; font-size: 13px; }
    h2 { font-size: 14px; font-weight: 600; }
    .row { display: flex; gap: 8px; align-items: center; flex-wrap: wrap; }
    .grid { display: grid; grid-template-columns: repeat(3, minmax(0, 1fr)); gap: 10px 16px; margin: 0; }
    .grid .wide { grid-column: 1 / -1; }
    .chip { font-size: 11px; background: var(--ui-bg-3); border-radius: 999px; padding: 1px 8px; }
    dt { color: var(--ui-fg-2); font-size: 12px; }
    dd { margin: 0; }
    p { margin: 0; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class OfferBlock implements OnInit {
  readonly applicationId = input.required<string>();

  private readonly api = inject(RecruitingService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  protected readonly months = [0, 1, 2, 3, 4, 5, 6];
  protected readonly view = signal<OfferViewDto | null>(null);
  protected readonly busy = signal(false);
  protected readonly form = new FormGroup({
    positionName: new FormControl('', { nonNullable: true }),
    startDate: new FormControl('', { nonNullable: true }),
    salaryAmount: new FormControl<number | null>(null),
    probationMonths: new FormControl('', { nonNullable: true }),
    respondBy: new FormControl('', { nonNullable: true }),
    conditions: new FormControl('', { nonNullable: true }),
  });

  ngOnInit(): void { this.load(); }

  /** Тогл вимкнено чи немає доступу (404/403) — блок не показується; тост не потрібен. */
  protected load(): void {
    this.api.getOffer({ id: this.applicationId() }, quiet()).subscribe({
      next: (v) => this.apply(v),
      error: () => this.view.set(null),
    });
  }

  protected hiddenSalary(cur: OfferDto | null | undefined): string {
    return cur?.salaryFilled ? this.i18n.translate('hiring.offer.salaryHidden') : '—';
  }

  protected salaryText(o: OfferDto): string {
    if (!o.salaryVisible) return o.salaryFilled ? this.i18n.translate('hiring.offer.salaryHidden') : '—';
    return o.salaryAmount == null ? '—' : `${Number(o.salaryAmount).toLocaleString('uk-UA')} ${o.salaryCurrency}`;
  }

  protected save(v: OfferViewDto): void {
    const f = this.form.getRawValue();
    const cur = v.current?.status === 'draft' ? v.current : null;
    const salaryEmpty = f.salaryAmount == null || `${f.salaryAmount}` === '';
    this.busy.set(true);
    this.api.saveOffer({
      id: this.applicationId(),
      body: {
        positionName: f.positionName || null,
        startDate: f.startDate || null,
        salaryAmount: v.salaryVisible && !salaryEmpty ? Number(f.salaryAmount) : null,
        // Порожнє поле в того, хто бачить оклад, — явне очищення (без прапорця сервер оклад не стирає).
        clearSalary: v.salaryVisible && salaryEmpty && !!v.current?.salaryFilled,
        salaryCurrency: v.salaryVisible ? 'UAH' : null,
        probationMonths: f.probationMonths === '' ? null : Number(f.probationMonths),
        respondBy: f.respondBy || null,
        conditions: f.conditions || null,
        rowVersion: cur ? Number(cur.rowVersion) : null,
      },
    }).subscribe({
      next: () => { this.busy.set(false); this.toast.success(this.i18n.translate('hiring.offer.saved')); this.load(); },
      error: (e: HttpErrorResponse) => { this.busy.set(false); if (e.status === 409) this.load(); },
    });
  }

  protected cancel(): void {
    this.busy.set(true);
    this.api.cancelOffer({ id: this.applicationId() }).subscribe({
      next: () => { this.busy.set(false); this.load(); },
      error: () => this.busy.set(false),
    });
  }

  private apply(v: OfferViewDto): void {
    this.view.set(v);
    const cur = v.current;
    this.form.setValue({
      positionName: cur?.positionName ?? v.defaultPositionName,
      startDate: cur?.startDate ?? '',
      salaryAmount: cur?.salaryAmount == null ? null : Number(cur.salaryAmount),
      probationMonths: cur?.probationMonths == null ? '' : `${cur.probationMonths}`,
      respondBy: cur?.respondBy ?? '',
      conditions: cur?.conditions ?? '',
    });
  }
}
