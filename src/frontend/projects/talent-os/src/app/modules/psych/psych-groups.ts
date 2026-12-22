import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnDestroy, OnInit, computed, inject, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { EmployeeHitDto, GroupEventDto, PsychEnterpriseDto, GroupEventRequest, GroupParticipantDto, PsychologyService, TeamMemberDto } from 'api';
import { Subject, Subscription, catchError, debounceTime, distinctUntilChanged, of, switchMap } from 'rxjs';
import { UiButton, UiCell, UiColumn, UiDataTable, UiDialog, UiDrawer, UiEmptyState, UiFormField, UiPageHeader, UiStatusBadge, UiToastService, UiDateInput } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { PSYCH_STYLES, isUnavailable, kyivHm, kyivInstant, kyivToday, kyivYmd, num, trimOrNull } from './psych-common';
import { GroupFeedbackResults } from './group-feedback-results';
import { PsychUnavailable } from './psych-unavailable';

export const GROUP_KINDS = ['bst_group', 'training', 'webinar', 'lecture', 'support_group'] as const;
export const GROUP_FORMATS = ['in_person', 'online'] as const;
type Tab = 'upcoming' | 'past' | 'cancelled';
type PanelTab = 'card' | 'participants' | 'summary' | 'feedback';

const STATUS_TONE: Record<string, 'neutral' | 'accent' | 'ok' | 'warn'> = { draft: 'warn', announced: 'accent', held: 'ok', cancelled: 'neutral' };

/** Поля форми картки (рядки — як у полях вводу; дата й час — за Києвом). */
interface GroupForm {
  kind: string; title: string; description: string; goal: string; hostMode: 'staff' | 'external'; hostStaffId: string; hostExternal: string;
  date: string; start: string; end: string; format: string; location: string; meetingLink: string; capacity: string;
  /** Самозапис працівників (PR 3): аудиторія — порожньо = усі; закриття реєстрації — дата й час за Києвом, порожньо = до початку. */
  selfRegistration: boolean; audience: string[]; closesDate: string; closesTime: string;
}

/**
 * «Заходи» психолога (TDD «Психологія, зріз 3», PR 1): список майбутніх / проведених / скасованих, бічна панель 640 px з карткою,
 * створення й зміна, анонс, скасування з причиною. Вкладка «Учасники» — лише ведучому (для зовнішнього — автору) і головному
 * (`canSeeParticipants`; бекенд однаково відповідає 404 іншим).
 */
