import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, DestroyRef, ElementRef, OnInit, computed, inject, input, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Router, RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DepartmentDto, HrRequestCardDto, HrRequestsService, OffboardingService, OrgService } from 'api';
import { Observable, firstValueFrom } from 'rxjs';
import { UiButton, UiEmptyState, UiFormField, UiIcon, UiStatusBadge, UiToastService } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { PERMISSIONS } from '../../core/permissions';
import { RealtimeService } from '../../core/realtime/realtime.service';
import { FieldDef, HR_STYLES, OPTION_KEYS, REQUEST_FIELDS, REQUEST_STATUS_TONE, formatMoney, isPayReviewProblem, num, quiet, showProblem } from './hr-requests-common';
import { PayReview } from './pay-review';
import { SalaryCheck } from './salary-check';
import { RequestDialog } from './request-dialog';
import { RequestEventLine } from './request-event-line';
import { ListMemory } from '../../core/list-state';

type Dialog = 'approve' | 'reject' | 'done' | 'cancel' | 'delete';

/**
 * «Запит HR-000123»: шапка зі статусом і строком, суб'єкт і поля форми, файли, стрічка історії, коментарі (внутрішні нотатки бачить лише HR)
 * і дії за роллю: взяти в роботу, погодити / відхилити (ручний рушій), виконано, скасувати, копіювати, перейти до справи звільнення.
 */
