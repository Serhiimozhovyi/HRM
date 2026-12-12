import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, DestroyRef, ElementRef, Injector, afterNextRender, effect, inject, input, output, signal, untracked } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { HrRequestCardDto, HrRequestsService } from 'api';
import { Observable, firstValueFrom } from 'rxjs';
import { UiButton, UiFormField, UiStatusBadge, UiToastService } from 'ui';
import { REQUEST_STATUS_TONE, quiet, showProblem } from '../hr-requests/hr-requests-common';
import { RequestEventLine } from '../hr-requests/request-event-line';
import { RequestSync } from '../hr-requests/request-sync';
import { ManagerInbox } from '../manager/manager-common';
import { InboxRoutes } from './inbox-routes';

type Verb = 'claim' | 'approve' | 'reject' | 'done';

/**
 * Рішення по запиту до HR прямо з панелі головної чи «Вхідних» (F-601): «Узяти в роботу», «Погодити», «Відхилити» (причина обов'язкова),
 * «Виконано» — лише за серверними `actions` (`canClaim`/`canDecide`/`canDone`). Оклад тут не показуємо ніколи (Q-210).
 * Якщо запит змінився (409) — «Запит змінився. Перегляньте актуальний стан» і перечитування. Після дії фокус на результаті.
 */
