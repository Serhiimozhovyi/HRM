import { HttpContext, HttpErrorResponse } from '@angular/common/http';
import { RouterLink } from '@angular/router';
import { ChangeDetectionStrategy, Component, computed, effect, inject, input, output, signal, untracked } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { VeteranCaseDto, VeteranCoordinatorDto, VeteranPostDto, VeteranRequestDto, VeteranSuggestionDto, VeteransService } from 'api';
import { UiButton, UiFormField, UiToastService, UiDateInput } from 'ui';
import { SILENT_ERRORS } from '../../core/http/error.interceptor';
import { AuthService } from '../../core/auth/auth.service';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { PERMISSIONS } from '../../core/permissions';
import { num } from '../manager/manager-common';
import { CONTACTS } from './veterans-desk';
import { VeteranSuggestionMore } from './veteran-suggestion-more';

const quiet = () => new HttpContext().set(SILENT_ERRORS, true);
const status = (e: unknown) => (e instanceof HttpErrorResponse ? e.status : 0);
/** Відповіді не було, вона невідома або версія застаріла: перед повтором звіряємо стан сутності (05 «Рішення Claude», F-109/2). */
const recheck = (e: unknown) => { const s = status(e); return s === 0 || s >= 500 || s === 409; };

/** Код справи як у бекенді: `В-007`. */
export function veteranCode(code: number | string): string {
  return `В-${String(num(code)).padStart(3, '0')}`;
}

/** Категорія картки за зміною статусу служби — як `SuggestionChanges.CategoryFor` у бекенді. */
export function categoryFor(change: string): string {
  return change === 'mobilized' ? 'serving' : 'demobilized';
}

export const VETERAN_CATEGORIES = ['serving', 'demobilized', 'veteran'] as const;
export const VETERAN_CHANNELS = ['telegram', 'email', 'inapp'] as const;
const OPEN_REQUESTS = ['new', 'in_progress', 'waiting'];

/**
 * «Прийняти пропозицію» супроводу (F-109/1). Підстава — дата згоди людини й категорія; для наявної справи (`update_category`) — лише категорія
 * з версією картки. Після успіху панель показує повернуту справу, а черга перечитується — пропозиція зникає.
 */
