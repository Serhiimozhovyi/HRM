import { ChangeDetectionStrategy, Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { AssessmentDepartmentDto, AssessmentPersonDto, AssessmentSessionDto, DevelopmentService } from 'api';
import { UiButton, UiDialog, UiDrawer, UiEmptyState, UiFormField, UiPageHeader, UiStatusBadge, UiToastService } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { ASSESSMENT_STYLES, SESSION_TONE, progress, statusOf } from './assessments-common';
import { SessionForm } from './session-form';
import { SubjectDrawer } from './subject-drawer';

type Step = 'activate' | 'close' | 'cancel';

/** Сесія: кого оцінюють, скільки відповіли, запуск, завершення, скасування; картка людини — у панелі. */
@Component({
  selector: 'app-assessment-session',
  imports: [TranslocoPipe, RouterLink, KyivDatePipe, UiPageHeader, UiButton, UiEmptyState, UiStatusBadge, UiDrawer, UiDialog, UiFormField, SessionForm, SubjectDrawer],
  template: `
    @if (missing()) {
      <ui-empty-state icon="info" [title]="'development.assessment.notFound' | transloco" data-test="as-missing"><a uiButton routerLink="/development/assessments">{{ 'development.assessment.back' | transloco }}</a></ui-empty-state>
    }
    @if (session(); as s) {
      <ui-page-header [title]="s.title" [subtitle]="s.modelTitle">
        <a routerLink="/development/assessments">{{ 'development.assessment.back' | transloco }}</a>
        @if (s.canManage && open()) {
          <button uiButton type="button" (click)="editing.set(true)" data-test="as-edit">{{ 'development.assessment.edit' | transloco }}</button>
          <button uiButton type="button" (click)="confirm.set('cancel')" data-test="as-cancel">{{ 'development.assessment.cancel' | transloco }}</button>
        }
        @if (s.canManage && s.status === 'draft') { <button uiButton variant="primary" type="button" [disabled]="s.subjects.length === 0" (click)="confirm.set('activate')" data-test="as-activate">{{ 'development.assessment.activate' | transloco }}</button> }
        @if (s.canManage && s.status === 'active') { <button uiButton variant="primary" type="button" (click)="confirm.set('close')" data-test="as-close">{{ 'development.assessment.close' | transloco }}</button> }
      </ui-page-header>
      <p class="meta">
        <ui-status-badge [tone]="tone(s.status)">{{ 'development.assessment.st.' + s.status | transloco }}</ui-status-badge>
        <span>{{ 'development.assessment.until' | transloco: { date: (s.endsOn | kyivDate) } }}</span>
        <span>{{ 'development.assessment.roles' | transloco }}: {{ rolesLabel() }}</span>
        <span>{{ 'development.assessment.threshold' | transloco: { n: s.minGroup } }}</span>
      </p>
      @if (s.modelIsSample) { <p class="notice warn" data-test="as-sample">{{ 'development.assessment.models.sampleHint' | transloco }}</p> }
      @if (!s.canManage) { <p class="notice" data-test="as-readonly">{{ 'development.assessment.readonly' | transloco }}</p> }
      <div class="bar head">
        <h2>{{ 'development.assessment.people' | transloco }} <span class="mute">{{ s.subjects.length }}</span></h2>
        @if (s.canManage && open()) { <button uiButton size="sm" type="button" (click)="startAdd()" data-test="as-add">{{ 'development.assessment.add.title' | transloco }}</button> }
      </div>
      @if (s.subjects.length === 0) {
        <ui-empty-state icon="users" [title]="'development.assessment.noPeople.title' | transloco" [description]="'development.assessment.noPeople.text' | transloco" data-test="as-no-people" />
      } @else {
        <table class="t" data-test="as-subjects">
          <caption class="ui-sr-only">{{ 'development.assessment.people' | transloco }}</caption>
          <thead><tr>
            <th scope="col">{{ 'development.assessment.person' | transloco }}</th><th scope="col">{{ 'development.assessment.department' | transloco }}</th>
            <th scope="col">{{ 'development.assessment.answers' | transloco }}</th><th scope="col">{{ 'development.assessment.outcome' | transloco }}</th>
          </tr></thead>
          <tbody>
            @for (x of s.subjects; track x.id) {
              <tr>
                <td><button type="button" class="linkbtn" (click)="subject.set(x.id)" data-test="as-subject">{{ x.person.fullName }}</button><small>{{ x.person.positionName }}</small></td>
                <td>{{ x.person.departmentName ?? '—' }}</td>
                <td>{{ progress(x.progress) }}@if (+x.progress.declined > 0) { <small>{{ 'development.assessment.declined' | transloco: { n: x.progress.declined } }}</small> }</td>
                <td>{{ (x.releasedAt ? 'development.assessment.out.released' : s.status !== 'closed' ? 'development.assessment.out.pending' : x.hasConclusion ? 'development.assessment.out.concluded' : 'development.assessment.out.needs') | transloco }}</td>
              </tr>
            }
          </tbody>
        </table>
      }

      @if (editing()) {
        <ui-drawer [title]="'development.assessment.edit' | transloco" [width]="560" (closed)="editing.set(false)">
          <app-assessment-session-form [session]="s" (saved)="editing.set(false); session.set($event)" />
        </ui-drawer>
      }
      @if (adding()) {
        <ui-drawer [title]="'development.assessment.add.title' | transloco" [subtitle]="'development.assessment.add.hint' | transloco" [width]="560" (closed)="adding.set(false)">
          <ui-form-field [label]="'development.assessment.department' | transloco" #fd>
            <select [id]="fd.controlId" (change)="department.set($any($event.target).value); find()" data-test="as-add-department">
              <option value="">—</option>
              @for (d of departments(); track d.id) { <option [value]="d.id">{{ indent(d) }}{{ d.name }}</option> }
            </select>
          </ui-form-field>
          <ui-form-field [label]="'development.assessment.add.search' | transloco" [hint]="'development.assessment.add.searchHint' | transloco" #fq>
            <input [id]="fq.controlId" type="search" autocomplete="off" [value]="query()" (input)="query.set($any($event.target).value); find()" data-test="as-add-search" />
          </ui-form-field>
          @if (people().length) {
            <fieldset class="checks list">
              <legend class="ui-sr-only">{{ 'development.assessment.people' | transloco }}</legend>
              <label><input type="checkbox" [checked]="allPicked()" (change)="pickAll()" data-test="as-add-all" /> <strong>{{ 'development.assessment.add.all' | transloco }}</strong></label>
              @for (p of people(); track p.personId) {
                <label><input type="checkbox" [checked]="picked().has(p.personId)" (change)="pick(p.personId)" data-test="as-add-person" /> <span>{{ p.fullName }} <span class="mute">{{ p.positionName }} · {{ p.departmentName }}</span></span></label>
              }
            </fieldset>
            @if (truncated()) { <p class="mute">{{ 'development.assessment.add.truncated' | transloco }}</p> }
          } @else if (searched()) { <p class="mute" data-test="as-add-none">{{ 'development.assessment.add.none' | transloco }}</p> }
          <div uiDrawerActions class="actions"><button uiButton variant="primary" type="button" [disabled]="busy() || picked().size === 0" (click)="add()" data-test="as-add-submit">{{ 'development.assessment.add.submit' | transloco: { n: picked().size } }}</button></div>
        </ui-drawer>
      }
      @if (confirm(); as c) {
        <ui-dialog [title]="'development.assessment.confirm.' + c + '.title' | transloco" (closed)="confirm.set(null)">
          <p>{{ 'development.assessment.confirm.' + c + '.text' | transloco: { n: s.minGroup } }}</p>
          @if (c === 'close' && waiting() > 0) { <p class="notice warn" data-test="as-waiting">{{ 'development.assessment.confirm.close.waiting' | transloco: { n: waiting() } }}</p> }
          <div uiDialogActions>
            <button uiButton type="button" (click)="confirm.set(null)">{{ 'development.assessment.no' | transloco }}</button>
            <button uiButton [variant]="c === 'cancel' ? 'danger' : 'primary'" type="button" [disabled]="busy()" (click)="act(c)" data-test="as-confirm">{{ 'development.assessment.confirm.' + c + '.yes' | transloco }}</button>
          </div>
        </ui-dialog>
      }
      @if (subject(); as id) {
        <app-assessment-subject [subjectId]="id" [canRemove]="s.canManage && open()" (closed)="subject.set(null)" (changed)="load()" (removed)="subject.set(null); session.set($event)" />
      }
    }
  `,
  styles: `${ASSESSMENT_STYLES}
    .meta { display: flex; gap: 16px; align-items: center; flex-wrap: wrap; margin: -8px 0 12px; font-size: 13px; color: var(--ui-ink-2); }
    .head { justify-content: space-between; margin: 16px 0 8px; }
    h2 { font-size: 15px; font-weight: 600; margin: 0; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AssessmentSessionPage {
  readonly id = input.required<string>();
  private readonly api = inject(DevelopmentService);
  private readonly toast = inject(UiToastService);
  private readonly t = inject(TranslocoService);
  protected readonly progress = progress;
  protected readonly session = signal<AssessmentSessionDto | null>(null);
  protected readonly missing = signal(false);
  protected readonly editing = signal(false);
  protected readonly confirm = signal<Step | null>(null);
  protected readonly busy = signal(false);
  protected readonly subject = signal<string | null>(null);
  protected readonly open = computed(() => ['draft', 'active'].includes(this.session()?.status ?? ''));
  protected readonly waiting = computed(() => (this.session()?.subjects ?? []).reduce((n, x) => n + Number(x.progress.total) - Number(x.progress.submitted), 0));
  protected readonly rolesLabel = computed(() => (this.session()?.roles ?? []).map((r) => this.t.translate(`development.assessment.role.${r}`).toLowerCase()).join(', '));

  protected readonly adding = signal(false);
  protected readonly departments = signal<AssessmentDepartmentDto[]>([]);
  protected readonly department = signal('');
  protected readonly query = signal('');
  protected readonly people = signal<AssessmentPersonDto[]>([]);
  protected readonly truncated = signal(false);
  protected readonly searched = signal(false);
  protected readonly picked = signal<ReadonlySet<string>>(new Set());
  protected readonly allPicked = computed(() => this.people().every((p) => this.picked().has(p.personId)));
  private request = 0;

  constructor() {
    effect(() => { this.id(); untracked(() => { this.session.set(null); this.missing.set(false); this.subject.set(null); this.load(); }); });
  }

  protected tone(s: string) { return SESSION_TONE[s as keyof typeof SESSION_TONE] ?? 'neutral'; }
  protected indent(d: AssessmentDepartmentDto): string { return '\u00a0\u00a0'.repeat(Number(d.depth)); }

  protected load(): void {
    const id = this.id();
    this.api.getAssessmentSession({ id }).subscribe({
      next: (s) => { if (id === this.id()) this.session.set(s); },
      error: (e: unknown) => { if (statusOf(e) === 404) { this.session.set(null); this.missing.set(true); } },
    });
  }

  protected act(step: Step): void {
    const s = this.session();
    if (!s || this.busy()) return;
    this.busy.set(true);
    const p = { id: s.id, body: { version: s.version } };
    const call = step === 'activate' ? this.api.activateAssessmentSession(p) : step === 'close' ? this.api.closeAssessmentSession(p) : this.api.cancelAssessmentSession(p);
    call.subscribe({
      next: (r) => { this.busy.set(false); this.confirm.set(null); this.session.set(r); this.toast.success(this.t.translate(`development.assessment.confirm.${step}.done`)); },
      // Стан міг змінитися в іншій вкладці чи джобою: показуємо чинний.
      error: () => { this.busy.set(false); this.confirm.set(null); this.load(); },
    });
  }

  protected startAdd(): void {
    this.people.set([]); this.picked.set(new Set()); this.query.set(''); this.department.set(''); this.searched.set(false); this.truncated.set(false);
    this.adding.set(true);
    if (!this.departments().length) this.api.listAssessmentDepartments().subscribe({ next: (d) => this.departments.set(d.items) });
  }

  protected find(): void {
    const n = ++this.request;
    const q = this.query().trim();
    const departmentId = this.department() || undefined;
    if (!departmentId && q.length < 3) { this.people.set([]); this.searched.set(false); return; }
    const existing = new Set((this.session()?.subjects ?? []).map((x) => x.person.personId));
    this.api.listAssessmentPeople({ departmentId, q: q || undefined }).subscribe({
      next: (r) => {
        if (n !== this.request) return;
        this.people.set(r.items.filter((p) => !existing.has(p.personId)));
        this.truncated.set(r.truncated);
        this.searched.set(true);
      },
    });
  }

  protected pick(id: string): void {
    this.picked.update((s) => { const next = new Set(s); if (!next.delete(id)) next.add(id); return next; });
  }

  protected pickAll(): void {
    const all = this.allPicked();
    this.picked.update((s) => { const next = new Set(s); for (const p of this.people()) if (all) next.delete(p.personId); else next.add(p.personId); return next; });
  }

  protected add(): void {
    const s = this.session();
    if (!s || this.busy()) return;
    this.busy.set(true);
    this.api.addAssessmentSubjects({ id: s.id, body: { personIds: [...this.picked()] } }).subscribe({
      next: (r) => { this.busy.set(false); this.adding.set(false); this.session.set(r); },
      error: () => this.busy.set(false),
    });
  }
}