@Component({
  selector: 'app-hr-request-action',
  imports: [RouterLink, TranslocoPipe, UiButton, UiFormField, UiStatusBadge, RequestEventLine],
  template: `
    @if (gone()) {
      <p class="ui-mute" data-test="hra-gone">{{ 'hrRequests.panel.gone' | transloco }}</p>
    } @else if (card(); as c) {
      <section class="hra" data-test="hra" [attr.aria-labelledby]="'hra-title-' + c.id">
        <h3 [id]="'hra-title-' + c.id" tabindex="-1" data-test="hra-title">{{ 'hrRequests.card.title' | transloco: { number: c.number, type: typeName(c) } }}</h3>
        <dl class="facts" data-test="hra-facts">
          @if (c.subjectName) { <dt>{{ 'hrRequests.panel.subject' | transloco }}</dt><dd>{{ c.subjectName }}@if (c.positionName) { · {{ c.positionName }} }</dd> }
          <dt>{{ 'hrRequests.panel.status' | transloco }}</dt>
          <dd><ui-status-badge [tone]="tone(c)" data-test="hra-status">{{ 'hrRequests.status.' + c.status | transloco }}</ui-status-badge>
            @if (c.awaiting !== 'none') { <span class="chip" data-test="hra-awaiting">{{ 'hrRequests.awaiting.' + c.awaiting | transloco }}</span> }</dd>
          <dt>{{ 'hrRequests.panel.assignment' | transloco }}</dt><dd data-test="hra-assignment">{{ c.handlerName ?? c.process.assigneeName ?? ('hrRequests.panel.unassigned' | transloco) }}</dd>
        </dl>

        @if (c.hrEvent; as ev) { <app-request-event-line [event]="ev" /> }

        @if (result(); as r) {
          <p class="result" role="status" tabindex="-1" data-test="hra-result">{{ r }}</p>
        }
        @if (conflict()) {
          <p class="notice warn" id="hra-conflict" role="alert" tabindex="-1" data-test="hra-conflict">{{ 'hrRequests.conflict' | transloco }}</p>
        }

        @if (c.actions.canClaim || c.actions.canDecide || c.actions.canDone) {
          @if (c.actions.canDecide || c.actions.canDone) {
            <ui-form-field #cf [label]="(c.actions.canDecide ? 'hrRequests.panel.comment' : 'hrRequests.panel.note') | transloco"
                           [hint]="(c.actions.canDecide ? 'hrRequests.panel.commentHint' : '') | transloco"
                           [error]="missing() ? ('hrRequests.panel.reasonRequired' | transloco) : ''">
              <textarea [id]="cf.controlId" rows="3" maxlength="2000" [value]="text()" (input)="text.set($any($event.target).value)"
                        [attr.aria-invalid]="missing() ? 'true' : null" [attr.aria-describedby]="missing() ? cf.controlId + '-error' : (conflict() ? 'hra-conflict' : null)"
                        data-test="hra-text"></textarea>
            </ui-form-field>
          }
          <div class="actions">
            @if (c.actions.canClaim) { <button uiButton type="button" [disabled]="busy()" (click)="run('claim')" data-test="hra-claim">{{ 'hrRequests.actions.claim' | transloco }}</button> }
            @if (c.actions.canDecide) {
              <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="run('approve')" data-test="hra-approve">{{ 'hrRequests.actions.approve' | transloco }}</button>
              <button uiButton variant="danger" type="button" [disabled]="busy()" (click)="run('reject')" data-test="hra-reject">{{ 'hrRequests.actions.reject' | transloco }}</button>
            }
            @if (c.actions.canDone) { <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="run('done')" data-test="hra-done">{{ 'hrRequests.panel.markDone' | transloco }}</button> }
          </div>
        }
        @if (target().state === 'open') {
          <a uiButton variant="ghost" [routerLink]="['/hr-requests', c.id]" data-test="hra-full">{{ 'hrRequests.panel.full' | transloco }}</a>
        }
      </section>
    } @else if (failed()) {
      <p class="ui-mute" role="alert" data-test="hra-error">{{ 'hrRequests.panel.error' | transloco }}
        <button uiButton size="sm" type="button" (click)="load()" data-test="hra-retry">{{ 'home.queue.common.retry' | transloco }}</button></p>
    } @else {
      <div class="skel" aria-hidden="true"><span></span><span></span></div>
    }
  `,
  styles: `
    .hra { display: flex; flex-direction: column; gap: 12px; }
    h3 { font-size: 13px; font-weight: 600; margin: 0; }
    .facts { display: grid; grid-template-columns: 120px 1fr; gap: 6px 12px; margin: 0; font-size: 13px; }
    dt { color: var(--ui-mute); } dd { margin: 0; display: flex; gap: 8px; align-items: center; flex-wrap: wrap; }
    .chip { font-size: 11px; background: var(--ui-bg-3); border-radius: 999px; padding: 1px 8px; }
    .notice { border: 1px solid var(--ui-line); background: var(--ui-bg-2); border-radius: var(--ui-r); padding: 8px 12px; font-size: 13px; margin: 0; }
    .notice.warn { border-color: var(--ui-warn); }
    .result { margin: 0; font-size: 13px; font-weight: 600; color: var(--ui-ink); }
    .actions { display: flex; gap: 8px; flex-wrap: wrap; }
    .skel span { display: block; height: 32px; margin-bottom: 8px; background: var(--ui-bg-2); border-radius: var(--ui-r); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class HrRequestAction {
  readonly requestId = input.required<string>();
  /** Стан запиту змінився (дія виконана чи 409): черга й «Вхідні» перечитуються, панель лишається на результаті. */
  readonly changed = output<void>();
  /** Дія триває: черга не дає перейти до іншого пункту, поки відповідь не прийшла. */
  readonly busyChange = output<boolean>();

  private readonly api = inject(HrRequestsService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly counter = inject(ManagerInbox);
  private readonly routes = inject(InboxRoutes);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly injector = inject(Injector);
  private readonly sync = inject(RequestSync);
  private readonly destroyRef = inject(DestroyRef);

  protected readonly card = signal<HrRequestCardDto | null>(null);
  protected readonly failed = signal(false);
  protected readonly gone = signal(false);
  protected readonly busy = signal(false);
  protected readonly missing = signal(false);
  protected readonly conflict = signal(false);
  protected readonly result = signal<string | null>(null);
  protected readonly text = signal('');
  private seq = 0;

  constructor() {
    // Панель перейшла до іншого запиту: коментар, результат і помилки попереднього не переносимо.
    effect(() => {
      this.requestId();
      untracked(() => { this.card.set(null); this.text.set(''); this.result.set(null); this.conflict.set(false); this.missing.set(false); this.load(); });
    });
    // J-6: подію цього запиту змінено (закрито) в кадровій події — перечитуємо запит і «Вхідні», не чіпаючи введеного тексту.
    this.sync.changed$.pipe(takeUntilDestroyed(this.destroyRef)).subscribe((id) => {
      if (id !== this.requestId()) return;
      this.load();
      void this.counter.refresh();
      this.changed.emit();
    });
  }

  protected target() { return this.routes.resolve(`/hr-requests/${this.requestId()}`); }
  protected tone(c: HrRequestCardDto) { return REQUEST_STATUS_TONE[c.status] ?? 'neutral'; }
  protected typeName(c: HrRequestCardDto): string {
    const key = `hrRequests.types.${c.typeCode}`;
    const t = this.i18n.translate(key);
    return t === key ? c.typeName : t;
  }

  protected load(id: string = this.requestId()): void {
    const mine = ++this.seq;
    this.failed.set(false);
    this.api.getHrRequest({ id }, quiet()).subscribe({
      next: (c) => { if (mine === this.seq && id === this.requestId()) { this.card.set(c); this.gone.set(false); } },
      error: (e: unknown) => {
        if (mine !== this.seq) return;
        const s = e instanceof HttpErrorResponse ? e.status : 0;
        if (s === 404 || s === 403) this.gone.set(true); else this.failed.set(true);
      },
    });
  }

  protected async run(verb: Verb): Promise<void> {
    const c = this.card();
    if (!c || this.busy()) return;
    const note = this.text().trim();
    if (verb === 'reject' && !note) { this.missing.set(true); return; }
    this.missing.set(false);
    this.setBusy(true);
    const id = c.id;
    // Панель могла перейти до іншого запиту, поки дія виконувалась: відповідь чужого запиту в неї не потрапляє.
    const stale = () => this.requestId() !== id;
    let call: Observable<HrRequestCardDto>;
    switch (verb) {
      case 'claim': call = this.api.claimHrRequest({ id }, quiet()); break;
      case 'approve': call = this.api.decideHrRequest({ id, body: { approve: true, comment: note || null } }, quiet()); break;
      case 'reject': call = this.api.decideHrRequest({ id, body: { approve: false, comment: note } }, quiet()); break;
      default: {
        const fileIds = c.files.filter((f) => f.kind === 'fulfilment').map((f) => f.fileId);
        call = this.api.completeHrRequest({ id, body: { note: note || null, fileIds: fileIds.length ? fileIds : null } }, quiet());
      }
    }
    try {
      const next = await firstValueFrom(call);
      if (stale()) { void this.counter.refresh(); this.changed.emit(); return; }
      this.card.set(next);
      this.conflict.set(false);
      this.text.set('');
      const label = this.i18n.translate(`hrRequests.panel.result.${verb}`);
      this.result.set(label);
      this.toast.success(this.i18n.translate(`hrRequests.toast.${verb === 'claim' ? 'claimed' : verb === 'approve' ? 'approved' : verb === 'reject' ? 'rejected' : 'done'}`));
      void this.counter.refresh();
      this.changed.emit();
      this.focus('[data-test="hra-result"]');
    } catch (e) {
      if (e instanceof HttpErrorResponse && e.status === 409) {
        // Запит уже взяв чи вирішив інший: перечитуємо саме запит дії й лічильники, текст користувача лишається.
        void this.counter.refresh();
        this.changed.emit();
        if (!stale()) {
          this.conflict.set(true);
          this.result.set(null);
          this.load(id);
          this.focus('[data-test="hra-conflict"]');
        }
      } else showProblem(this.toast, this.i18n, e);
    } finally { this.setBusy(false); }
  }

  private setBusy(v: boolean): void { this.busy.set(v); this.busyChange.emit(v); }

  /** Фокус на результаті дії або повідомленні про зміну; якщо його немає — на заголовку панелі (запасна ціль). */
  private focus(sel: string): void {
    afterNextRender(() => {
      const el = this.host.nativeElement;
      (el.querySelector<HTMLElement>(sel) ?? el.querySelector<HTMLElement>('[data-test="hra-title"]'))?.focus();
    }, { injector: this.injector });
  }
}