@Component({
  selector: 'app-request-card',
  imports: [RouterLink, TranslocoPipe, UiButton, UiEmptyState, UiFormField, UiIcon, UiStatusBadge, KyivDatePipe, PayReview, SalaryCheck, RequestDialog, RequestEventLine],
  template: `
    @if (notFound()) {
      <ui-empty-state icon="info" [title]="'hrRequests.card.notFound' | transloco" [description]="'hrRequests.card.notFoundText' | transloco" data-test="request-not-found">
        <a uiButton routerLink="/hr-requests" [queryParams]="back.params('hr-requests')">{{ 'hrRequests.list.title' | transloco }}</a>
      </ui-empty-state>
    } @else if (card(); as c) {
      <header class="head">
        <div class="grow">
          <div class="crumbs"><a routerLink="/hr-requests" [queryParams]="back.params('hr-requests')">{{ 'hrRequests.list.title' | transloco }}</a> / <span class="ui-mono">{{ c.number }}</span></div>
          <h1 tabindex="-1" data-test="request-title">{{ 'hrRequests.card.title' | transloco: { number: c.number, type: typeName() } }}</h1>
          <p class="sub">
            @if (c.subjectName) { {{ c.subjectName }} · {{ c.positionName }} · }{{ c.departmentName }}
            @if (c.visibility === 'restricted') { · <span class="chip" data-test="restricted-chip"><ui-icon name="shield" [size]="11" /> {{ 'hrRequests.card.restricted' | transloco }}</span> }
          </p>
        </div>
        <ui-status-badge [tone]="tone()" data-test="request-status">{{ 'hrRequests.status.' + c.status | transloco }}</ui-status-badge>
        @if (c.overdue) { <ui-status-badge tone="bad" data-test="request-overdue">{{ 'hrRequests.overdue' | transloco }}</ui-status-badge> }
        @if (c.awaiting !== 'none') { <span class="chip warn" data-test="request-awaiting">{{ 'hrRequests.awaiting.' + c.awaiting | transloco }}</span> }
      </header>

      @if (conflict()) {
        <p class="notice warn" id="request-conflict" role="alert" tabindex="-1" data-test="request-conflict"><ui-icon name="alert" [size]="14" /> {{ 'hrRequests.conflict' | transloco }}</p>
      }
      <div class="actions row" data-test="request-actions" [attr.aria-describedby]="conflict() ? 'request-conflict' : null">
        @if (c.actions.canSubmit) { <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="submit()" data-test="act-submit">{{ 'hrRequests.actions.submit' | transloco }}</button> }
        @if (c.actions.canEdit) { <a uiButton [routerLink]="['/hr-requests', c.id, 'edit']" data-test="act-edit">{{ 'hrRequests.actions.edit' | transloco }}</a> }
        @if (c.actions.canClaim) { <button uiButton [variant]="c.actions.canDecide || c.actions.canDone ? 'secondary' : 'primary'" type="button" [disabled]="busy()" (click)="claim()" data-test="act-claim">{{ 'hrRequests.actions.claim' | transloco }}</button> }
        @if (c.actions.canDecide) {
          <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="dialog.set('approve')" data-test="act-approve">{{ 'hrRequests.actions.approve' | transloco }}</button>
          <button uiButton variant="danger" type="button" [disabled]="busy()" (click)="dialog.set('reject')" data-test="act-reject">{{ 'hrRequests.actions.reject' | transloco }}</button>
        }
        @if (c.actions.canDone) { <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="dialog.set('done')" data-test="act-done">{{ 'hrRequests.actions.done' | transloco }}</button> }
        @if (c.actions.canCopy) { <button uiButton type="button" [disabled]="busy()" (click)="copy()" data-test="act-copy"><ui-icon name="copy" [size]="14" /> {{ 'hrRequests.actions.copy' | transloco }}</button> }
        @if (c.actions.canCancel) { <button uiButton variant="danger" type="button" [disabled]="busy()" (click)="dialog.set('cancel')" data-test="act-cancel">{{ 'hrRequests.actions.cancel' | transloco }}</button> }
        @if (c.actions.canDelete) { <button uiButton variant="danger" type="button" [disabled]="busy()" (click)="dialog.set('delete')" data-test="act-delete">{{ 'hrRequests.actions.delete' | transloco }}</button> }
        @if (exitCaseId(); as ex) { <a uiButton [routerLink]="['/offboarding', ex]" data-test="to-exit-case">{{ 'hrRequests.actions.exitCase' | transloco }}</a> }
      </div>

      @for (w of c.warnings; track w) {
        <p class="notice warn" [attr.data-test]="'warning-' + w"><ui-icon name="alert" [size]="14" /> {{ 'hrRequests.card.warnings.' + w | transloco }}</p>
      }
      <app-pay-review [card]="c" (reviewed)="reviewed($event)" />
      <app-salary-check [card]="c" />
      @if (c.hrEvent; as ev) { <div class="event-line"><app-request-event-line [event]="ev" /></div> }
      @if (c.status === 'in_approval' && c.process.engine === 'bpms') {
        <p class="notice" data-test="bpms-note"><ui-icon name="info" [size]="14" /> {{ 'hrRequests.card.bpms' | transloco: { step: (c.process.status ?? '—') } }}</p>
      }
      @if (c.process.engineChanged) {
        <p class="notice warn" data-test="engine-changed"><ui-icon name="alert" [size]="14" /> {{ 'hrRequests.card.engineChanged' | transloco }}</p>
      }
      @if (c.purged) { <p class="notice" data-test="purged-note"><ui-icon name="info" [size]="14" /> {{ 'hrRequests.card.purged' | transloco }}</p> }
      @if (exitPending()) {
        <p class="notice" data-test="dismissal-hint"><ui-icon name="info" [size]="14" /> {{ 'hrRequests.card.dismissalHint' | transloco }}</p>
      }

      <div class="grid2">
        <section class="card">
          <h2>{{ 'hrRequests.card.details' | transloco }}</h2>
          <dl data-test="details">
            <dt>{{ 'hrRequests.card.initiator' | transloco }}</dt><dd>{{ c.initiatorName ?? '—' }}</dd>
            <dt>{{ 'hrRequests.card.submittedAt' | transloco }}</dt><dd class="ui-mono">{{ c.submittedAt ? (c.submittedAt | kyivDate) : '—' }}</dd>
            <dt>{{ 'hrRequests.card.dueOn' | transloco }}</dt><dd class="ui-mono">{{ c.dueOn ? (c.dueOn | kyivDate) : '—' }}</dd>
            <dt>{{ 'hrRequests.card.engine' | transloco }}</dt><dd>{{ c.process.engine ? ('hrRequests.engine.' + c.process.engine | transloco) : '—' }}</dd>
            <dt>{{ 'hrRequests.card.handler' | transloco }}</dt><dd>{{ c.handlerName ?? c.process.assigneeName ?? '—' }}</dd>
            @if (c.decidedAt) {
              <dt>{{ 'hrRequests.card.decision' | transloco }}</dt>
              <dd data-test="decision">{{ 'hrRequests.outcome.' + (c.outcome ?? 'approved') | transloco }} · {{ c.decidedByName ?? '—' }} · <span class="ui-mono">{{ c.decidedAt | kyivDate }}</span></dd>
              @if (c.decisionComment) { <dt>{{ 'hrRequests.card.decisionComment' | transloco }}</dt><dd data-test="decision-comment">{{ c.decisionComment }}</dd> }
            }
            @if (c.doneAt) {
              <dt>{{ 'hrRequests.card.doneAt' | transloco }}</dt><dd class="ui-mono">{{ c.doneAt | kyivDate }}</dd>
              @if (c.doneNote) { <dt>{{ 'hrRequests.card.doneNote' | transloco }}</dt><dd data-test="done-note">{{ c.doneNote }}</dd> }
            }
            @if (c.cancelledAt) {
              <dt>{{ 'hrRequests.card.cancelledAt' | transloco }}</dt><dd class="ui-mono">{{ c.cancelledAt | kyivDate }}</dd>
              @if (c.cancelReason) { <dt>{{ 'hrRequests.card.cancelReason' | transloco }}</dt><dd>{{ c.cancelReason }}</dd> }
            }
            @if (c.copiedFromId) { <dt>{{ 'hrRequests.card.copiedFrom' | transloco }}</dt><dd><a [routerLink]="['/hr-requests', c.copiedFromId]">{{ 'hrRequests.card.openOriginal' | transloco }}</a></dd> }
          </dl>
        </section>

        <section class="card">
          <h2>{{ 'hrRequests.card.form' | transloco }}</h2>
          <dl data-test="form-values">
            @for (f of shownFields(); track f.key) {
              <dt>{{ 'hrRequests.fields.' + f.key | transloco }}</dt>
              <dd [attr.data-test]="'value-' + f.key">{{ display(f, c.form[f.key]) }}</dd>
            } @empty { <dd class="mute">—</dd> }
          </dl>
        </section>
      </div>

      <div class="grid2 bottom">
        <section class="card" data-test="files-card">
          <h2>{{ 'hrRequests.card.files' | transloco }}</h2>
          <ul class="files">
            @for (f of c.files; track f.fileId) {
              <li data-test="file-row"><ui-icon name="file-text" [size]="14" />
                <a class="grow" href="" (click)="$event.preventDefault(); download(f.fileId, f.name)" data-test="file-link">{{ f.name }}</a>
                <span class="chip">{{ 'hrRequests.fileKind.' + f.kind | transloco }}</span>
                <span class="mute small">{{ size(f.size) }}</span></li>
            } @empty { <li class="mute">{{ 'hrRequests.card.noFiles' | transloco }}</li> }
          </ul>
          @if (c.actions.canAttach) { <input type="file" (change)="upload($any($event.target))" data-test="file-input" /> }
        </section>

        <section class="card" data-test="history-card">
          <h2>{{ 'hrRequests.card.history' | transloco }}</h2>
          <ol class="timeline" data-test="history">
            @for (e of c.history; track e.id) {
              <li><span class="ui-mono when">{{ e.at | kyivDate: true }}</span>
                <span><strong>{{ eventLabel(e.kind) }}</strong>@if (e.actorName) { <span class="mute"> · {{ e.actorName }}</span> }</span></li>
            }
          </ol>
        </section>
      </div>

      <section class="card comments" data-test="comments-card">
        <h2>{{ 'hrRequests.card.comments' | transloco }}</h2>
        <ul class="list" data-test="comments">
          @for (m of c.comments; track m.id) {
            <li [class.internal]="m.internal" data-test="comment">
              <div class="meta"><strong>{{ m.authorName ?? '—' }}</strong>
                <span class="chip" [class.warn]="m.internal">{{ (m.internal ? 'hrRequests.comment.internal' : 'hrRequests.comment.kinds.' + m.kind) | transloco }}</span>
                <span class="ui-mono mute">{{ m.createdAt | kyivDate: true }}</span></div>
              <p>{{ m.body }}</p>
            </li>
          } @empty { <li class="none mute">{{ 'hrRequests.card.noComments' | transloco }}</li> }
        </ul>
        @if (c.actions.canComment) {
          <div class="stack" data-test="comment-form">
            @if (c.actions.canCommentInternal) {
              <ui-form-field #ck [label]="'hrRequests.comment.kind' | transloco">
                <select [id]="ck.controlId" (change)="commentKind.set($any($event.target).value)" data-test="comment-kind">
                  <option value="question">{{ 'hrRequests.comment.kinds.question' | transloco }}</option>
                  <option value="note">{{ 'hrRequests.comment.internal' | transloco }}</option>
                </select>
              </ui-form-field>
              @if (commentKind() === 'note') { <p class="mute small" data-test="internal-hint">{{ 'hrRequests.comment.internalHint' | transloco }}</p> }
            }
            <ui-form-field #cb [label]="'hrRequests.comment.text' | transloco">
              <textarea [id]="cb.controlId" rows="3" maxlength="2000" [value]="commentText()" (input)="commentText.set($any($event.target).value)" data-test="comment-text"></textarea>
            </ui-form-field>
            <div class="row"><button uiButton variant="primary" type="button" [disabled]="busy() || !commentText().trim()" (click)="comment()" data-test="comment-send">{{ 'hrRequests.comment.send' | transloco }}</button></div>
          </div>
        }
      </section>

      @switch (dialog()) {
        @case ('approve') {
          <app-request-dialog [title]="'hrRequests.dialog.approveTitle' | transloco" [label]="'hrRequests.dialog.comment' | transloco" [required]="false"
            [confirmLabel]="'hrRequests.actions.approve' | transloco" (confirmed)="decide(true, $event)" (closed)="dialog.set(null)" />
        }
        @case ('reject') {
          <app-request-dialog [title]="'hrRequests.dialog.rejectTitle' | transloco" [label]="'hrRequests.dialog.rejectComment' | transloco" [danger]="true"
            [confirmLabel]="'hrRequests.actions.reject' | transloco" (confirmed)="decide(false, $event)" (closed)="dialog.set(null)" />
        }
        @case ('done') {
          <app-request-dialog [title]="'hrRequests.dialog.doneTitle' | transloco" [message]="'hrRequests.dialog.doneHint' | transloco" [label]="'hrRequests.dialog.doneNote' | transloco"
            [required]="false" [confirmLabel]="'hrRequests.actions.done' | transloco" (confirmed)="done($event)" (closed)="dialog.set(null)" />
        }
        @case ('cancel') {
          <app-request-dialog [title]="'hrRequests.dialog.cancelTitle' | transloco" [label]="'hrRequests.dialog.cancelReason' | transloco" [required]="c.status === 'approved'"
            [danger]="true" [confirmLabel]="'hrRequests.actions.cancel' | transloco" (confirmed)="cancel($event)" (closed)="dialog.set(null)" />
        }
        @case ('delete') {
          <app-request-dialog [title]="'hrRequests.dialog.deleteTitle' | transloco" [message]="'hrRequests.dialog.deleteText' | transloco" [withText]="false" [danger]="true" [focusCancel]="true"
            [confirmLabel]="'hrRequests.actions.delete' | transloco" (confirmed)="remove()" (closed)="dialog.set(null)" />
        }
      }
    }
  `,
  styles: `${HR_STYLES}
    /* Запас унизу: сповіщення (toast) праворуч унизу не закриває останню картку (історію, коментарі). */
    :host { display: block; padding-bottom: 96px; }
    .head { display: flex; align-items: center; gap: 12px; margin-bottom: 12px; }
    .crumbs { font-size: 12px; color: var(--ui-mute); }
    h1 { font-size: 20px; margin: 2px 0; }
    .sub { margin: 0; color: var(--ui-ink-2); font-size: 13px; }
    .actions { margin-bottom: 12px; }
    .event-line { margin-bottom: 12px; }
    .grid2 { display: grid; grid-template-columns: 1fr 1fr; gap: 16px; align-items: start; margin-bottom: 16px; }
    .files, .timeline, .list { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 8px; }
    .files li { display: flex; gap: 8px; align-items: center; }
    .timeline li { display: grid; grid-template-columns: 150px 1fr; gap: 10px; }
    .when { white-space: nowrap; }
    .list li { border: 1px solid var(--ui-line-2); border-radius: 7px; padding: 8px 12px; }
    .list li.none { border: 0; padding: 0; }
    .list li.internal { background: var(--ui-warn-2); border-color: var(--ui-warn); }
    .list .meta { display: flex; gap: 8px; align-items: center; }
    .list p { margin: 4px 0 0; white-space: pre-wrap; overflow-wrap: anywhere; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RequestCard implements OnInit {
  /** Хлібні крихти повертають у список із тим самим станом (фільтри, довжина) і фокусом на рядку. */
  protected readonly back = inject(ListMemory);
  readonly id = input.required<string>();

  private readonly api = inject(HrRequestsService);
  private readonly org = inject(OrgService);
  private readonly offboarding = inject(OffboardingService);
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly realtime = inject(RealtimeService);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);

  protected readonly card = signal<HrRequestCardDto | null>(null);
  protected readonly notFound = signal(false);
  protected readonly busy = signal(false);
  protected readonly conflict = signal(false);
  protected readonly dialog = signal<Dialog | null>(null);
  protected readonly commentText = signal('');
  protected readonly commentKind = signal('question');
  protected readonly exitCaseId = signal<string | null>(null);
  /** Звільнення погоджено, а справу фоновий процес ще не створив (до хвилини). */
  protected readonly exitPending = signal(false);
  private exitChecks = 0;
  private exitTimer?: ReturnType<typeof setTimeout>;
  private readonly departments = signal<DepartmentDto[]>([]);

  protected readonly fields = computed<readonly FieldDef[]>(() => REQUEST_FIELDS[this.card()?.typeCode ?? ''] ?? []);
  /**
   * Оклад — лише ініціатору (ROLE-FLOWS 3.13.1; Q-210, Q-228). Ознаки «я ініціатор» у картці немає; на сервері лише ініціатор має
   * `canEdit`/`canCopy` (RequestQueries.cs), тому за ними й судимо. Закритий запит без дій оклад не показує нікому.
   */
  protected readonly shownFields = computed<readonly FieldDef[]>(() => {
    const a = this.card()?.actions;
    const initiator = !!a && (a.canEdit || a.canCopy);
    if (initiator) return this.fields();
    // Суму й відсоток доплати сервер віддає лише власнику hradmin.hr-event.pay в області запиту; без них рядків не показуємо.
    const form = (this.card()?.form ?? {}) as Record<string, unknown>;
    return this.fields().filter((f) => f.key !== 'newSalary' && !((f.key === 'amount' || f.key === 'percent') && form[f.key] == null));
  });
  protected readonly tone = computed(() => REQUEST_STATUS_TONE[this.card()?.status ?? ''] ?? 'neutral');
  protected readonly typeName = computed(() => {
    const c = this.card();
    if (!c) return '';
    const key = `hrRequests.types.${c.typeCode}`;
    const text = this.i18n.translate(key);
    return text === key ? c.typeName : text;
  });

  ngOnInit(): void {
    this.destroyRef.onDestroy(() => { this.destroyed = true; clearTimeout(this.exitTimer); });
    if (this.auth.hasPermission(PERMISSIONS.orgRead)) this.org.listDepartments().subscribe((d) => this.departments.set(d));
    this.load();
    this.realtime.inboxChanged$.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(() => this.load());
  }

  private seq = 0;
  private destroyed = false;

  private load(): void {
    const mine = ++this.seq;
    this.api.getHrRequest({ id: this.id() }, quiet()).subscribe({
      next: (c) => { if (mine === this.seq) this.applyCard(c); },
      error: (e) => { if (mine === this.seq && e instanceof HttpErrorResponse && (e.status === 404 || e.status === 403)) this.notFound.set(true); },
    });
  }

  private applyCard(c: HrRequestCardDto): void {
    this.card.set(c);
    this.notFound.set(false);
    if (c.typeCode === 'dismissal' && ['approved', 'done'].includes(c.status) && this.auth.hasPermission(PERMISSIONS.offboardingCaseRead)) {
      this.findExitCase(c.id);
    }
  }

  /** Посилання на справу з'являється само: поки справи немає, перепитуємо кожні 15 с, не довше двох хвилин. */
  private findExitCase(requestId: string): void {
    clearTimeout(this.exitTimer);
    this.offboarding.listExitCases({ requestId, limit: 1 }, quiet()).subscribe({
      next: (p) => {
        const id = p.items[0]?.id ?? null;
        this.exitCaseId.set(id);
        this.exitPending.set(!id);
        if (!id && !this.destroyed && this.exitChecks++ < 8) this.exitTimer = setTimeout(() => this.findExitCase(requestId), 15_000);
      },
      error: () => { this.exitCaseId.set(null); this.exitPending.set(false); },
    });
  }

  /** Завантаження через згенерований сервіс (Blob → тимчасове посилання); доступ і журнал — на бекенді. */
  protected download(fileId: string, name: string): void {
    this.api.downloadHrRequestFile({ id: this.id(), fileId }).subscribe((body) => {
      const url = URL.createObjectURL(body as unknown as Blob);
      const a = document.createElement('a');
      a.href = url;
      a.download = name;
      a.click();
      URL.revokeObjectURL(url);
    });
  }

  protected size(bytes: number | string): string {
    const n = num(bytes);
    return n >= 1048576 ? `${(n / 1048576).toFixed(1).replace('.', ',')} МБ` : `${Math.max(1, Math.round(n / 1024))} КБ`;
  }

  protected eventLabel(kind: string): string {
    const key = `hrRequests.history.kinds.${kind}`;
    const text = this.i18n.translate(key);
    return text === key ? kind : text;
  }

  /** Значення поля форми для показу: сума як `12 345,00 грн`, список і підрозділ — назвою, дата — `DD.MM.YYYY`. */
  protected display(f: FieldDef, v: unknown): string {
    if (v === undefined || v === null || v === '') return '—';
    switch (f.kind) {
      case 'money': return formatMoney(v as number);
      case 'percent': return `${String(v).replace('.', ',')} %`;
      case 'date': { const [y, m, d] = String(v).split('-'); return d ? `${d}.${m}.${y}` : String(v); }
      case 'select': {
        const key = `hrRequests.options.${OPTION_KEYS[f.key] ?? f.key}.${String(v)}`;
        const text = this.i18n.translate(key);
        return text === key ? String(v) : text;
      }
      case 'department': return this.departments().find((d) => d.id === v)?.name ?? '—';
      case 'person': return this.card()?.personNames?.[f.key] || this.i18n.translate('hrRequests.card.personChosen');
      default: return String(v);
    }
  }

  /** Виконує дію й оновлює картку відповіддю; помилку показує interceptor. */
  private async run(call: Observable<HrRequestCardDto>, doneKey?: string): Promise<boolean> {
    if (this.busy()) return false;
    this.busy.set(true);
    try {
      const next = await firstValueFrom(call);
      this.seq++; // повільне читання, що почалось до дії, вже не затре свіжу картку
      this.applyCard(next);
      this.conflict.set(false);
      if (doneKey) this.toast.success(this.i18n.translate(doneKey));
      // Діалог закрито — фокус на заголовку картки (запасна ціль), щоб не губився на <body>.
      setTimeout(() => this.host.nativeElement.querySelector<HTMLElement>('[data-test="request-title"]')?.focus());
      return true;
    } catch (e) {
      await this.onFailure(e);
      return false;
    } finally { this.busy.set(false); this.dialog.set(null); }
  }

  /** 409 — «Запит змінився. Перегляньте актуальний стан» і перечитування картки; решта помилок — toast з ProblemDetails. */
  private async onFailure(e: unknown): Promise<void> {
    if (!(e instanceof HttpErrorResponse)) return;
    if (e.status === 409 && !isPayReviewProblem(e)) {
      this.conflict.set(true);
      this.load();
      setTimeout(() => this.host.nativeElement.querySelector<HTMLElement>('[data-test="request-conflict"]')?.focus());
      return;
    }
    showProblem(this.toast, this.i18n, e);
  }

  /** Перевірку окладу збережено: свіжа картка замінює поточну. */
  protected reviewed(c: HrRequestCardDto): void { this.seq++; this.applyCard(c); }

  protected submit(): void { void this.run(this.api.submitHrRequest({ id: this.id() }, quiet()), 'hrRequests.toast.sent'); }
  protected claim(): void { void this.run(this.api.claimHrRequest({ id: this.id() }, quiet()), 'hrRequests.toast.claimed'); }
  protected decide(approve: boolean, comment: string): void {
    void this.run(this.api.decideHrRequest({ id: this.id(), body: { approve, comment: comment || null } }, quiet()), approve ? 'hrRequests.toast.approved' : 'hrRequests.toast.rejected');
  }
  protected done(note: string): void {
    const fileIds = (this.card()?.files ?? []).filter((f) => f.kind === 'fulfilment').map((f) => f.fileId);
    void this.run(this.api.completeHrRequest({ id: this.id(), body: { note: note || null, fileIds: fileIds.length ? fileIds : null } }, quiet()), 'hrRequests.toast.done');
  }
  protected cancel(reason: string): void { void this.run(this.api.cancelHrRequest({ id: this.id(), body: { reason: reason || null } }, quiet()), 'hrRequests.toast.cancelled'); }

  protected comment(): void {
    const c = this.card();
    if (!c) return;
    const kind = c.actions.canCommentInternal ? this.commentKind() : 'answer';
    void this.run(this.api.commentHrRequest({ id: c.id, body: { kind, body: this.commentText().trim(), internal: kind === 'note' } }), 'hrRequests.toast.commented')
      .then((ok) => { if (ok) this.commentText.set(''); });
  }

  protected async copy(): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    try {
      const draft = await firstValueFrom(this.api.copyHrRequest({ id: this.id() }));
      this.toast.success(this.i18n.translate('hrRequests.toast.copied'));
      void this.router.navigate(['/hr-requests', draft.id, 'edit']);
    } catch { /* interceptor */ } finally { this.busy.set(false); }
  }

  protected async remove(): Promise<void> {
    this.busy.set(true);
    try {
      await firstValueFrom(this.api.deleteHrRequest({ id: this.id() }));
      this.toast.success(this.i18n.translate('hrRequests.toast.deleted'));
      void this.router.navigate(['/hr-requests'], { queryParams: this.back.params('hr-requests') });
    } catch { /* interceptor */ } finally { this.busy.set(false); this.dialog.set(null); }
  }

  protected async upload(input: HTMLInputElement): Promise<void> {
    const file = input.files?.[0];
    if (!file) return;
    await this.run(this.api.uploadHrRequestFile({ id: this.id(), body: { file } }), 'hrRequests.toast.fileAdded');
    input.value = '';
  }
}
