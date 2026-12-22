import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { AccessLogDto, ConsultationDto, PsychologyService, TopicDto } from 'api';
import { UiButton, UiDialog, UiEmptyState, UiFormField, UiPageHeader, UiStatusBadge, UiToastService } from 'ui';
import { HasPermissionDirective } from '../../core/auth/has-permission.directive';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { PERMISSIONS } from '../../core/permissions';
import { AuthService } from '../../core/auth/auth.service';
import { CONSULTATION_TONE, FORMATS, PSYCH_STYLES, VETERAN_STAGES, isUnavailable, num, trimOrNull } from './psych-common';
import { PsychUnavailable } from './psych-unavailable';

const MIN_REASON = 10;
const AUTOSAVE_MS = 3000;
/** Ліміт тем на картку (Q-312); сервер перевіряє так само. */
const MAX_TOPICS = 5;

/**
 * Картка консультації (екран 02): дані працівника з Org (позначка «1С») або введені вручну, тип, тематика, етап ветерана, тривалість.
 * Нотатки й опис запиту вантажаться окремо кнопкою (кожне завантаження — запис у журналі доступу); чужі нотатки — лише головному з причиною.
 * Нотатки лишаються тільки в пам'яті компонента й зберігаються тільки на сервері.
 */
@Component({
  selector: 'app-consultation-card',
  imports: [TranslocoPipe, UiEmptyState, UiPageHeader, UiButton, UiFormField, UiStatusBadge, UiDialog, KyivDatePipe, RouterLink, HasPermissionDirective, PsychUnavailable],
  template: `
    @if (unavailable()) {
      <app-psych-unavailable />
    } @else if (denied()) {
      <ui-empty-state icon="shield" [title]="'peek.unavailable' | transloco" data-test="record-unavailable" />
    } @else if (c(); as c) {
      <ui-page-header [title]="c.client.fullName ?? ('psych.card.nameHidden' | transloco: { code: c.client.code })" [subtitle]="(c.heldOn | kyivDate) + ' · ' + ('psych.format.' + c.format | transloco)" [crumbs]="'psych.consultations.title' | transloco">
        <ui-status-badge [tone]="tone(c.status)" data-test="card-status">{{ 'psych.consultationStatus.' + c.status | transloco }}</ui-status-badge>
        <a uiButton [routerLink]="['/psych/clients', c.client.id]" data-test="to-client">{{ 'psych.card.history' | transloco }}</a>
        @if (c.isMine && c.status === 'draft') {
          <button uiButton variant="primary" type="button" (click)="finalize()" data-test="finalize">{{ 'psych.card.finalize' | transloco }}</button>
        }
      </ui-page-header>

      <div class="grid2">
        <div class="stack">
          <section class="card" data-test="client-data">
            <h2>{{ 'psych.card.client' | transloco }} @if (c.client.source === '1c') { <span class="chip" data-test="source-1c">{{ 'psych.card.source1c' | transloco }}</span> }</h2>
            <dl>
              <dt>{{ 'psych.new.fullName' | transloco }}</dt><dd>{{ c.client.fullName ?? ('psych.card.nameHidden' | transloco: { code: c.client.code }) }}</dd>
              <dt>{{ 'psych.new.enterprise' | transloco }}</dt><dd>{{ c.client.enterprise || '—' }}</dd>
              <dt>{{ 'psych.card.department' | transloco }}</dt><dd>{{ c.client.department || '—' }}</dd>
              <dt>{{ 'psych.new.position' | transloco }}</dt><dd>{{ c.client.position || '—' }}</dd>
              <dt>{{ 'psych.card.psychologist' | transloco }}</dt><dd>{{ c.staffName }}</dd>
            </dl>
          </section>

          <section class="card" data-test="meta">
            <h2>{{ 'psych.card.details' | transloco }}</h2>
            <div class="row">
              <ui-form-field #fm [label]="'psych.card.format' | transloco">
                <select [id]="fm.controlId" [disabled]="!editable()" (change)="format.set($any($event.target).value)" data-test="meta-format">
                  @for (f of formats; track f) { <option [value]="f" [selected]="format() === f">{{ 'psych.format.' + f | transloco }}</option> }
                </select>
              </ui-form-field>
              <ui-form-field #vt [label]="'psych.card.visitType' | transloco">
                <select [id]="vt.controlId" [disabled]="!editable()" (change)="visitType.set($any($event.target).value)" data-test="meta-visit">
                  @for (v of ['primary', 'repeat']; track v) { <option [value]="v" [selected]="visitType() === v">{{ 'psych.visitType.' + v | transloco }}</option> }
                </select>
              </ui-form-field>
              <ui-form-field #ct [label]="'psych.card.category' | transloco">
                <select [id]="ct.controlId" [disabled]="!editable()" (change)="category.set($any($event.target).value)" data-test="meta-category">
                  @for (v of ['employee', 'veteran']; track v) { <option [value]="v" [selected]="category() === v">{{ 'psych.category.' + v | transloco }}</option> }
                </select>
              </ui-form-field>
            </div>
            <div class="row">
              @if (category() === 'veteran') {
                <ui-form-field #st [label]="'psych.card.stage' | transloco">
                  <select [id]="st.controlId" [disabled]="!editable()" (change)="stage.set($any($event.target).value)" data-test="meta-stage">
                    <option value="">—</option>
                    @for (s of stages; track s) { <option [value]="s" [selected]="stage() === s">{{ 'psych.stage.' + s | transloco }}</option> }
                  </select>
                </ui-form-field>
              }
              <ui-form-field #du [label]="'psych.card.duration' | transloco">
                <input [id]="du.controlId" type="number" min="1" max="600" [disabled]="!editable()" [value]="duration()" (input)="duration.set($any($event.target).value)" data-test="meta-duration" />
              </ui-form-field>
            </div>
            @if (editable()) {
              <fieldset class="topics" data-test="meta-topics">
                <legend>{{ 'psych.card.topics' | transloco }}</legend>
                <p class="ui-mute small" data-test="topics-hint">{{ 'psych.card.topicsHint' | transloco: { max: maxTopics, count: selected().length } }}</p>
                @for (t of topicOptions(); track t.code) {
                  <label class="topic small"><input type="checkbox" [checked]="selected().includes(t.code)" [disabled]="selected().length >= maxTopics && !selected().includes(t.code)"
                    (change)="toggleTopic(t.code, $any($event.target).checked)" [attr.data-test]="'topic-' + t.code" />
                    <span>{{ t.title }} @if (!t.active) { <span class="ui-mute">({{ 'psych.card.topicInactive' | transloco }})</span> }</span></label>
                }
              </fieldset>
            } @else {
              <div><h3>{{ 'psych.card.topics' | transloco }}</h3>
                <div class="row" data-test="topics-readonly">@for (t of selected(); track t) { <span class="chip">{{ topicTitle(t) }}</span> } @empty { — }</div></div>
            }
            @if (editable()) {
              @if (topicsMissing()) { <p class="small" role="alert" data-test="topics-missing">{{ 'psych.card.topicsMissing' | transloco }}</p> }
              <div class="row"><button uiButton type="button" [disabled]="topicsMissing()" (click)="saveMeta()" data-test="save-meta">{{ 'app.save' | transloco }}</button></div>
            }
          </section>

          <section class="card" data-test="notes-card">
            <h2>{{ 'psych.card.notes' | transloco }}</h2>
            @if (!notesLoaded()) {
              @if (c.isMine) {
                <p class="ui-mute">{{ 'psych.card.notesHidden' | transloco }}</p>
                <div class="row"><button uiButton type="button" (click)="showNotes()" data-test="show-notes">{{ 'psych.card.showNotes' | transloco }}</button></div>
              } @else {
                <p class="ui-mute">{{ 'psych.card.notesForeign' | transloco }}</p>
                <div class="row" *hasPermission="perms.psychStaffManage">
                  <button uiButton type="button" (click)="reasonOpen.set(true)" data-test="show-foreign-notes">{{ 'psych.card.showForeignNotes' | transloco }}</button>
                </div>
              }
            } @else {
              @if (request()) {
                <div><h3>{{ 'psych.card.request' | transloco }}</h3><p data-test="request-text" class="pre">{{ request() }}</p></div>
              }
              <ui-form-field #nt [label]="'psych.card.notesField' | transloco" [hint]="c.isMine ? ('psych.card.notesHint' | transloco) : ('psych.card.notesReadonly' | transloco)">
                <textarea [id]="nt.controlId" [readOnly]="!c.isMine" maxlength="20000" [value]="notes()" (input)="onNotes($any($event.target).value)" data-test="notes"></textarea>
              </ui-form-field>
              <div class="row">
                @if (c.isMine) {
                  <button uiButton type="button" [disabled]="!dirty()" (click)="saveNotes()" data-test="save-notes">{{ 'psych.card.saveNotes' | transloco }}</button>
                }
                <span class="ui-mute small" data-test="notes-state">{{ (dirty() ? 'psych.card.notesDirty' : 'psych.card.notesSaved') | transloco }}</span>
                <button uiButton variant="ghost" size="sm" type="button" (click)="hideNotes()" data-test="hide-notes">{{ 'psych.card.hideNotes' | transloco }}</button>
              </div>
            }
          </section>
        </div>

        <div class="stack">
          <section class="card" data-test="viewers">
            <h2>{{ 'psych.card.viewers' | transloco }}</h2>
            <p class="ui-mute small">{{ 'psych.card.viewersHint' | transloco }}</p>
            <div class="row">@for (v of viewers(); track v) { <span class="chip">{{ v }}</span> }</div>
          </section>
          <section class="card" data-test="card-log">
            <h2>{{ 'psych.card.log' | transloco }}</h2>
            <ul class="list">
              @for (l of log(); track l.id) {
                <li data-test="log-row"><span class="grow">{{ 'psych.action.' + l.action | transloco }} · {{ 'psych.staffKind.' + l.staffKind | transloco }}
                  @if (l.reason) { <br /><span class="ui-mute small">{{ l.reason }}</span> }</span>
                  <span class="ui-mute small">{{ l.occurredAt | kyivDate: true }}</span></li>
              } @empty { <li class="ui-mute">{{ 'psych.log.empty' | transloco }}</li> }
            </ul>
          </section>
        </div>
      </div>
    }

    @if (reasonOpen()) {
      <ui-dialog [title]="'psych.card.reasonTitle' | transloco" [closeLabel]="'app.close' | transloco" (closed)="reasonOpen.set(false)">
        <p class="ui-mute">{{ 'psych.card.reasonText' | transloco }}</p>
        <ui-form-field #rs [label]="'psych.card.reason' | transloco" [hint]="'psych.card.reasonHint' | transloco: { min: minReason }">
          <textarea [id]="rs.controlId" (input)="reason.set($any($event.target).value)" data-test="reason"></textarea>
        </ui-form-field>
        <ng-container uiDialogActions>
          <button uiButton type="button" (click)="reasonOpen.set(false)">{{ 'app.cancel' | transloco }}</button>
          <button uiButton variant="primary" type="button" [disabled]="reason().trim().length < minReason" (click)="showForeign()" data-test="reason-confirm">{{ 'psych.card.reasonConfirm' | transloco }}</button>
        </ng-container>
      </ui-dialog>
    }
  `,
  styles: `${PSYCH_STYLES} .pre { white-space: pre-wrap; }
    .topic { display: grid; grid-template-columns: auto 1fr; align-items: start; gap: 8px; } .topic input { margin: 2px 0 0; }
    .topics { border: 0; padding: 0; margin: 0; display: grid; grid-template-columns: 1fr 1fr; gap: 6px 16px; }
    .topics legend { padding: 0; font-weight: 600; } .topics p { grid-column: 1 / -1; margin: 0; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ConsultationCard implements OnInit {
  private readonly api = inject(PsychologyService);
  private readonly route = inject(ActivatedRoute);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly destroyRef = inject(DestroyRef);
  protected readonly auth = inject(AuthService);

  protected readonly perms = PERMISSIONS;
  protected readonly formats = FORMATS;
  protected readonly stages = VETERAN_STAGES;
  protected readonly minReason = MIN_REASON;
  protected readonly tone = (s: string) => CONSULTATION_TONE[s] ?? 'neutral';

  private id = '';
  protected readonly c = signal<ConsultationDto | null>(null);
  protected readonly viewers = signal<string[]>([]);
  protected readonly log = signal<AccessLogDto[]>([]);
  protected readonly topics = signal<TopicDto[]>([]);
  protected readonly unavailable = signal(false);
  protected readonly denied = signal(false);

  protected readonly format = signal('in_person');
  protected readonly visitType = signal('primary');
  protected readonly category = signal('employee');
  protected readonly selected = signal<string[]>([]);
  protected readonly maxTopics = MAX_TOPICS;
  /** Активні теми класифікатора й ті неактивні, що вже збережені в картці. */
  protected readonly topicOptions = computed(() => this.topics().filter((t) => t.active || (this.c()?.topicCodes ?? []).includes(t.code)));
  /** Теми вже були, а тепер знято всі: сервер вимагає щонайменше одну. */
  protected readonly topicsMissing = computed(() => this.selected().length === 0 && (this.c()?.topicCodes ?? []).length > 0);
  protected readonly stage = signal('');
  protected readonly duration = signal('');
  protected readonly editable = computed(() => (this.c()?.status === 'draft') && !!this.c()?.isMine);

  protected readonly notesLoaded = signal(false);
  protected readonly notes = signal('');
  protected readonly request = signal<string | null>(null);
  protected readonly dirty = signal(false);
  protected readonly reasonOpen = signal(false);
  protected readonly reason = signal('');
  private timer: ReturnType<typeof setTimeout> | null = null;

  constructor() {
    this.destroyRef.onDestroy(() => {
      if (this.timer) clearTimeout(this.timer);
      if (this.dirty() && this.c()?.isMine) this.flush();
      // Нотатки не лишаються в пам'яті після виходу з картки.
      this.notes.set('');
      this.request.set(null);
    });
  }

  ngOnInit(): void {
    this.id = this.route.snapshot.paramMap.get('id') ?? '';
    this.api.listPsychTopics().subscribe({ next: (t) => this.topics.set(t), error: () => undefined });
    this.reload();
    this.loadLog();
  }

  private reload(keepForm = false): void {
    this.api.getPsychConsultation({ id: this.id }).subscribe({
      next: (r) => { if (keepForm) this.c.set(r.consultation); else this.apply(r.consultation); this.viewers.set(r.viewers); },
      error: (e) => {
        this.unavailable.set(isUnavailable(e));
        // Чужа консультація чи вибулий запис (F-106/2): «Запис недоступний», без даних і без запиту імені.
        this.denied.set(e instanceof HttpErrorResponse && (e.status === 403 || e.status === 404));
      },
    });
  }

  private loadLog(): void {
    this.api.listPsychAccessLog({ entityId: this.id }).subscribe({ next: (l) => this.log.set(l), error: () => undefined });
  }

  private apply(c: ConsultationDto): void {
    this.c.set(c);
    this.format.set(c.format); this.visitType.set(c.visitType); this.category.set(c.category);
    this.selected.set([...c.topicCodes]); this.stage.set(c.veteranStage ?? '');
    this.duration.set(c.durationMin == null ? '' : String(num(c.durationMin)));
  }

  protected toggleTopic(code: string, on: boolean): void {
    this.selected.update((list) => (on ? [...list.filter((x) => x !== code), code] : list.filter((x) => x !== code)));
  }

  protected topicTitle(code: string): string { return this.topics().find((t) => t.code === code)?.title ?? code; }

  protected saveMeta(): void {
    const c = this.c();
    if (!c) return;
    const duration = this.duration().trim();
    this.api.updatePsychConsultation({
      id: c.id,
      body: {
        version: c.version, format: this.format(), visitType: this.visitType(), category: this.category(), topicCode: null, topicCodes: this.selected().length ? this.selected() : null,
        veteranStage: this.category() === 'veteran' ? trimOrNull(this.stage()) : null, durationMin: duration ? Number(duration) : null, startsAt: null,
      },
    }).subscribe({ next: (r) => { this.apply(r); this.toast.success(this.i18n.translate('psych.card.saved')); this.loadLog(); }, error: () => this.reload() });
  }

  protected finalize(): void {
    this.flushIfDirty(() =>
      this.api.finalizePsychConsultation({ id: this.id }).subscribe({
        next: (r) => { this.apply(r); this.toast.success(this.i18n.translate('psych.card.finalized')); this.loadLog(); },
      }));
  }

  private flushIfDirty(next: () => void): void {
    if (!this.dirty()) { next(); return; }
    this.api.setPsychConsultationNotes({ id: this.id, body: { notes: trimOrNull(this.notes()), version: null } }).subscribe({
      next: () => { this.dirty.set(false); next(); },
    });
  }

  protected showNotes(): void { this.loadNotes(undefined); }

  protected showForeign(): void {
    const reason = this.reason().trim();
    this.reasonOpen.set(false);
    this.loadNotes(reason);
  }

  private loadNotes(reason: string | undefined): void {
    // POST з тілом: причина перегляду чужих нотаток не потрапляє в URL (журнали проксі, історія).
    this.api.readPsychConsultationNotes({ id: this.id, body: { reason: reason ?? null } }).subscribe({
      next: (n) => { this.notes.set(n.notes ?? ''); this.request.set(n.request); this.notesLoaded.set(true); this.dirty.set(false); this.reason.set(''); this.loadLog(); },
    });
  }

  protected hideNotes(): void {
    this.flushIfDirty(() => { this.notesLoaded.set(false); this.notes.set(''); this.request.set(null); });
  }

  protected onNotes(value: string): void {
    this.notes.set(value);
    this.dirty.set(true);
    if (this.timer) clearTimeout(this.timer);
    this.timer = setTimeout(() => this.saveNotes(), AUTOSAVE_MS);
  }

  protected saveNotes(): void {
    if (!this.dirty() || !this.c()?.isMine) return;
    if (this.timer) clearTimeout(this.timer);
    const value = this.notes();
    this.api.setPsychConsultationNotes({ id: this.id, body: { notes: trimOrNull(value), version: null } }).subscribe({
      next: () => { if (this.notes() === value) this.dirty.set(false); this.reload(true); },
    });
  }

  private flush(): void {
    this.api.setPsychConsultationNotes({ id: this.id, body: { notes: trimOrNull(this.notes()), version: null } }).subscribe();
  }
}