@Component({
  selector: 'app-psych-groups',
  imports: [UiDateInput, TranslocoPipe, UiPageHeader, UiButton, UiDataTable, UiCell, UiStatusBadge, UiDialog, UiDrawer, UiEmptyState, UiFormField, KyivDatePipe, PsychUnavailable, GroupFeedbackResults],
  template: `
    <ui-page-header [title]="'psych.groups.title' | transloco" [subtitle]="'psych.groups.subtitle' | transloco">
      <button uiButton variant="primary" type="button" (click)="openForm(null)" data-test="group-new">{{ 'psych.groups.new' | transloco }}</button>
    </ui-page-header>
    @if (unavailable()) {
      <app-psych-unavailable />
    } @else if (off()) {
      <ui-empty-state icon="info" [title]="'psych.groups.off' | transloco" data-test="groups-off" />
    } @else {
      <div class="row tabs" role="tablist">
        @for (t of tabs; track t) {
          <button uiButton size="sm" type="button" role="tab" [attr.aria-selected]="tab() === t" [variant]="tab() === t ? 'primary' : 'secondary'"
                  (click)="tab.set(t)" [attr.data-test]="'groups-tab-' + t">{{ 'psych.groups.tab.' + t | transloco }}</button>
        }
      </div>
      <ui-data-table [columns]="columns" [rows]="visible()" [caption]="'psych.groups.title' | transloco"
                     [emptyTitle]="'psych.groups.empty' | transloco">
        <ng-template uiCell="startsAt" let-r>{{ r.startsAt | kyivDate }} {{ hm(r.startsAt) }}</ng-template>
        <ng-template uiCell="kind" let-r>{{ 'psych.groups.kind.' + r.kind | transloco }}</ng-template>
        <ng-template uiCell="title" let-r><button type="button" class="link" (click)="open(r)" data-test="group-row">{{ r.title }}</button></ng-template>
        <ng-template uiCell="host" let-r>{{ r.hostName ?? r.hostExternal }}</ng-template>
        <ng-template uiCell="seats" let-r>{{ seats(r) }}</ng-template>
        <ng-template uiCell="status" let-r><ui-status-badge [tone]="tone(r.status)">{{ 'psych.groups.status.' + r.status | transloco }}</ui-status-badge></ng-template>
      </ui-data-table>
    }

    @if (current(); as g) {
      <ui-drawer [title]="g.title" [subtitle]="('psych.groups.kind.' + g.kind | transloco) + ' · ' + (g.startsAt | kyivDate) + ' ' + hm(g.startsAt)"
                 [closeLabel]="'app.close' | transloco" (closed)="close()">
        <div class="row" role="tablist">
          <button uiButton size="sm" type="button" role="tab" [variant]="panelTab() === 'card' ? 'primary' : 'secondary'" (click)="panelTab.set('card')">{{ 'psych.groups.panel.card' | transloco }}</button>
          @if (g.canSeeParticipants) {
            <button uiButton size="sm" type="button" role="tab" [variant]="panelTab() === 'participants' ? 'primary' : 'secondary'" (click)="showParticipants(g)"
                    data-test="tab-participants">{{ 'psych.groups.panel.participants' | transloco }}</button>
            @if (g.status !== 'cancelled') {
              <button uiButton size="sm" type="button" role="tab" [variant]="panelTab() === 'summary' ? 'primary' : 'secondary'" (click)="showSummary(g)"
                      data-test="tab-summary">{{ 'psych.groups.panel.summary' | transloco }}</button>
            }
            @if (g.status === 'held') {
              <button uiButton size="sm" type="button" role="tab" [variant]="panelTab() === 'feedback' ? 'primary' : 'secondary'" (click)="panelTab.set('feedback')"
                      data-test="tab-feedback">{{ 'psych.groups.panel.feedback' | transloco }}</button>
            }
          }
        </div>
        @if (panelTab() === 'card') {
          <dl class="card" data-test="group-card">
            <dt>{{ 'psych.groups.field.status' | transloco }}</dt><dd><ui-status-badge [tone]="tone(g.status)">{{ 'psych.groups.status.' + g.status | transloco }}</ui-status-badge></dd>
            <dt>{{ 'psych.groups.field.time' | transloco }}</dt><dd>{{ g.startsAt | kyivDate }} {{ hm(g.startsAt) }}–{{ hm(g.endsAt) }}</dd>
            <dt>{{ 'psych.groups.field.host' | transloco }}</dt><dd>{{ g.hostName ?? g.hostExternal }}</dd>
            <dt>{{ 'psych.groups.field.format' | transloco }}</dt><dd>{{ 'psych.format.' + g.format | transloco }}</dd>
            @if (g.location) { <dt>{{ 'psych.groups.field.location' | transloco }}</dt><dd>{{ g.location }}</dd> }
            @if (g.meetingLink) { <dt>{{ 'psych.groups.field.meetingLink' | transloco }}</dt><dd>{{ g.meetingLink }}</dd> }
            <dt>{{ 'psych.groups.field.seats' | transloco }}</dt><dd>{{ seats(g) }}</dd>
            @if (g.goal) { <dt>{{ 'psych.groups.field.goal' | transloco }}</dt><dd>{{ g.goal }}</dd> }
            @if (g.description) { <dt>{{ 'psych.groups.field.description' | transloco }}</dt><dd>{{ g.description }}</dd> }
            @if (g.cancelledReason) { <dt>{{ 'psych.groups.field.cancelledReason' | transloco }}</dt><dd data-test="cancel-reason">{{ g.cancelledReason }}</dd> }
          </dl>
        } @else if (panelTab() === 'feedback') {
          <app-group-feedback-results [event]="g" />
        } @else if (panelTab() === 'summary') {
          <section class="stack" data-test="summary">
            @if (!started(g)) {
              <p class="ui-mute" data-test="summary-not-started">{{ 'psych.groups.summary.notStarted' | transloco }}</p>
            } @else {
              <ul class="list">
                @for (p of marked(); track p.id) {
                  <li data-test="attendance-row">
                    <span class="grow">{{ p.name }}</span>
                    <label class="small"><input type="radio" [name]="'att-' + p.id" [checked]="p.attended === true" (change)="mark(p.id, true)" data-test="att-yes" />
                      {{ 'psych.groups.summary.attended' | transloco }}</label>
                    <label class="small"><input type="radio" [name]="'att-' + p.id" [checked]="p.attended === false" (change)="mark(p.id, false)" data-test="att-no" />
                      {{ 'psych.groups.summary.noShow' | transloco }}</label>
                  </li>
                } @empty {
                  <li class="ui-mute">{{ 'psych.groups.summary.noList' | transloco }}</li>
                }
              </ul>
              <ui-form-field #hc [label]="'psych.groups.summary.heldCount' | transloco" [hint]="'psych.groups.summary.heldCountHint' | transloco">
                <input [id]="hc.controlId" type="number" min="0" [value]="heldCount()" (input)="heldCount.set($any($event.target).value)" data-test="held-count" />
              </ui-form-field>
              <ui-form-field #sn [label]="'psych.groups.summary.note' | transloco" [hint]="'psych.groups.summary.noteHint' | transloco">
                <textarea [id]="sn.controlId" maxlength="4000" [value]="summary()" (input)="summary.set($any($event.target).value)" data-test="summary-note"></textarea>
              </ui-form-field>
              <div class="row">
                <button uiButton variant="primary" size="sm" type="button" (click)="saveAttendance(g)" data-test="attendance-save">
                  {{ 'psych.groups.summary.save' | transloco }}</button>
              </div>
            }
          </section>
        } @else {
          <section class="stack" data-test="participants">
            @if (open_(g)) {
              <div class="card">
                <ui-form-field #q [label]="'psych.groups.participants.search' | transloco" [hint]="'psych.groups.participants.searchHint' | transloco">
                  <input [id]="q.controlId" type="search" autocomplete="off" (input)="query.next($any($event.target).value)" data-test="participant-search" />
                </ui-form-field>
                @for (h of hits(); track h.personId) {
                  <button type="button" class="hit" [class.on]="picked()?.personId === h.personId" (click)="picked.set(h)" data-test="participant-hit">
                    <strong>{{ h.fullName }}</strong> <span class="ui-mute small">{{ h.enterprise }} {{ h.position }}</span>
                  </button>
                }
                <label class="row small"><input type="checkbox" [checked]="consent()" (change)="consent.set($any($event.target).checked)" data-test="participant-consent" />
                  {{ 'psych.groups.participants.consent' | transloco }}</label>
                <div class="row">
                  <button uiButton variant="primary" size="sm" type="button" [disabled]="!picked() || !consent()" (click)="addParticipant(g)" data-test="participant-add">
                    {{ 'psych.groups.participants.add' | transloco }}</button>
                </div>
              </div>
            }
            <ul class="list">
              @for (p of participants(); track p.id) {
                <li data-test="participant-row">
                  <span class="grow">{{ p.client.fullName ?? ('psych.groups.participants.code' | transloco: { code: p.client.code }) }}</span>
                  <span class="ui-mute small">{{ p.client.enterprise }}</span>
                  @if (p.status === 'waitlisted') {
                    <ui-status-badge tone="neutral" data-test="participant-queue">{{ 'psych.groups.participants.waitlisted' | transloco: { n: p.waitlistPosition } }}</ui-status-badge>
                  } @else if (p.status === 'offered') {
                    <ui-status-badge tone="warn" data-test="participant-offered">{{ 'psych.groups.participants.offered' | transloco: { until: (p.offerExpiresAt | kyivDate: true) } }}</ui-status-badge>
                  }
                  @if (open_(g)) {
                    <button uiButton size="sm" variant="danger" type="button" (click)="removeParticipant(g, p)" data-test="participant-remove">
                      {{ 'psych.groups.participants.remove' | transloco }}</button>
                  }
                </li>
              } @empty {
                <li class="ui-mute">{{ 'psych.groups.participants.empty' | transloco }}</li>
              }
            </ul>
          </section>
        }
        <ng-container uiDrawerActions>
          @if (g.canEdit && open_(g)) {
            <button uiButton type="button" (click)="openForm(g)" data-test="group-edit">{{ 'psych.groups.edit' | transloco }}</button>
            @if (g.status === 'draft') {
              <button uiButton variant="primary" type="button" (click)="announce(g)" data-test="group-announce">{{ 'psych.groups.announce' | transloco }}</button>
            }
            <button uiButton variant="danger" type="button" (click)="cancelling.set(true)" data-test="group-cancel">{{ 'psych.groups.cancel' | transloco }}</button>
          }
          <button uiButton type="button" (click)="copy(g)" data-test="group-copy">{{ 'psych.groups.copy' | transloco }}</button>
        </ng-container>
      </ui-drawer>
    }

    @if (form(); as f) {
      <ui-dialog [title]="(editingId() ? 'psych.groups.edit' : 'psych.groups.new') | transloco" [closeLabel]="'app.close' | transloco" (closed)="form.set(null)">
        <div class="stack form" data-test="group-form">
          <ui-form-field #k [label]="'psych.groups.field.kind' | transloco" [required]="true">
            <select [id]="k.controlId" [value]="f.kind" (change)="patch('kind', $any($event.target).value)" data-test="form-kind">
              @for (x of kinds; track x) { <option [value]="x" [selected]="x === f.kind">{{ 'psych.groups.kind.' + x | transloco }}</option> }
            </select>
          </ui-form-field>
          <ui-form-field #t [label]="'psych.groups.field.title' | transloco" [required]="true">
            <input [id]="t.controlId" maxlength="200" [value]="f.title" (input)="patch('title', $any($event.target).value)" data-test="form-title" />
          </ui-form-field>
          <div class="grid2">
            <ui-form-field #d [label]="'psych.groups.field.date' | transloco" [required]="true">
              <ui-date-input [inputId]="d.controlId" [value]="f.date" (valueChange)="patch('date', $event)" data-test="form-date" />
            </ui-form-field>
            <div class="row">
              <ui-form-field #s [label]="'psych.groups.field.start' | transloco" [required]="true">
                <input [id]="s.controlId" type="time" [value]="f.start" (input)="patch('start', $any($event.target).value)" data-test="form-start" />
              </ui-form-field>
              <ui-form-field #e [label]="'psych.groups.field.end' | transloco" [required]="true">
                <input [id]="e.controlId" type="time" [value]="f.end" (input)="patch('end', $any($event.target).value)" data-test="form-end" />
              </ui-form-field>
            </div>
          </div>
          <ui-form-field #h [label]="'psych.groups.field.host' | transloco" [required]="true">
            <select [id]="h.controlId" (change)="pickHost($any($event.target).value)" data-test="form-host">
              @for (m of team(); track m.id) { <option [value]="m.id" [selected]="f.hostMode === 'staff' && f.hostStaffId === m.id">{{ m.name }}</option> }
              <option value="" [selected]="f.hostMode === 'external'">{{ 'psych.groups.field.hostExternal' | transloco }}</option>
            </select>
          </ui-form-field>
          @if (f.hostMode === 'external') {
            <ui-form-field #x [label]="'psych.groups.field.hostExternal' | transloco" [required]="true">
              <input [id]="x.controlId" maxlength="200" [value]="f.hostExternal" (input)="patch('hostExternal', $any($event.target).value)" data-test="form-host-external" />
            </ui-form-field>
          }
          <div class="grid2">
            <ui-form-field #fm [label]="'psych.groups.field.format' | transloco">
              <select [id]="fm.controlId" (change)="patch('format', $any($event.target).value)" data-test="form-format">
                @for (x of formats; track x) { <option [value]="x" [selected]="x === f.format">{{ 'psych.format.' + x | transloco }}</option> }
              </select>
            </ui-form-field>
            <ui-form-field #c [label]="'psych.groups.field.capacity' | transloco" [hint]="'psych.groups.field.capacityHint' | transloco">
              <input [id]="c.controlId" type="number" min="1" [value]="f.capacity" (input)="patch('capacity', $any($event.target).value)" data-test="form-capacity" />
            </ui-form-field>
          </div>
          @if (f.format === 'online') {
            <ui-form-field #l [label]="'psych.groups.field.meetingLink' | transloco">
              <input [id]="l.controlId" maxlength="2000" [value]="f.meetingLink" (input)="patch('meetingLink', $any($event.target).value)" data-test="form-link" />
            </ui-form-field>
          } @else {
            <ui-form-field #lo [label]="'psych.groups.field.location' | transloco">
              <input [id]="lo.controlId" maxlength="300" [value]="f.location" (input)="patch('location', $any($event.target).value)" data-test="form-location" />
            </ui-form-field>
          }
          <label class="row"><input type="checkbox" [checked]="f.selfRegistration" (change)="patch('selfRegistration', $any($event.target).checked)" data-test="form-self" />
            {{ 'psych.groups.field.selfRegistration' | transloco }}</label>
          @if (f.selfRegistration) {
            <div class="grid2">
              <ui-form-field #cd [label]="'psych.groups.field.closesDate' | transloco" [hint]="'psych.groups.field.closesHint' | transloco">
                <ui-date-input [inputId]="cd.controlId" [value]="f.closesDate" (valueChange)="patch('closesDate', $event)" data-test="form-closes-date" />
              </ui-form-field>
              <ui-form-field #ct [label]="'psych.groups.field.closesTime' | transloco">
                <input [id]="ct.controlId" type="time" [value]="f.closesTime" (input)="patch('closesTime', $any($event.target).value)" data-test="form-closes-time" />
              </ui-form-field>
            </div>
          }
          <fieldset class="audience" data-test="form-audience">
            <legend>{{ 'psych.groups.field.audience' | transloco }}</legend>
            <div class="ui-mute small">{{ 'psych.groups.field.audienceHint' | transloco }}</div>
            @for (e of enterprises(); track e.id) {
              <label class="row"><input type="checkbox" [checked]="f.audience.includes(e.id)" (change)="toggleAudience(e.id, $any($event.target).checked)"
                [attr.data-test]="'form-audience-' + e.id" /> {{ e.name }}</label>
            }
          </fieldset>
          <ui-form-field #g [label]="'psych.groups.field.goal' | transloco">
            <input [id]="g.controlId" maxlength="1000" [value]="f.goal" (input)="patch('goal', $any($event.target).value)" />
          </ui-form-field>
          <ui-form-field #de [label]="'psych.groups.field.description' | transloco">
            <textarea [id]="de.controlId" maxlength="4000" [value]="f.description" (input)="patch('description', $any($event.target).value)"></textarea>
          </ui-form-field>
        </div>
        <ng-container uiDialogActions>
          <button uiButton type="button" (click)="form.set(null)">{{ 'app.cancel' | transloco }}</button>
          <button uiButton variant="primary" type="button" [disabled]="!valid()" (click)="save()" data-test="form-save">{{ 'app.save' | transloco }}</button>
        </ng-container>
      </ui-dialog>
    }

    @if (cancelling() && current(); as g) {
      <ui-dialog [title]="'psych.groups.cancel' | transloco" [closeLabel]="'app.close' | transloco" (closed)="cancelling.set(false)">
        <p class="small">{{ 'psych.groups.cancelText' | transloco }}</p>
        <ui-form-field #r [label]="'psych.groups.field.cancelledReason' | transloco" [required]="true">
          <textarea [id]="r.controlId" maxlength="1000" (input)="reason.set($any($event.target).value)" data-test="cancel-reason-input"></textarea>
        </ui-form-field>
        <ng-container uiDialogActions>
          <button uiButton type="button" (click)="cancelling.set(false)">{{ 'app.cancel' | transloco }}</button>
          <button uiButton variant="danger" type="button" [disabled]="!reason().trim()" (click)="cancel(g)" data-test="cancel-confirm">{{ 'psych.groups.cancel' | transloco }}</button>
        </ng-container>
      </ui-dialog>
    }
  `,
  styles: PSYCH_STYLES + `
    .audience { border: 1px solid var(--ui-line, #ddd); border-radius: 6px; padding: 8px 12px; max-height: 180px; overflow: auto; }
    .tabs { margin-bottom: 12px; }
    .link { background: none; border: 0; padding: 0; font: inherit; color: var(--ui-acc); cursor: pointer; text-align: left; }
    .hit { display: flex; gap: 8px; align-items: baseline; text-align: left; background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r); padding: 6px 10px; cursor: pointer; font: inherit; }
    .hit.on { border-color: var(--ui-acc); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class PsychGroups implements OnInit, OnDestroy {
  private readonly api = inject(PsychologyService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  protected readonly kinds = GROUP_KINDS;
  protected readonly formats = GROUP_FORMATS;
  protected readonly tabs: Tab[] = ['upcoming', 'past', 'cancelled'];
  protected readonly rows = signal<GroupEventDto[]>([]);
  protected readonly team = signal<TeamMemberDto[]>([]);
  protected readonly enterprises = signal<PsychEnterpriseDto[]>([]);
  protected readonly unavailable = signal(false);
  protected readonly off = signal(false);
  protected readonly tab = signal<Tab>('upcoming');
  protected readonly current = signal<GroupEventDto | null>(null);
  protected readonly panelTab = signal<PanelTab>('card');
  protected readonly participants = signal<GroupParticipantDto[]>([]);
  protected readonly form = signal<GroupForm | null>(null);
  protected readonly editingId = signal<string | null>(null);
  protected readonly cancelling = signal(false);
  protected readonly reason = signal('');
  protected readonly hits = signal<EmployeeHitDto[]>([]);
  protected readonly picked = signal<EmployeeHitDto | null>(null);
  protected readonly consent = signal(false);
  protected readonly attendance = signal<Record<string, boolean>>({});
  protected readonly heldCount = signal('');
  protected readonly summary = signal('');
  protected readonly marked = computed(() => {
    const a = this.attendance();
    return this.participants().filter((p) => p.status !== 'waitlisted' && p.status !== 'offered').map((p) => ({
      id: p.id, name: p.client.fullName ?? this.i18n.translate('psych.groups.participants.code', { code: p.client.code }),
      attended: p.id in a ? a[p.id] : p.status === 'attended' ? true : p.status === 'no_show' ? false : null,
    }));
  });
  protected readonly query = new Subject<string>();
  private readonly sub: Subscription = this.query.pipe(
    debounceTime(300), distinctUntilChanged(),
    switchMap((q) => (q.trim().length < 3 ? of([] as EmployeeHitDto[]) : this.api.searchPsychOrgEmployees({ q: q.trim() }).pipe(catchError(() => of([] as EmployeeHitDto[]))))),
  ).subscribe((h) => { this.hits.set(h); this.picked.set(null); });

  protected readonly columns: UiColumn[] = ['startsAt', 'kind', 'title', 'host', 'seats', 'status']
    .map((key) => ({ key, header: this.i18n.translate(`psych.groups.col.${key}`) }));

  protected readonly visible = computed(() => {
    const now = Date.now();
    const rows = this.rows();
    switch (this.tab()) {
      case 'cancelled': return rows.filter((r) => r.status === 'cancelled');
      case 'past': return rows.filter((r) => r.status === 'held' || (r.status !== 'cancelled' && new Date(r.endsAt).getTime() < now)).reverse();
      default: return rows.filter((r) => (r.status === 'draft' || r.status === 'announced') && new Date(r.endsAt).getTime() >= now);
    }
  });

  protected readonly valid = computed(() => {
    const f = this.form();
    if (!f || !f.title.trim() || !f.date || !f.start || !f.end || f.end <= f.start) return false;
    if (f.hostMode === 'external' ? !f.hostExternal.trim() : !f.hostStaffId) return false;
    return f.capacity === '' || num(f.capacity) >= 1;
  });

  ngOnInit(): void {
    this.load();
    this.api.listPsychTeam().subscribe({ next: (t) => this.team.set(t), error: () => undefined });
    this.api.listPsychGroupEnterprises().subscribe({ next: (e) => this.enterprises.set(e), error: () => undefined });
  }

  ngOnDestroy(): void { this.sub.unsubscribe(); }

  protected hm(v: string): string { return kyivHm(v); }
  protected tone(s: string) { return STATUS_TONE[s] ?? 'neutral'; }
  protected open_(g: GroupEventDto): boolean { return g.status === 'draft' || g.status === 'announced'; }
  protected seats(g: GroupEventDto): string {
    return g.capacity == null ? `${num(g.taken)}` : `${num(g.taken)} / ${num(g.capacity)}`;
  }

  private load(): void {
    this.api.listPsychGroups().subscribe({ next: (r) => this.rows.set(r), error: (e) => { this.unavailable.set(isUnavailable(e)); this.off.set(e instanceof HttpErrorResponse && e.status === 404); } });
  }

  protected open(g: GroupEventDto): void {
    this.panelTab.set('card');
    this.participants.set([]);
    this.current.set(g);
    this.api.getPsychGroup({ id: g.id }).subscribe({ next: (full) => this.current.set(full) });
  }

  protected close(): void { this.current.set(null); this.cancelling.set(false); this.participants.set([]); this.panelTab.set('card'); }

  protected showParticipants(g: GroupEventDto): void {
    this.panelTab.set('participants');
    this.api.listPsychGroupParticipants({ id: g.id }).subscribe({ next: (p) => this.participants.set(p) });
  }

  protected started(g: GroupEventDto): boolean { return new Date(g.startsAt).getTime() <= Date.now(); }

  protected showSummary(g: GroupEventDto): void {
    this.panelTab.set('summary');
    this.attendance.set({});
    this.heldCount.set(g.heldCount == null ? '' : String(g.heldCount));
    this.summary.set(g.summary ?? '');
    this.api.listPsychGroupParticipants({ id: g.id }).subscribe({ next: (p) => this.participants.set(p) });
  }

  protected mark(id: string, attended: boolean): void { this.attendance.set({ ...this.attendance(), [id]: attended }); }

  protected saveAttendance(g: GroupEventDto): void {
    const items = Object.entries(this.attendance()).map(([participantId, attended]) => ({ participantId, attended }));
    const held = this.heldCount().toString().trim();
    this.api.savePsychGroupAttendance({ id: g.id, body: {
      items, heldCount: held === '' ? null : num(held), summary: trimOrNull(this.summary()), version: g.status === 'held' ? g.version : null,
    } }).subscribe({
      next: (r) => { this.current.set(r); this.toast.success(this.i18n.translate('psych.groups.summary.saved')); this.showSummary(r); this.load(); },
    });
  }

  protected openForm(g: GroupEventDto | null): void {
    this.editingId.set(g?.id ?? null);
    const firstHost = this.team()[0]?.id ?? '';
    this.form.set(g ? {
      kind: g.kind, title: g.title, description: g.description ?? '', goal: g.goal ?? '',
      hostMode: g.hostStaffId ? 'staff' : 'external', hostStaffId: g.hostStaffId ?? firstHost, hostExternal: g.hostExternal ?? '',
      date: kyivYmd(g.startsAt), start: kyivHm(g.startsAt), end: kyivHm(g.endsAt), format: g.format, location: g.location ?? '',
      meetingLink: g.meetingLink ?? '', capacity: g.capacity == null ? '' : String(g.capacity),
      selfRegistration: g.selfRegistration, audience: [...g.audienceEnterpriseIds],
      closesDate: g.registrationClosesAt ? kyivYmd(g.registrationClosesAt) : '', closesTime: g.registrationClosesAt ? kyivHm(g.registrationClosesAt) : '',
    } : {
      kind: 'training', title: '', description: '', goal: '', hostMode: firstHost ? 'staff' : 'external', hostStaffId: firstHost, hostExternal: '',
      date: kyivToday(), start: '10:00', end: '11:30', format: 'in_person', location: '', meetingLink: '', capacity: '',
      selfRegistration: false, audience: [], closesDate: '', closesTime: '',
    });
  }

  protected patch<K extends keyof GroupForm>(key: K, value: GroupForm[K]): void {
    const f = this.form();
    if (f) this.form.set({ ...f, [key]: value });
  }

  protected toggleAudience(id: string, on: boolean): void {
    const f = this.form();
    if (!f) return;
    const audience = on ? [...new Set([...f.audience, id])] : f.audience.filter((x) => x !== id);
    this.form.set({ ...f, audience });
  }

  protected pickHost(id: string): void {
    const f = this.form();
    if (f) this.form.set({ ...f, hostMode: id ? 'staff' : 'external', hostStaffId: id });
  }

  protected save(): void {
    const f = this.form();
    if (!f || !this.valid()) return;
    const id = this.editingId();
    const current = this.current();
    const closes = f.selfRegistration && f.closesDate ? kyivInstant(f.closesDate, f.closesTime || '00:00').toISOString() : null;
    const body: GroupEventRequest = {
      kind: f.kind, title: f.title.trim(), description: trimOrNull(f.description), goal: trimOrNull(f.goal),
      hostStaffId: f.hostMode === 'staff' ? f.hostStaffId : null, hostExternal: f.hostMode === 'external' ? f.hostExternal.trim() : null,
      startsAt: kyivInstant(f.date, f.start).toISOString(), endsAt: kyivInstant(f.date, f.end).toISOString(), format: f.format,
      location: f.format === 'in_person' ? trimOrNull(f.location) : null, meetingLink: f.format === 'online' ? trimOrNull(f.meetingLink) : null,
      capacity: f.capacity === '' ? null : num(f.capacity), audienceEnterpriseIds: f.audience,
      selfRegistration: f.selfRegistration, registrationClosesAt: closes,
      version: current && id ? current.version : null,
    };
    const request = id ? this.api.updatePsychGroup({ id, body }) : this.api.createPsychGroup({ body });
    request.subscribe({
      next: (g) => { this.form.set(null); this.toast.success(this.i18n.translate('psych.groups.saved')); this.current.set(g); this.load(); },
    });
  }

  protected announce(g: GroupEventDto): void {
    this.api.announcePsychGroup({ id: g.id }).subscribe({ next: (r) => { this.current.set(r); this.toast.success(this.i18n.translate('psych.groups.announced')); this.load(); } });
  }

  protected copy(g: GroupEventDto): void {
    this.api.copyPsychGroup({ id: g.id }).subscribe({ next: (r) => { this.current.set(r); this.panelTab.set('card'); this.toast.success(this.i18n.translate('psych.groups.copied')); this.load(); } });
  }

  protected cancel(g: GroupEventDto): void {
    const reason = this.reason().trim();
    if (!reason) return;
    this.api.cancelPsychGroup({ id: g.id, body: { reason, version: g.version } }).subscribe({
      next: (r) => { this.cancelling.set(false); this.reason.set(''); this.current.set(r); this.toast.success(this.i18n.translate('psych.groups.cancelled')); this.load(); },
    });
  }

  protected addParticipant(g: GroupEventDto): void {
    const hit = this.picked();
    if (!hit || !this.consent()) return;
    this.api.addPsychGroupParticipant({ id: g.id, body: { personId: hit.personId, clientId: null, manualClient: null, consentGiven: true } }).subscribe({
      next: () => { this.picked.set(null); this.hits.set([]); this.consent.set(false); this.refresh(g); },
    });
  }

  protected removeParticipant(g: GroupEventDto, p: GroupParticipantDto): void {
    this.api.removePsychGroupParticipant({ id: g.id, participantId: p.id }).subscribe({ next: () => this.refresh(g) });
  }

  private refresh(g: GroupEventDto): void {
    this.showParticipants(g);
    this.api.getPsychGroup({ id: g.id }).subscribe({ next: (full) => this.current.set(full) });
    this.load();
  }
}
