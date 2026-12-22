import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, computed, effect, inject, input, output, signal, untracked } from '@angular/core';
import { FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { OfferDto, OfferLetterPreviewDto, OfferStepDto, OfferViewDto, RecruitingService } from 'api';
import { Observable } from 'rxjs';
import { UiButton, UiDateInput, UiFormField, UiStatusBadge, UiToastService } from 'ui';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { quiet } from '../../psych/psych-common';

/** Види причин відмови кандидата (сервер приймає лише їх). */
const DECLINE_KINDS = ['salary', 'other_offer', 'counter_offer', 'conditions', 'location', 'other'] as const;

/**
 * Блок «Офер» у карті найму й на сторінці погоджувача (TDD offer-approval): чернетка умов з версіями, подання й паралельні кроки погодження,
 * лист кандидату й відповідь, яку вносить рекрутер. Оклад — лише з `org.salary.read`
 * на підрозділ вакансії; без права сервер віддає `salaryAmount = null`, а блок показує «прихований» (Q-302).
 * Тогл `recruiting.offer` вимкнено (404) — блоку немає.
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
            <ui-status-badge [tone]="tone(cur.status)" data-test="offer-status">{{ 'hiring.offer.status.' + cur.status | transloco }}</ui-status-badge>
            @if (v.awaitsSalary) { <ui-status-badge tone="warn" data-test="offer-awaits-salary">{{ 'hiring.offer.awaitsSalary' | transloco }}</ui-status-badge> }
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
            <ui-form-field #sa [label]="'hiring.offer.salary' | transloco" [hint]="v.salaryVisible ? '' : ((v.current?.salaryFilled ? 'hiring.offer.salaryFilledHint' : 'hiring.offer.salaryByHr') | transloco)">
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
                <button uiButton type="button" [disabled]="busy() || !v.canSubmit || form.dirty || !!missing()" (click)="submit(v)" data-test="offer-submit">{{ 'hiring.offer.submit' | transloco }}</button>
              }
              @if (v.current?.status === 'draft') {
                @if (!v.canSubmit) { <span class="ui-mute" data-test="offer-submit-stage">{{ 'hiring.offer.submitStage' | transloco }}</span> }
                @else if (form.dirty) { <span class="ui-mute" data-test="offer-submit-dirty">{{ 'hiring.offer.submitDirty' | transloco }}</span> }
                @else if (missing(); as m) { <span class="ui-mute" data-test="offer-missing-fields">{{ 'hiring.offer.submitMissing' | transloco: { fields: m } }}</span> }
              }
            </div>
          </form>
        } @else if (v.current; as cur) {
          <dl class="grid" data-test="offer-readonly">
            <div><dt>{{ 'hiring.offer.position' | transloco }}</dt><dd>{{ cur.positionName }}</dd></div>
            <div><dt>{{ 'hiring.offer.startDate' | transloco }}</dt><dd>{{ cur.startDate ? (cur.startDate | kyivDate) : '—' }}</dd></div>
            <div><dt>{{ 'hiring.offer.salary' | transloco }}</dt><dd data-test="offer-salary-text">{{ salaryText(cur) }}</dd></div>
            <div><dt>{{ 'hiring.offer.probation' | transloco }}</dt><dd>{{ cur.probationMonths === null ? '—' : ('hiring.offer.months' | transloco: { n: +cur.probationMonths }) }}</dd></div>
            <div><dt>{{ 'hiring.offer.respondBy' | transloco }}</dt><dd>{{ cur.respondBy ? (cur.respondBy | kyivDate) : '—' }}</dd></div>
            <div class="wide"><dt>{{ 'hiring.offer.conditions' | transloco }}</dt><dd>{{ cur.conditions ?? '—' }}</dd></div>
          </dl>
        }

        @if (v.canSetSalary && !v.canEdit) {
          <form class="decision" (submit)="$event.preventDefault(); saveSalary(v)" novalidate data-test="offer-salary-form">
            <h3>{{ 'hiring.offer.salaryOnly.title' | transloco }}</h3>
            <ui-form-field #so class="short" [label]="'hiring.offer.salary' | transloco" [hint]="'hiring.offer.salaryOnly.hint' | transloco">
              <input [id]="so.controlId" type="number" min="1" step="0.01" [formControl]="onlySalary" data-test="offer-only-salary" />
            </ui-form-field>
            <div class="row"><button uiButton variant="primary" type="submit" [disabled]="busy() || onlySalary.invalid || onlySalary.pristine" data-test="offer-salary-save">{{ 'hiring.offer.salaryOnly.save' | transloco }}</button></div>
          </form>
        }
        @if (v.salaryAuthor; as sa) {
          <p class="ui-mute" data-test="offer-salary-author">{{ 'hiring.offer.salaryAuthor' | transloco: { name: sa.name ?? '—', at: (sa.at | kyivDate: true) } }}</p>
        }

        @if (steps().length) {
          <div class="steps" data-test="offer-steps">
            <h3>{{ 'hiring.offer.steps.title' | transloco }}</h3>
            <ul>
              @for (s of steps(); track s.id) {
                <li [attr.data-test]="'offer-step-' + s.kind">
                  <span>{{ 'hiring.offer.steps.kind.' + s.kind | transloco }}</span>
                  <ui-status-badge [tone]="stepTone(s.status)">{{ 'hiring.offer.steps.status.' + s.status | transloco }}</ui-status-badge>
                  @if (s.decidedAt) { <span class="ui-mute">{{ s.decidedByName ?? '—' }}, {{ s.decidedAt | kyivDate: true }}</span> }
                  @if (s.bySalaryAuthor) { <span class="ui-mute" data-test="offer-step-self">{{ 'hiring.offer.steps.bySalaryAuthor' | transloco }}</span> }
                  @if (s.comment) { <q data-test="offer-step-comment">{{ s.comment }}</q> }
                </li>
              }
            </ul>
          </div>
        }

        @for (s of mine(); track s.id) {
          <div class="decision" data-test="offer-decision">
            <h3>{{ 'hiring.offer.decision.title' | transloco: { step: ('hiring.offer.steps.kind.' + s.kind | transloco) } }}</h3>
            <ui-form-field #cm [label]="'hiring.offer.decision.comment' | transloco">
              <textarea #txt [id]="cm.controlId" rows="2" maxlength="2000" (input)="setComment(s.id, txt.value)" data-test="offer-decision-comment"></textarea>
            </ui-form-field>
            <p class="ui-mute">{{ 'hiring.offer.decision.hint' | transloco }}</p>
            <div class="row">
              <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="decide(s, true)" data-test="offer-approve">{{ 'hiring.offer.decision.approve' | transloco }}</button>
              <button uiButton variant="danger" type="button" [disabled]="busy() || !commentOf(s.id)" (click)="decide(s, false)" data-test="offer-return">{{ 'hiring.offer.decision.return' | transloco }}</button>
            </div>
          </div>
        }

        @if (v.current; as cur) {
          @if (cur.sentAt) {
            <p data-test="offer-sent">{{ (v.letterStatus ? 'hiring.offer.send.byLetter' : 'hiring.offer.send.inPerson') | transloco: { at: (cur.sentAt | kyivDate: true) } }}
              @if (cur.status === 'sent' && cur.respondBy) { · {{ 'hiring.offer.send.waiting' | transloco: { date: (cur.respondBy | kyivDate) } }} }</p>
          }
          @if (v.letterStatus; as ls) {
            <p class="row" data-test="offer-letter-status">{{ 'hiring.offer.send.letterLabel' | transloco }}
              <ui-status-badge [tone]="ls === 'sent' ? 'ok' : ls === 'failed' ? 'bad' : 'neutral'">{{ 'hiring.offer.send.status.' + ls | transloco }}</ui-status-badge></p>
          }
          @if (cur.declineReason) { <p data-test="offer-decline-reason">{{ 'hiring.offer.answer.declinedBecause' | transloco }}: <q>{{ cur.declineReason }}</q></p> }
        }

        @if (v.canSend) {
          <div class="decision" data-test="offer-send">
            <h3>{{ (v.current?.status === 'sent' ? 'hiring.offer.send.again' : 'hiring.offer.send.title') | transloco }}</h3>
            @if (letter(); as l) {
              <p><strong>{{ l.subject }}</strong></p>
              <pre data-test="offer-letter">{{ l.body }}</pre>
              @if (!l.salaryVisible) { <p class="ui-mute">{{ 'hiring.offer.send.hiddenHint' | transloco }}</p> }
              @if (!l.canSendLetter) {
                <p class="ui-mute" data-test="offer-letter-blocked">{{ (l.candidateHasEmail ? 'hiring.offer.send.lettersOff' : 'hiring.offer.send.noEmail') | transloco }}</p>
              }
              <div class="row">
                <button uiButton variant="primary" type="button" [disabled]="busy() || !l.canSendLetter" (click)="send(v, true)" data-test="offer-send-letter">{{ 'hiring.offer.send.letter' | transloco }}</button>
                @if (v.current?.status !== 'sent') {
                  <button uiButton type="button" [disabled]="busy()" (click)="send(v, false)" data-test="offer-send-person">{{ 'hiring.offer.send.person' | transloco }}</button>
                }
              </div>
            } @else {
              <div class="row"><button uiButton [variant]="v.current?.status === 'sent' ? 'secondary' : 'primary'" type="button" [disabled]="busy()" (click)="openLetter()" data-test="offer-letter-open">{{ 'hiring.offer.send.preview' | transloco }}</button></div>
            }
          </div>
        }

        @if (v.canRespond) {
          <div class="decision" data-test="offer-answer">
            <h3>{{ (answered(v) ? 'hiring.offer.answer.fix' : 'hiring.offer.answer.title') | transloco }}</h3>
            @if (v.current?.status !== 'declined') {
            <ui-form-field #dk class="short" [label]="'hiring.offer.answer.kind' | transloco">
              <select #kind [id]="dk.controlId" (change)="declineKind.set(kind.value)" data-test="offer-answer-kind">
                <option value="" [selected]="!declineKind()">{{ 'hiring.offer.answer.kindNone' | transloco }}</option>
                @for (k of declineKinds; track k) { <option [value]="k" [selected]="declineKind() === k">{{ 'hiring.offer.answer.kinds.' + k | transloco }}</option> }
              </select>
            </ui-form-field>
            <ui-form-field #dr [label]="'hiring.offer.answer.reason' | transloco">
              <textarea #why [id]="dr.controlId" rows="2" maxlength="1000" [value]="reason()" (input)="reason.set(why.value)" data-test="offer-answer-reason"></textarea>
            </ui-form-field>
            }
            <div class="row">
              @if (v.current?.status !== 'accepted') {
                <button uiButton [variant]="answered(v) ? 'secondary' : 'primary'" type="button" [disabled]="busy()" (click)="respond(v, true)" data-test="offer-accepted">{{ 'hiring.offer.answer.accepted' | transloco }}</button>
              }
              @if (v.current?.status !== 'declined') {
                <button uiButton type="button" [disabled]="busy() || !reason().trim()" (click)="respond(v, false)" data-test="offer-declined">{{ 'hiring.offer.answer.declined' | transloco }}</button>
              }
            </div>
          </div>
        }

        @if (v.canCancel) {
          <div class="row">
            @if (confirming()) {
              <span data-test="offer-cancel-ask">{{ (v.current?.status === 'sent' ? 'hiring.offer.cancelAskSent' : 'hiring.offer.cancelAsk') | transloco }}</span>
              <button uiButton variant="danger" type="button" [disabled]="busy()" (click)="cancel()" data-test="offer-cancel-yes">{{ 'hiring.offer.cancelYes' | transloco }}</button>
              <button uiButton type="button" [disabled]="busy()" (click)="confirming.set(false)" data-test="offer-cancel-no">{{ 'hiring.offer.cancelNo' | transloco }}</button>
            } @else {
              <button uiButton variant="danger" type="button" [disabled]="busy()" (click)="confirming.set(true)" data-test="offer-cancel">{{ 'hiring.offer.cancel' | transloco }}</button>
            }
          </div>
        }

        @if (v.versions.length > 1) {
          <details data-test="offer-versions">
            <summary>{{ 'hiring.offer.history' | transloco: { n: v.versions.length - 1 } }}</summary>
            @for (o of v.versions.slice(1); track o.id) {
              <p class="ui-mute" data-test="offer-old-version">
                {{ 'hiring.offer.version' | transloco: { n: +o.version } }} · {{ 'hiring.offer.status.' + o.status | transloco }} ·
                {{ o.positionName }} · {{ salaryText(o) }} · {{ o.createdAt | kyivDate }}
                @for (s of stepsOf(o.id); track s.id) {
                  @if (s.comment) { <br />{{ 'hiring.offer.steps.kind.' + s.kind | transloco }}: <q>{{ s.comment }}</q> }
                }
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
    .short { max-width: 320px; }
    .chip { font-size: 11px; background: var(--ui-bg-3); border-radius: 999px; padding: 1px 8px; }
    dt { color: var(--ui-fg-2); font-size: 12px; }
    dd { margin: 0; }
    p { margin: 0; }
    h3 { font-size: 13px; font-weight: 600; margin: 0 0 6px; }
    ul { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 6px; }
    li { display: flex; gap: 8px; align-items: center; flex-wrap: wrap; }
    q { overflow-wrap: anywhere; }
    pre { white-space: pre-wrap; font: 12px/1.5 var(--ui-sans); margin: 0; background: var(--ui-bg-2); padding: 10px; border-radius: var(--ui-r); }
    .decision { border-top: 1px solid var(--ui-line); padding-top: 10px; display: flex; flex-direction: column; gap: 8px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class OfferBlock {
  readonly applicationId = input.required<string>();
  readonly stage = input<string | null>(null);
  /** Оферу немає або він недоступний (тогл, права): сторінка погоджувача показує порожній стан. */
  readonly unavailable = output<void>();

  private readonly api = inject(RecruitingService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  protected readonly months = [0, 1, 2, 3, 4, 5, 6];
  protected readonly view = signal<OfferViewDto | null>(null);
  protected readonly busy = signal(false);
  protected readonly confirming = signal(false);
  protected readonly letter = signal<OfferLetterPreviewDto | null>(null);
  protected readonly reason = signal('');
  /** Вид причини відмови для звіту «Офери»; не обов'язковий: пояснення словами обов'язкове й без нього. */
  protected readonly declineKinds = DECLINE_KINDS;
  protected readonly declineKind = signal('');
  /** C&B вносить лише оклад: решти полів чернетки тут немає (Q-340). */
  protected readonly onlySalary = new FormControl<number | null>(null, [Validators.required, Validators.min(0.01)]);
  private readonly comments = signal<Record<string, string>>({});
  /** Кроки чинної версії; після повернення лишаються видимими разом із коментарем, доки не створено нову чернетку. */
  protected readonly steps = computed(() => this.stepsOf(this.view()?.current?.id));
  protected readonly mine = computed(() => this.steps().filter((s) => s.canDecide));
  /** Чого бракує збереженій чернетці для подання (ті самі умови перевіряє сервер, 422 `offer_incomplete`). */
  protected readonly missing = computed(() => {
    const o = this.view()?.current;
    if (!o) return '';
    const empty: [boolean, string][] = [[!o.positionName, 'position'], [!o.startDate, 'startDate'], [!o.salaryFilled, 'salaryShort'], [!o.respondBy, 'respondBy']];
    return empty.filter(([e]) => e).map(([, k]) => this.i18n.translate(`hiring.offer.${k}`).toLowerCase()).join(', ');
  });
  protected readonly form = new FormGroup({
    positionName: new FormControl('', { nonNullable: true }),
    startDate: new FormControl('', { nonNullable: true }),
    salaryAmount: new FormControl<number | null>(null),
    probationMonths: new FormControl('', { nonNullable: true }),
    respondBy: new FormControl('', { nonNullable: true }),
    conditions: new FormControl('', { nonNullable: true }),
  });

  constructor() {
    // Етап найму змінює дозволені дії (подання, відповідь), тому після переходу перечитуємо офер.
    effect(() => { this.stage(); this.applicationId(); untracked(() => this.load()); });
  }

  /** Тогл вимкнено чи немає доступу (404/403) — блок не показується; тост не потрібен. */
  protected load(): void {
    this.api.getOffer({ id: this.applicationId() }, quiet()).subscribe({
      next: (v) => this.apply(v),
      error: () => { this.view.set(null); this.unavailable.emit(); },
    });
  }

  protected stepsOf(offerId: string | undefined): OfferStepDto[] {
    return (this.view()?.steps ?? []).filter((s) => s.offerId === offerId);
  }

  protected tone(status: string): 'ok' | 'bad' | 'warn' | 'neutral' {
    if (status === 'approved' || status === 'accepted') return 'ok';
    if (status === 'returned' || status === 'declined' || status === 'cancelled' || status === 'expired') return 'bad';
    return status === 'on_approval' ? 'warn' : 'neutral';
  }

  protected stepTone(status: string): 'ok' | 'bad' | 'warn' | 'neutral' {
    return status === 'approved' ? 'ok' : status === 'rejected' ? 'bad' : status === 'pending' ? 'warn' : 'neutral';
  }

  protected setComment(stepId: string, text: string): void { this.comments.update((c) => ({ ...c, [stepId]: text })); }
  protected commentOf(stepId: string): string { return (this.comments()[stepId] ?? '').trim(); }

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

  protected saveSalary(v: OfferViewDto): void {
    if (this.busy() || this.onlySalary.invalid) return;
    this.run(this.api.setOfferSalary({ id: this.applicationId(), body: { salaryAmount: Number(this.onlySalary.value), rowVersion: Number(v.current!.rowVersion) } }),
      'hiring.offer.salaryOnly.saved');
  }

  protected submit(v: OfferViewDto): void {
    this.run(this.api.submitOffer({ id: this.applicationId(), body: { rowVersion: Number(v.current!.rowVersion) } }), 'hiring.offer.submitted');
  }

  protected decide(step: OfferStepDto, approve: boolean): void {
    this.run(this.api.decideOffer({ id: this.applicationId(), body: { stepId: step.id, approve, comment: this.commentOf(step.id) || null } }),
      approve ? 'hiring.offer.decision.approved' : 'hiring.offer.decision.returned');
  }

  /** Відповідь уже внесено: блок пропонує лише протилежну (помилка чи кандидат передумав). */
  protected answered(v: OfferViewDto): boolean { return v.current?.status === 'accepted' || v.current?.status === 'declined'; }

  /** Перегляд перед надсиланням: без права на оклад замість суми — «прихований», у лист її підставить сервер (Q-302). */
  protected openLetter(): void {
    this.busy.set(true);
    this.api.previewOfferLetter({ id: this.applicationId() }).subscribe({
      next: (l) => { this.busy.set(false); this.letter.set(l); },
      error: () => this.busy.set(false),
    });
  }

  protected send(v: OfferViewDto, sendLetter: boolean): void {
    this.run(this.api.sendOffer({ id: this.applicationId(), body: { sendLetter, rowVersion: Number(v.current!.rowVersion) } }),
      sendLetter ? 'hiring.offer.send.done' : 'hiring.offer.send.donePerson');
  }

  protected respond(v: OfferViewDto, accepted: boolean): void {
    this.run(this.api.respondOffer({ id: this.applicationId(), body: { accepted, reason: accepted ? null : this.reason().trim(), reasonKind: accepted ? null : this.declineKind() || null, rowVersion: Number(v.current!.rowVersion) } }),
      'hiring.offer.answer.saved');
  }

  protected cancel(): void {
    this.run(this.api.cancelOffer({ id: this.applicationId() }), 'hiring.offer.cancelled');
  }

  /** Дія над офером → свіжий стан; 409 (хтось уже змінив) теж перечитує блок, причину показує спільний обробник помилок. */
  private run(call: Observable<unknown>, done: string): void {
    this.busy.set(true);
    call.subscribe({
      next: () => { this.busy.set(false); this.confirming.set(false); this.toast.success(this.i18n.translate(done)); this.load(); },
      error: (e: HttpErrorResponse) => { this.busy.set(false); this.confirming.set(false); if (e.status === 409) this.load(); },
    });
  }

  private apply(v: OfferViewDto): void {
    this.view.set(v);
    this.letter.set(null);
    this.reason.set('');
    this.declineKind.set('');
    const cur = v.current;
    this.onlySalary.reset(cur?.salaryAmount == null ? null : Number(cur.salaryAmount));
    this.form.setValue({
      positionName: cur?.positionName ?? v.defaultPositionName,
      startDate: cur?.startDate ?? '',
      salaryAmount: cur?.salaryAmount == null ? null : Number(cur.salaryAmount),
      probationMonths: cur?.probationMonths == null ? '' : `${cur.probationMonths}`,
      respondBy: cur?.respondBy ?? '',
      conditions: cur?.conditions ?? '',
    });
    this.form.markAsPristine();
  }
}