@Component({
  selector: 'app-veteran-accept',
  imports: [UiDateInput, TranslocoPipe, UiButton, UiFormField, KyivDatePipe, RouterLink, VeteranSuggestionMore],
  template: `
    <div class="act" data-test="vet-accept">
      @if (opened(); as c) {
        <div class="ok" role="status" data-test="vet-case-opened">
          <p><strong>{{ 'veterans.work.acceptSuggestion.done' | transloco }}</strong></p>
          <dl>
            <dt>{{ 'veterans.work.case' | transloco }}</dt><dd class="ui-mono" data-test="vet-case-code">{{ code(c.code) }}</dd>
            <dt>{{ 'veterans.work.category' | transloco }}</dt><dd>{{ 'veterans.work.categories.' + c.category | transloco }}</dd>
            <dt>{{ 'veterans.work.stage' | transloco }}</dt><dd>{{ 'veterans.work.stages.' + c.stage | transloco }}</dd>
            <dt>{{ 'veterans.work.coordinator' | transloco }}</dt><dd>{{ c.coordinator.name }}</dd>
            <dt>{{ 'veterans.work.consentOn' | transloco }}</dt><dd>{{ c.consentGivenOn | kyivDate }}</dd>
          </dl>
          <a [routerLink]="['/veterans/cases', c.id, 'card']">{{ 'veteransDesk.openCase' | transloco }}</a>
        </div>
      } @else {
        <p class="ui-mute">{{ 'veterans.work.suggestionHint.' + suggestion().kind | transloco }}</p>
        <app-veteran-suggestion-more [suggestionId]="suggestion().id" (dismissed)="dismissed.emit()" />
        @if (canAccept) {
        @if (!existing()) {
          <ui-form-field #cf [label]="'veterans.work.consentOn' | transloco" [required]="true" [hint]="'veterans.work.consentHint' | transloco">
            <ui-date-input [inputId]="cf.controlId" [value]="consentOn()" (valueChange)="consentOn.set($event)" data-test="vet-consent" />
          </ui-form-field>
        }
        @if (!existing()) {
          <ui-form-field #pc [label]="'veteransDesk.fields.preferredContact' | transloco" [required]="true">
            <select [id]="pc.controlId" (change)="contact.set($any($event.target).value)" data-test="vet-contact">
              @for (k of contacts; track k) { <option [value]="k" [selected]="k === contact()">{{ 'veteransDesk.contacts.' + k | transloco }}</option> }
            </select>
          </ui-form-field>
        }
        <ui-form-field #kf [label]="'veterans.work.category' | transloco" [required]="true">
          <select [id]="kf.controlId" (change)="category.set($any($event.target).value)" data-test="vet-category">
            @for (k of categories; track k) { <option [value]="k" [selected]="k === category()">{{ 'veterans.work.categories.' + k | transloco }}</option> }
          </select>
        </ui-form-field>
        @if (confirming()) {
          <p class="q">{{ 'veterans.work.acceptSuggestion.confirm' | transloco }}</p>
          <div class="row">
            <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="accept()" data-test="vet-accept-confirm">{{ 'veterans.work.acceptSuggestion.button' | transloco }}</button>
            <button uiButton variant="ghost" type="button" [disabled]="busy()" (click)="confirming.set(false)">{{ 'app.cancel' | transloco }}</button>
          </div>
        } @else {
          <button uiButton variant="primary" type="button" [disabled]="!ready()" (click)="confirming.set(true)" data-test="vet-accept-start">{{ 'veterans.work.acceptSuggestion.button' | transloco }}</button>
        }
        @if (failed(); as f) { <p class="err" role="alert" data-test="vet-accept-error">{{ 'veterans.work.errors.' + f | transloco }}</p> }
        } @else { <p class="ui-mute" data-test="vet-accept-no-right">{{ 'veteransDesk.suggestion.noAccept' | transloco }}</p> }
      }
    </div>
  `,
  styles: `.act { display: flex; flex-direction: column; gap: 10px; font-size: 13px; } .row { display: flex; gap: 8px; } .q, p { margin: 0; }
    select, input { font: inherit; width: 100%; } .err { color: var(--ui-bad); }
    dl { display: grid; grid-template-columns: 140px 1fr; gap: 4px 12px; margin: 8px 0 0; } dt { color: var(--ui-mute); } dd { margin: 0; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class VeteranAcceptAction {
  readonly suggestion = input.required<VeteranSuggestionDto>();
  /** Пропозицію прийнято: черга перечитується, панель лишається на повернутій справі. */
  readonly accepted = output<void>();
  /** Пропозицію відхилено: вона виходить із черги. */
  readonly dismissed = output<void>();
  /** Прийняття відкриває чи змінює справу, тож потребує й права вести справи. */
  protected readonly canAccept = inject(AuthService).hasPermission(PERMISSIONS.veteransCaseWrite);
  private readonly api = inject(VeteransService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly categories = VETERAN_CATEGORIES;
  protected readonly code = veteranCode;
  protected readonly contacts = CONTACTS;
  protected readonly contact = signal<string>('in_person');
  protected readonly consentOn = signal('');
  protected readonly category = signal('');
  protected readonly confirming = signal(false);
  protected readonly busy = signal(false);
  protected readonly failed = signal<'forbidden' | 'conflict' | 'error' | null>(null);
  protected readonly opened = signal<VeteranCaseDto | null>(null);
  /** Пропозиція оновити категорію наявної справи: потрібна її версія. */
  protected readonly existing = computed(() => this.suggestion().kind === 'update_category');
  private caseVersion: number | string | null = null;
  private readonly versionLoaded = signal(false);
  protected readonly ready = computed(() => !!this.category() && (this.existing() ? this.versionLoaded() : !!this.consentOn()));

  constructor() {
    effect(() => {
      const s = this.suggestion();
      untracked(() => {
        this.consentOn.set(''); this.contact.set('in_person'); this.category.set(categoryFor(s.change)); this.confirming.set(false); this.failed.set(null); this.opened.set(null);
        this.caseVersion = null; this.versionLoaded.set(false);
        if (this.canAccept && s.kind === 'update_category' && s.caseId) this.loadVersion(s.id, s.caseId);
      });
    });
  }

  private loadVersion(suggestionId: string, caseId: string): void {
    this.api.getVeteranCase({ id: caseId }, quiet()).subscribe({
      next: (c) => { if (this.suggestion().id !== suggestionId) return; this.caseVersion = c.version; this.versionLoaded.set(true); },
      error: () => { if (this.suggestion().id === suggestionId) this.failed.set('forbidden'); },
    });
  }

  protected accept(): void {
    if (this.busy() || !this.ready()) return;
    const s = this.suggestion();
    this.busy.set(true);
    this.failed.set(null);
    const body = this.existing()
      ? { category: this.category(), version: this.caseVersion, consentGivenOn: null, coordinatorUserId: null, deliveryEmail: null, nextMeetingOn: null, preferredContact: null, stage: null, subscribePosts: null }
      : { category: this.category(), consentGivenOn: this.consentOn(), version: null, coordinatorUserId: null, deliveryEmail: null, nextMeetingOn: null, preferredContact: this.contact(), stage: null, subscribePosts: null };
    this.api.acceptVeteranSuggestion({ id: s.id, body }, quiet()).subscribe({
      next: (r) => {
        if (this.suggestion().id !== s.id) return;
        this.busy.set(false); this.confirming.set(false);
        this.opened.set(r.case);
        this.toast.success(this.i18n.translate('veterans.work.acceptSuggestion.done'));
        this.accepted.emit();
      },
      error: (e: unknown) => {
        if (this.suggestion().id !== s.id) return;
        this.busy.set(false);
        const st = status(e);
        this.failed.set(st === 403 || st === 404 ? 'forbidden' : st === 409 ? 'conflict' : 'error');
      },
    });
  }
}

/**
 * Наступна дія і строк у зверненні справи (F-109/1): `setVeteranRequestNextAction` саме для вибраного звернення з його версією.
 * Після успіху черга перечитується — справа стає на нову позицію за строком, панель лишається на ній.
 */
@Component({
  selector: 'app-veteran-next-action',
  imports: [UiDateInput, TranslocoPipe, UiButton, UiFormField, KyivDatePipe, RouterLink],
  template: `
    <div class="act" data-test="vet-next">
      @if (!preferred() && canRead) { <a [routerLink]="['/veterans/cases', caseId(), 'card']" data-test="vet-open-case">{{ 'veteransDesk.openCase' | transloco }}</a> }
      @if (state() === 'loading') {
        <div class="skel" aria-hidden="true" data-test="vet-next-loading"><span></span><span></span></div>
      } @else if (state() === 'error') {
        <p class="err" role="alert" data-test="vet-next-load-error">{{ 'veterans.work.errors.load' | transloco }}</p>
        <button uiButton size="sm" type="button" (click)="load()" data-test="vet-next-retry">{{ 'home.queue.common.retry' | transloco }}</button>
      } @else if (state() === 'forbidden') {
        <p class="ui-mute" data-test="vet-next-forbidden">{{ 'veterans.work.forbidden' | transloco }}</p>
      } @else if (!requests().length) {
        <p class="ui-mute" data-test="vet-next-none">{{ 'veterans.work.noOpenRequests' | transloco }}</p>
      } @else {
        <ui-form-field #rf [label]="'veterans.work.request' | transloco" [required]="true">
          <select [id]="rf.controlId" (change)="pick($any($event.target).value)" data-test="vet-request">
            @for (r of requests(); track r.id) {
              <option [value]="r.id" [selected]="r.id === requestId()">№ {{ num(r.number) }} · {{ r.title }}</option>
            }
          </select>
        </ui-form-field>
        @if (current(); as r) {
          <p class="ui-mute" data-test="vet-next-current">
            @if (r.nextAction; as a) { {{ 'veterans.work.currentAction' | transloco: { text: a.text } }} · {{ a.dueOn | kyivDate }} }
            @else { {{ 'veterans.work.noAction' | transloco }} }
          </p>
        }
        <ui-form-field #tf [label]="'veterans.work.nextActionText' | transloco" [required]="true">
          <input [id]="tf.controlId" type="text" maxlength="500" [value]="text()" (input)="text.set($any($event.target).value)" data-test="vet-next-text" />
        </ui-form-field>
        <ui-form-field #df [label]="'veterans.work.nextActionDue' | transloco" [required]="true">
          <ui-date-input [inputId]="df.controlId" [value]="dueOn()" (valueChange)="dueOn.set($event)" data-test="vet-next-due" />
        </ui-form-field>
        @if (!assigneeUserId()) {
          <ui-form-field #af [label]="'veterans.work.assignee' | transloco" [required]="true" [hint]="'veterans.work.assigneeHint' | transloco">
            <input [id]="af.controlId" type="text" maxlength="80" [value]="assigneeLabel()" (input)="assigneeLabel.set($any($event.target).value)" data-test="vet-next-assignee" />
          </ui-form-field>
        }
        @if (confirming()) {
          <p class="q">{{ 'veterans.work.nextAction.confirm' | transloco }}</p>
          <div class="row">
            <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="save()" data-test="vet-next-confirm">{{ 'veterans.work.nextAction.button' | transloco }}</button>
            <button uiButton variant="ghost" type="button" [disabled]="busy()" (click)="confirming.set(false)">{{ 'app.cancel' | transloco }}</button>
          </div>
        } @else {
          <button uiButton variant="primary" type="button" [disabled]="!ready()" (click)="confirming.set(true)" data-test="vet-next-save">{{ 'veterans.work.nextAction.button' | transloco }}</button>
        }
        @if (failed(); as f) { <p class="err" role="alert" data-test="vet-next-error">{{ 'veterans.work.errors.' + f | transloco }}</p> }
      }
    </div>
  `,
  styles: `.act { display: flex; flex-direction: column; gap: 10px; font-size: 13px; } .row { display: flex; gap: 8px; } .q, p { margin: 0; }
    select, input { font: inherit; width: 100%; } .err { color: var(--ui-bad); }
    .skel { display: flex; flex-direction: column; gap: 8px; } .skel span { height: 32px; background: var(--ui-bg-2); border-radius: var(--ui-r); }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class VeteranNextAction {
  readonly caseId = input.required<string>();
  /** Звернення, з якого відкрито дію на сторінці справи; у черзі порожньо. */
  readonly preferred = input<string | null>(null);
  protected readonly canRead = inject(AuthService).hasPermission(PERMISSIONS.veteransCaseRead);
  /** Дію збережено: черга перечитується, панель лишається на справі. */
  readonly saved = output<void>();
  private readonly api = inject(VeteransService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly num = num;
  protected readonly state = signal<'loading' | 'ready' | 'error' | 'forbidden'>('loading');
  protected readonly requests = signal<VeteranRequestDto[]>([]);
  protected readonly requestId = signal('');
  protected readonly text = signal('');
  protected readonly dueOn = signal('');
  protected readonly assigneeUserId = signal<string | null>(null);
  protected readonly assigneeLabel = signal('');
  protected readonly confirming = signal(false);
  protected readonly busy = signal(false);
  protected readonly failed = signal<'conflict' | 'error' | 'forbidden' | null>(null);
  protected readonly current = computed(() => this.requests().find((r) => r.id === this.requestId()) ?? null);
  protected readonly ready = computed(() => !!this.current() && !!this.text().trim() && !!this.dueOn() && (!!this.assigneeUserId() || !!this.assigneeLabel().trim()));
  private seq = 0;

  constructor() {
    effect(() => { this.caseId(); untracked(() => this.load()); });
  }

  load(): void {
    const id = this.caseId();
    const at = ++this.seq;
    this.state.set('loading');
    this.failed.set(null);
    this.confirming.set(false);
    this.api.getVeteranCase({ id }, quiet()).subscribe({
      next: (c) => {
        if (at !== this.seq) return;
        const open = c.requests.filter((r) => OPEN_REQUESTS.includes(r.status));
        // Спершу звернення без дії або з простроченою дією.
        const first = open.find((r) => r.id === this.preferred()) ?? open.find((r) => r.nextActionMissing || r.isOverdue) ?? open[0];
        this.requests.set(open);
        this.pick(first?.id ?? '');
        this.state.set('ready');
      },
      error: (e: unknown) => {
        if (at !== this.seq) return;
        const st = status(e);
        this.requests.set([]);
        this.state.set(st === 403 || st === 404 ? 'forbidden' : 'error');
      },
    });
  }

  protected pick(id: string): void {
    this.requestId.set(id);
    const r = this.requests().find((x) => x.id === id);
    const a = r?.nextAction ?? null;
    this.text.set(a?.text ?? '');
    this.dueOn.set(a?.dueOn ?? '');
    this.assigneeUserId.set(a?.assignee?.userId ?? null);
    this.assigneeLabel.set(a?.assigneeLabel ?? '');
    this.confirming.set(false);
    this.failed.set(null);
  }

  protected save(): void {
    const r = this.current();
    if (this.busy() || !r || !this.ready()) return;
    const at = this.seq;
    this.busy.set(true);
    this.failed.set(null);
    const uid = this.assigneeUserId();
    this.api.setVeteranRequestNextAction({ id: r.id, body: {
      text: this.text().trim(), dueOn: this.dueOn(), assigneeUserId: uid, assigneeLabel: uid ? null : this.assigneeLabel().trim(), version: r.version,
    } }, quiet()).subscribe({
      next: (updated) => {
        if (at !== this.seq) return;
        this.busy.set(false); this.confirming.set(false);
        this.requests.update((list) => list.map((x) => (x.id === updated.id ? updated : x)));
        this.toast.success(this.i18n.translate('veterans.work.nextAction.done'));
        this.saved.emit();
      },
      error: (e: unknown) => {
        if (at !== this.seq) return;
        this.busy.set(false);
        const st = status(e);
        this.failed.set(st === 409 ? 'conflict' : st === 403 || st === 404 ? 'forbidden' : 'error');
      },
    });
  }
}

/**
 * «Передати справу» (F-109/2): лише дозволені координатори з `listVeteranCoordinators`, `handOverVeteranCase` з версією картки.
 * Відмова лишає попереднє призначення й показує нейтральну помилку; невідома відповідь — повтор спершу перечитує справу.
 */
@Component({
  selector: 'app-veteran-hand-over',
  imports: [TranslocoPipe, UiButton, UiFormField],
  template: `
    <div class="act" data-test="vet-handover">
      @if (state() === 'loading') {
        <div class="skel" aria-hidden="true"><span></span><span></span></div>
      } @else if (state() === 'forbidden') {
        <p class="ui-mute" data-test="vet-handover-forbidden">{{ 'veterans.work.forbidden' | transloco }}</p>
      } @else if (state() === 'error') {
        <p class="err" role="alert">{{ 'veterans.work.errors.load' | transloco }}</p>
        <button uiButton size="sm" type="button" (click)="load()" data-test="vet-handover-retry">{{ 'home.queue.common.retry' | transloco }}</button>
      } @else if (card(); as c) {
        <p data-test="vet-handover-current">{{ 'veterans.work.currentCoordinator' | transloco: { name: c.coordinator.name } }}</p>
        @if (options().length) {
          <ui-form-field #cf [label]="'veterans.work.toCoordinator' | transloco" [required]="true">
            <select [id]="cf.controlId" (change)="toUserId.set($any($event.target).value)" data-test="vet-handover-to">
              <option value="" [selected]="!toUserId()" disabled>{{ 'veterans.work.chooseCoordinator' | transloco }}</option>
              @for (o of options(); track o.userId) {
                <option [value]="o.userId" [selected]="o.userId === toUserId()">{{ o.name }} · {{ 'veterans.work.activeCases' | transloco: { n: num(o.activeCases) } }}</option>
              }
            </select>
          </ui-form-field>
          <ui-form-field #nf [label]="'veterans.work.handOverNote' | transloco">
            <input [id]="nf.controlId" type="text" maxlength="500" [value]="note()" (input)="note.set($any($event.target).value)" data-test="vet-handover-note" />
          </ui-form-field>
          @if (confirming()) {
            <p class="q">{{ 'veterans.work.handOver.confirm' | transloco }}</p>
            <div class="row">
              <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="handOver()" data-test="vet-handover-confirm">{{ 'veterans.work.handOver.button' | transloco }}</button>
              <button uiButton variant="ghost" type="button" [disabled]="busy()" (click)="confirming.set(false)">{{ 'app.cancel' | transloco }}</button>
            </div>
          } @else {
            <button uiButton variant="primary" type="button" [disabled]="!toUserId()" (click)="confirming.set(true)" data-test="vet-handover-start">{{ 'veterans.work.handOver.button' | transloco }}</button>
          }
        } @else {
          <p class="ui-mute" data-test="vet-handover-no-options">{{ 'veterans.work.noCoordinators' | transloco }}</p>
        }
        @if (failed(); as f) { <p class="err" role="alert" data-test="vet-handover-error">{{ 'veterans.work.errors.' + f | transloco }}</p> }
      }
    </div>
  `,
  styles: `.act { display: flex; flex-direction: column; gap: 10px; font-size: 13px; } .row { display: flex; gap: 8px; } .q, p { margin: 0; }
    select, input { font: inherit; width: 100%; } .err { color: var(--ui-bad); }
    .skel { display: flex; flex-direction: column; gap: 8px; } .skel span { height: 32px; background: var(--ui-bg-2); border-radius: var(--ui-r); }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class VeteranHandOverAction {
  readonly caseId = input.required<string>();
  readonly done = output<void>();
  private readonly api = inject(VeteransService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly num = num;
  protected readonly state = signal<'loading' | 'ready' | 'error' | 'forbidden'>('loading');
  protected readonly card = signal<VeteranCaseDto | null>(null);
  private readonly coordinators = signal<VeteranCoordinatorDto[]>([]);
  protected readonly options = computed(() => this.coordinators().filter((o) => o.userId !== this.card()?.coordinator.userId));
  protected readonly toUserId = signal('');
  protected readonly note = signal('');
  protected readonly confirming = signal(false);
  protected readonly busy = signal(false);
  protected readonly failed = signal<'handOver' | 'conflict' | null>(null);
  private unsure = false;
  private seq = 0;

  constructor() {
    effect(() => { this.caseId(); untracked(() => { this.toUserId.set(''); this.note.set(''); this.load(); }); });
  }

  load(): void {
    const id = this.caseId();
    const at = ++this.seq;
    this.state.set('loading');
    this.confirming.set(false);
    this.failed.set(null);
    this.unsure = false;
    this.api.getVeteranCase({ id }, quiet()).subscribe({
      next: (c) => {
        if (at !== this.seq) return;
        this.card.set(c);
        this.api.listVeteranCoordinators({ caseId: id }, quiet()).subscribe({
          next: (list) => { if (at === this.seq) { this.coordinators.set(list); this.state.set('ready'); } },
          error: (e: unknown) => { if (at === this.seq) this.state.set(status(e) === 403 || status(e) === 404 ? 'forbidden' : 'error'); },
        });
      },
      error: (e: unknown) => {
        if (at !== this.seq) return;
        this.card.set(null);
        this.state.set(status(e) === 403 || status(e) === 404 ? 'forbidden' : 'error');
      },
    });
  }

  protected handOver(): void {
    const c = this.card();
    const to = this.toUserId();
    if (this.busy() || !c || !to) return;
    const at = this.seq;
    this.busy.set(true);
    this.failed.set(null);
    if (!this.unsure) { this.send(c, to, at); return; }
    // Повтор після невідомої відповіді: спершу актуальна справа.
    this.api.getVeteranCase({ id: c.id }, quiet()).subscribe({
      next: (now) => {
        if (at !== this.seq) return;
        if (now.coordinator.userId === to) { this.finish(); return; }
        this.card.set(now);
        this.send(now, to, at);
      },
      error: () => { if (at === this.seq) { this.busy.set(false); this.failed.set('handOver'); } },
    });
  }

  private send(c: VeteranCaseDto, to: string, at: number): void {
    this.api.handOverVeteranCase({ id: c.id, body: { toUserId: to, note: this.note().trim() || null, version: c.version } }, quiet()).subscribe({
      next: () => { if (at === this.seq) this.finish(); },
      error: (e: unknown) => {
        if (at !== this.seq) return;
        this.busy.set(false);
        // Нейтральний текст: без причини, яка розкрила б чужу область чи склад координаторів.
        this.failed.set(status(e) === 409 ? 'conflict' : 'handOver');
        this.unsure = recheck(e);
      },
    });
  }

  private finish(): void {
    this.busy.set(false); this.confirming.set(false); this.unsure = false;
    this.toast.success(this.i18n.translate('veterans.work.handOver.done'));
    this.done.emit();
  }
}

/**
 * «Погодити матеріал» (F-109/3): джерело, аудиторія й канали з `getVeteranPost` → `approveVeteranPost` з версією.
 * Погодження лише публікує допис — справ читачів не створює. Повтор після невідомої відповіді спершу перечитує чернетку.
 */
@Component({
  selector: 'app-veteran-approve',
  imports: [TranslocoPipe, UiButton, RouterLink],
  template: `
    <div class="act" data-test="vet-approve">
      <a routerLink="/veterans/posts" [queryParams]="{ post: postId() }" data-test="vet-open-post">{{ 'veteransDesk.posts.openFull' | transloco }}</a>
      @if (state() === 'loading') {
        <div class="skel" aria-hidden="true"><span></span><span></span><span></span></div>
      } @else if (state() === 'forbidden') {
        <p class="ui-mute" data-test="vet-approve-forbidden">{{ 'veterans.work.forbidden' | transloco }}</p>
      } @else if (state() === 'error') {
        <p class="err" role="alert">{{ 'veterans.work.errors.load' | transloco }}</p>
        <button uiButton size="sm" type="button" (click)="load()" data-test="vet-approve-retry">{{ 'home.queue.common.retry' | transloco }}</button>
      } @else if (post(); as p) {
        <dl data-test="vet-post-facts">
          <dt>{{ 'veterans.work.source' | transloco }}</dt>
          <dd><a [href]="p.sourceUrl" target="_blank" rel="noopener noreferrer" data-test="vet-post-source">{{ p.foundItem?.sourceName || host(p.sourceUrl) }}</a></dd>
          <dt>{{ 'veterans.work.audience' | transloco }}</dt><dd data-test="vet-post-audience">{{ 'veterans.work.audiences.' + p.audience | transloco }}</dd>
          <dt>{{ 'veterans.work.origin' | transloco }}</dt><dd>{{ 'veterans.work.origins.' + p.origin | transloco }}</dd>
        </dl>
        <div class="text">
          <p><strong>{{ p.title }}</strong></p>
          @if (p.whatHappened) { <p>{{ p.whatHappened }}</p> }
          @if (p.whatToDo) { <p class="ui-mute">{{ p.whatToDo }}</p> }
        </div>
        @if (decided()) {
          <p class="ui-mute" data-test="vet-approve-decided">{{ 'veterans.work.postDecided' | transloco }}</p>
        } @else {
          <fieldset>
            <legend>{{ 'veterans.work.channels' | transloco }}</legend>
            @for (ch of channelList; track ch) {
              <label><input type="checkbox" [checked]="channels().includes(ch)" (change)="toggle(ch)" [attr.data-test]="'vet-channel-' + ch" />
                {{ 'veterans.work.channel.' + ch | transloco }}</label>
            }
          </fieldset>
          @if (confirming()) {
            <p class="q">{{ 'veterans.work.approvePost.confirm' | transloco }}</p>
            <div class="row">
              <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="approve()" data-test="vet-approve-confirm">{{ 'veterans.work.approvePost.button' | transloco }}</button>
              <button uiButton variant="ghost" type="button" [disabled]="busy()" (click)="confirming.set(false)">{{ 'app.cancel' | transloco }}</button>
            </div>
          } @else {
            <button uiButton variant="primary" type="button" [disabled]="!channels().length" (click)="confirming.set(true)" data-test="vet-approve-start">{{ 'veterans.work.approvePost.button' | transloco }}</button>
          }
          @if (failed(); as f) { <p class="err" role="alert" data-test="vet-approve-error">{{ (f === 'server' ? serverText() : 'veterans.work.errors.' + f | transloco) }}</p> }
        }
      }
    </div>
  `,
  styles: `.act { display: flex; flex-direction: column; gap: 10px; font-size: 13px; } .row { display: flex; gap: 8px; } .q, p { margin: 0; }
    dl { display: grid; grid-template-columns: 120px 1fr; gap: 4px 12px; margin: 0; } dt { color: var(--ui-mute); } dd { margin: 0; overflow-wrap: anywhere; }
    .text { display: flex; flex-direction: column; gap: 6px; border-left: 3px solid var(--ui-line); padding-left: 10px; }
    fieldset { border: 1px solid var(--ui-line); border-radius: var(--ui-r); padding: 8px 12px; margin: 0; display: flex; gap: 16px; flex-wrap: wrap; }
    legend { font-size: 12px; color: var(--ui-mute); padding: 0 4px; } label { display: inline-flex; gap: 6px; align-items: center; min-height: 32px; }
    .err { color: var(--ui-bad); }
    .skel { display: flex; flex-direction: column; gap: 8px; } .skel span { height: 32px; background: var(--ui-bg-2); border-radius: var(--ui-r); }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class VeteranApproveAction {
  readonly postId = input.required<string>();
  readonly done = output<void>();
  private readonly api = inject(VeteransService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly channelList = VETERAN_CHANNELS;
  protected readonly state = signal<'loading' | 'ready' | 'error' | 'forbidden'>('loading');
  protected readonly post = signal<VeteranPostDto | null>(null);
  protected readonly channels = signal<string[]>([]);
  protected readonly confirming = signal(false);
  protected readonly busy = signal(false);
  protected readonly decided = signal(false);
  protected readonly failed = signal<'approve' | 'conflict' | 'server' | null>(null);
  protected readonly serverText = signal('');
  private unsure = false;
  private seq = 0;

  constructor() {
    effect(() => { this.postId(); untracked(() => this.load()); });
  }

  protected host(url: string): string {
    try { return new URL(url).host; } catch { return url; }
  }

  load(): void {
    const id = this.postId();
    const at = ++this.seq;
    this.state.set('loading');
    this.confirming.set(false); this.failed.set(null); this.decided.set(false); this.unsure = false;
    this.api.getVeteranPost({ id }, quiet()).subscribe({
      next: (p) => {
        if (at !== this.seq) return;
        this.post.set(p);
        this.channels.set(p.suggestedChannels.filter((c) => (VETERAN_CHANNELS as readonly string[]).includes(c)));
        this.decided.set(p.status !== 'draft');
        this.state.set('ready');
      },
      error: (e: unknown) => {
        if (at !== this.seq) return;
        this.post.set(null);
        this.state.set(status(e) === 403 || status(e) === 404 ? 'forbidden' : 'error');
      },
    });
  }

  protected toggle(ch: string): void {
    this.channels.update((l) => (l.includes(ch) ? l.filter((x) => x !== ch) : [...l, ch]));
  }

  protected approve(): void {
    const p = this.post();
    if (this.busy() || !p || !this.channels().length) return;
    const at = this.seq;
    this.busy.set(true);
    this.failed.set(null);
    if (!this.unsure) { this.send(p, at); return; }
    // Повтор після невідомої відповіді чи конфлікту: спершу актуальна чернетка.
    this.api.getVeteranPost({ id: p.id }, quiet()).subscribe({
      next: (now) => {
        if (at !== this.seq) return;
        this.post.set(now);
        if (now.status !== 'draft') { this.busy.set(false); this.decided.set(true); this.done.emit(); return; }
        // Текст змінили після перегляду: погодити можна лише те, що людина побачила.
        if (now.version !== p.version) { this.busy.set(false); this.confirming.set(false); this.unsure = false; this.failed.set('conflict'); return; }
        this.send(now, at);
      },
      error: () => { if (at === this.seq) { this.busy.set(false); this.failed.set('approve'); } },
    });
  }

  private send(p: VeteranPostDto, at: number): void {
    this.api.approveVeteranPost({ id: p.id, body: { channels: this.channels(), version: p.version } }, quiet()).subscribe({
      next: () => {
        if (at !== this.seq) return;
        this.busy.set(false); this.confirming.set(false); this.unsure = false;
        this.toast.success(this.i18n.translate('veterans.work.approvePost.done'));
        this.done.emit();
      },
      error: (e: unknown) => {
        if (at !== this.seq) return;
        this.busy.set(false);
        this.unsure = recheck(e);
        // 422 — правило каналів (розсилку вимкнено, забагато одержувачів): текст сервера без персональних даних.
        const detail = e instanceof HttpErrorResponse && e.status === 422 ? (e.error?.detail ?? e.error?.title ?? null) : null;
        if (detail) { this.serverText.set(String(detail)); this.failed.set('server'); } else this.failed.set(status(e) === 409 ? 'conflict' : 'approve');
      },
    });
  }
}
