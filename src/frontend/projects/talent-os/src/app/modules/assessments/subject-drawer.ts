import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { AssessmentCardDto, AssessmentPersonDto, AssessmentRaterOptionDto, AssessmentSessionDto, DevelopmentService } from 'api';
import { UiButton, UiDrawer, UiEmptyState, UiFormField, UiStatusBadge, UiToastService } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { AssessmentResultView } from './assessment-result';
import { ASSESSMENT_STYLES } from './assessments-common';

interface Rater { person: AssessmentPersonDto; role: string; status: string; hasAccount: boolean | null }

/**
 * Картка людини в сесії для HR. До завершення — оцінювачі (хто відповів, без змісту) і їх вибір; після — результат, коментарі, висновок і відкриття
 * результату працівнику. Кожне відкриття картки сервер пише в журнал доступу.
 */
@Component({
  selector: 'app-assessment-subject',
  imports: [TranslocoPipe, KyivDatePipe, UiDrawer, UiButton, UiFormField, UiStatusBadge, UiEmptyState, AssessmentResultView],
  template: `
    <ui-drawer [title]="card()?.person?.fullName ?? ('development.assessment.person' | transloco)" [subtitle]="subtitle()" [width]="760" (closed)="closed.emit()">
      @if (failed()) { <ui-empty-state icon="alert" [title]="'development.assessment.failed' | transloco" data-test="su-failed" /> }
      @if (card(); as c) {
        @if (c.result; as r) {
          <h3>{{ 'development.assessment.result.title' | transloco }}</h3>
          <app-assessment-result [result]="r" />
          @if (c.comments; as m) {
            <h3>{{ 'development.assessment.comments.title' | transloco }}</h3>
            <p class="mute">{{ 'development.assessment.comments.hint' | transloco: { n: c.minGroup } }}</p>
            @for (n of m.named; track n.role) {
              <div class="cm" data-test="su-named"><strong>{{ 'development.assessment.group.' + n.role | transloco }}</strong>
                @if (n.strengths) { <p>{{ 'development.assessment.comments.strengths' | transloco }}: {{ n.strengths }}</p> }
                @if (n.growth) { <p>{{ 'development.assessment.comments.growth' | transloco }}: {{ n.growth }}</p> }
              </div>
            }
            @if (m.strengths.length) { <div class="cm" data-test="su-strengths"><strong>{{ 'development.assessment.comments.strengthsAll' | transloco }}</strong><ul>@for (x of m.strengths; track $index) { <li>{{ x }}</li> }</ul></div> }
            @if (m.growth.length) { <div class="cm" data-test="su-growth"><strong>{{ 'development.assessment.comments.growthAll' | transloco }}</strong><ul>@for (x of m.growth; track $index) { <li>{{ x }}</li> }</ul></div> }
            @if (!m.named.length && !m.strengths.length && !m.growth.length) { <p class="mute" data-test="su-no-comments">{{ 'development.assessment.comments.none' | transloco }}</p> }
          }
          <h3>{{ 'development.assessment.conclusion.title' | transloco }}</h3>
          @if (c.releasedAt) {
            <p class="text" data-test="su-conclusion">{{ c.conclusion }}</p>
            <p class="notice" data-test="su-released">{{ 'development.assessment.conclusion.released' | transloco: { date: (c.releasedAt | kyivDate) } }}</p>
          } @else {
            <ui-form-field [label]="'development.assessment.conclusion.label' | transloco" [hint]="'development.assessment.conclusion.hint' | transloco" #fc>
              <textarea [id]="fc.controlId" rows="5" maxlength="4000" [value]="conclusion()" (input)="conclusion.set($any($event.target).value)" data-test="su-text"></textarea>
            </ui-form-field>
            <div class="actions">
              <button uiButton type="button" [disabled]="busy() || !dirty()" (click)="saveConclusion()" data-test="su-save">{{ 'development.assessment.conclusion.save' | transloco }}</button>
              @if (!releasing()) { <button uiButton variant="primary" type="button" [disabled]="busy() || dirty() || !c.conclusion" (click)="releasing.set(true)" data-test="su-release">{{ 'development.assessment.conclusion.release' | transloco }}</button> }
            </div>
            @if (releasing()) {
              <div class="notice" role="alert">
                <p>{{ 'development.assessment.conclusion.confirm' | transloco }}</p>
                <div class="actions">
                  <button uiButton variant="primary" size="sm" type="button" [disabled]="busy()" (click)="release()" data-test="su-release-yes">{{ 'development.assessment.conclusion.release' | transloco }}</button>
                  <button uiButton size="sm" type="button" (click)="releasing.set(false)">{{ 'development.assessment.no' | transloco }}</button>
                </div>
              </div>
            }
          }
        }

        <h3>{{ 'development.assessment.raters.title' | transloco }}</h3>
        @if (raters().length === 0) { <p class="mute" data-test="su-no-raters">{{ 'development.assessment.raters.none' | transloco }}</p> }
        @else {
          <table class="t" data-test="su-raters"><caption class="ui-sr-only">{{ 'development.assessment.raters.title' | transloco }}</caption><tbody>
            @for (r of raters(); track r.person.personId) {
              <tr>
                <td>{{ r.person.fullName }}<small>{{ r.person.positionName }}</small>
                  @if (r.hasAccount === false) { <small class="bad" data-test="su-no-account">{{ 'development.assessment.raters.noAccount' | transloco }}</small> }</td>
                <td>
                  @if (editable() && r.status === 'invited' && r.role !== 'self') {
                    <select [attr.aria-label]="'development.assessment.raters.role' | transloco" (change)="setRole(r, $any($event.target).value)" data-test="su-role">
                      @for (o of rolesFor(); track o) { <option [value]="o" [selected]="o === r.role">{{ 'development.assessment.role.' + o | transloco }}</option> }
                    </select>
                  } @else { {{ 'development.assessment.role.' + r.role | transloco }} }
                </td>
                <td><ui-status-badge [tone]="r.status === 'submitted' ? 'ok' : 'neutral'">{{ 'development.assessment.rs.' + r.status | transloco }}</ui-status-badge></td>
                <td>@if (editable() && r.status === 'invited') { <button uiButton variant="ghost" size="sm" type="button" (click)="drop(r)" data-test="su-drop">{{ 'development.assessment.remove' | transloco }}</button> }</td>
              </tr>
            }
          </tbody></table>
        }
        @if (tooFew()) { <p class="notice warn" data-test="su-few">{{ 'development.assessment.raters.few' | transloco: { n: c.minGroup } }}</p> }
        @if (editable()) {
          <ui-form-field [label]="'development.assessment.raters.add' | transloco" [hint]="'development.assessment.raters.addHint' | transloco" #fr>
            <input [id]="fr.controlId" type="search" autocomplete="off" [value]="query()" (input)="search($any($event.target).value)" data-test="su-search" />
          </ui-form-field>
          @if (candidates().length) {
            <ul class="opts list" data-test="su-options">
              @for (o of candidates(); track o.person.personId) {
                <li><button type="button" class="linkbtn" (click)="invite(o)" data-test="su-option">{{ o.person.fullName }}</button>
                  <span class="mute">{{ o.person.positionName }}@if (o.suggestedRole) { · {{ 'development.assessment.role.' + o.suggestedRole | transloco }} }</span></li>
              }
            </ul>
          }
        }
      }
      <div uiDrawerActions class="actions">
        @if (editable()) { <button uiButton variant="primary" type="button" [disabled]="busy() || !changed_()" (click)="saveRaters()" data-test="su-raters-save">{{ 'development.assessment.raters.save' | transloco }}</button> }
        @if (canRemove()) {
          @if (!removing()) { <button uiButton type="button" (click)="removing.set(true)" data-test="su-remove">{{ 'development.assessment.removePerson' | transloco }}</button> }
          @else {
            <span class="mute">{{ 'development.assessment.removeConfirm' | transloco }}</span>
            <button uiButton variant="danger" type="button" [disabled]="busy()" (click)="remove()" data-test="su-remove-yes">{{ 'development.assessment.remove' | transloco }}</button>
            <button uiButton type="button" (click)="removing.set(false)">{{ 'development.assessment.no' | transloco }}</button>
          }
        }
      </div>
    </ui-drawer>
  `,
  styles: `${ASSESSMENT_STYLES}
    .cm { font-size: 13px; } .cm p { margin: 4px 0 0; } .cm ul { margin: 4px 0 0; padding-left: 18px; } .cm li, .cm p, .text { overflow-wrap: anywhere; white-space: pre-line; }
    .text { font-size: 13px; margin: 0; } .bad { color: var(--ui-bad) !important; }
    .opts { list-style: none; margin: 0; display: flex; flex-direction: column; gap: 6px; } .opts li { display: flex; gap: 8px; }
    .notice .actions { margin-top: 8px; } .notice p { margin: 0; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class SubjectDrawer implements OnInit {
  readonly subjectId = input.required<string>();
  readonly canRemove = input(false);
  readonly closed = output<void>();
  /** Дані рядка в списку сесії змінилися. */
  readonly changed = output<void>();
  readonly removed = output<AssessmentSessionDto>();
  private readonly api = inject(DevelopmentService);
  private readonly toast = inject(UiToastService);
  private readonly t = inject(TranslocoService);

  protected readonly card = signal<AssessmentCardDto | null>(null);
  protected readonly failed = signal(false);
  protected readonly busy = signal(false);
  protected readonly raters = signal<Rater[]>([]);
  protected readonly options = signal<AssessmentRaterOptionDto[]>([]);
  protected readonly query = signal('');
  protected readonly conclusion = signal('');
  protected readonly releasing = signal(false);
  protected readonly removing = signal(false);
  private request = 0;

  protected readonly subtitle = computed(() => [this.card()?.person.positionName, this.card()?.person.departmentName].filter(Boolean).join(' · '));
  protected readonly editable = computed(() => ['draft', 'active'].includes(this.card()?.sessionStatus ?? ''));
  protected readonly rolesFor = computed(() => (this.card()?.roles ?? []).filter((r) => r !== 'self'));
  protected readonly dirty = computed(() => this.conclusion().trim() !== (this.card()?.conclusion ?? '') && this.conclusion().trim().length > 0);
  protected readonly candidates = computed(() => {
    const taken = new Set(this.raters().map((r) => r.person.personId));
    const self = this.card()?.roles.includes('self');
    return this.options().filter((o) => !taken.has(o.person.personId) && (self || o.person.personId !== this.card()?.person.personId));
  });
  /** Анонімних оцінювачів менше за поріг: їхніх оцінок ніхто не побачить. */
  protected readonly tooFew = computed(() => {
    const c = this.card();
    if (!c || !this.editable() || !c.roles.some((r) => r === 'peer' || r === 'report')) return false;
    return this.raters().filter((r) => (r.role === 'peer' || r.role === 'report') && r.status !== 'declined').length < Number(c.minGroup);
  });
  protected readonly changed_ = computed(() => {
    const key = (l: readonly { person: AssessmentPersonDto; role: string }[]) => l.map((r) => `${r.person.personId}:${r.role}`).sort().join();
    return key(this.raters()) !== key(this.card()?.raters ?? []);
  });

  ngOnInit(): void {
    this.api.getAssessmentSubject({ id: this.subjectId() }).subscribe({
      next: (c) => { this.show(c); if (this.editable()) this.search(''); },
      error: () => this.failed.set(true),
    });
  }

  private show(c: AssessmentCardDto): void {
    this.card.set(c);
    this.raters.set(c.raters);
    this.conclusion.set(c.conclusion ?? '');
    this.releasing.set(false);
  }

  protected search(q: string): void {
    this.query.set(q);
    const n = ++this.request;
    const text = q.trim();
    if (text.length > 0 && text.length < 3) return;
    this.api.listAssessmentRaterOptions({ id: this.subjectId(), q: text || undefined }).subscribe({ next: (r) => { if (n === this.request) this.options.set(r.items); } });
  }

  protected invite(o: AssessmentRaterOptionDto): void {
    const c = this.card()!;
    const roles = this.rolesFor();
    const taken = this.raters().some((r) => r.role === 'manager');
    const wanted = o.person.personId === c.person.personId ? 'self' : o.suggestedRole;
    const role = wanted && c.roles.includes(wanted) && !(wanted === 'manager' && taken) ? wanted : (roles.find((r) => r === 'peer') ?? roles.find((r) => r !== 'manager') ?? roles[0]);
    if (role) this.raters.update((l) => [...l, { person: o.person, role, status: 'invited', hasAccount: null }]);
  }

  protected setRole(r: Rater, role: string): void { this.raters.update((l) => l.map((x) => (x === r ? { ...x, role } : x))); }
  protected drop(r: Rater): void { this.raters.update((l) => l.filter((x) => x !== r)); }

  protected saveRaters(): void {
    const c = this.card()!;
    this.busy.set(true);
    this.api.setAssessmentRaters({ id: c.id, body: { raters: this.raters().map((r) => ({ personId: r.person.personId, role: r.role })), version: c.version } }).subscribe({
      next: (r) => { this.busy.set(false); this.show(r); this.toast.success(this.t.translate('development.assessment.raters.saved')); this.changed.emit(); },
      error: () => this.busy.set(false),
    });
  }

  protected saveConclusion(): void {
    const c = this.card()!;
    this.busy.set(true);
    this.api.setAssessmentConclusion({ id: c.id, body: { conclusion: this.conclusion().trim(), version: c.version } }).subscribe({
      next: (r) => { this.busy.set(false); this.show(r); this.toast.success(this.t.translate('development.assessment.conclusion.saved')); this.changed.emit(); },
      error: () => this.busy.set(false),
    });
  }

  protected release(): void {
    const c = this.card()!;
    this.busy.set(true);
    this.api.releaseAssessmentResult({ id: c.id, body: { version: c.version } }).subscribe({
      next: (r) => { this.busy.set(false); this.show(r); this.toast.success(this.t.translate('development.assessment.conclusion.done')); this.changed.emit(); },
      error: () => this.busy.set(false),
    });
  }

  protected remove(): void {
    const c = this.card();
    if (!c) return;
    this.busy.set(true);
    this.api.removeAssessmentSubject({ id: c.id, body: { version: c.version } }).subscribe({
      next: (s) => { this.busy.set(false); this.removed.emit(s); },
      error: () => this.busy.set(false),
    });
  }
}
