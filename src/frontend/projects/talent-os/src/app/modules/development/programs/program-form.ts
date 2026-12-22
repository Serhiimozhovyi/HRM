import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, LearningProgramDto } from 'api';
import { UiButton, UiDrawer, UiFormField, UiIcon, UiStatusBadge, UiToastService } from 'ui';
import { ADMIN_STYLES, AdminDirectory, PickOption, daysOk, errorTitle, isStale, numOrNull, quiet } from '../admin/admin-common';
import { AdminPick } from '../admin/admin-parts';

interface Line { id: string; title: string; kind: string; days: string; archived: boolean }
const MAX_COURSES = 30;

/** Програма: назва й упорядкований набір курсів із видом і строком. Зміни діють лише на майбутні записи. */
@Component({
  selector: 'app-program-form',
  imports: [TranslocoPipe, UiDrawer, UiButton, UiFormField, UiIcon, UiStatusBadge, AdminPick],
  template: `
    <ui-drawer [title]="(program() ? 'devAdmin.program.edit' : 'devAdmin.program.create') | transloco" [width]="720" (closed)="closed.emit()">
      <form class="form" id="program-form" (submit)="$event.preventDefault(); save()" data-test="program-form">
        @if (program() && +program()!.activeEnrolments > 0) { <p class="warn" data-test="program-future">{{ 'devAdmin.program.future' | transloco: { n: program()!.activeEnrolments } }}</p> }
        <ui-form-field #t [label]="'devAdmin.program.name' | transloco" [required]="true" [hint]="'devAdmin.program.nameHint' | transloco" [error]="submitted() && !title().trim() ? ('app.required' | transloco) : ''">
          <input [id]="t.controlId" maxlength="300" [value]="title()" (input)="title.set($any($event.target).value)" data-test="program-title" />
        </ui-form-field>
        <ui-form-field #d [label]="'devAdmin.course.description' | transloco">
          <textarea [id]="d.controlId" rows="3" maxlength="2000" [value]="description()" (input)="description.set($any($event.target).value)"></textarea>
        </ui-form-field>
        <h3>{{ 'devAdmin.program.courses' | transloco }}</h3>
        <p class="note">{{ 'devAdmin.program.coursesHint' | transloco }}</p>
        @if (lines().length) {
          <table>
            <thead><tr><th scope="col">{{ 'devAdmin.course.one' | transloco }}</th><th scope="col">{{ 'devAdmin.kind.label' | transloco }}</th><th scope="col">{{ 'devAdmin.program.days' | transloco }}</th><th><span class="ui-sr-only">{{ 'devAdmin.actions' | transloco }}</span></th></tr></thead>
            <tbody>
              @for (l of lines(); track l.id; let i = $index) {
                <tr data-test="program-line">
                  <td>{{ i + 1 }}. {{ l.title }}@if (l.archived) { <ui-status-badge tone="warn">{{ 'devAdmin.program.courseArchived' | transloco }}</ui-status-badge> }</td>
                  <td><select [attr.aria-label]="('devAdmin.kind.label' | transloco) + ': ' + l.title" (change)="patch(i, { kind: $any($event.target).value })" data-test="line-kind">
                    @for (x of ['mandatory', 'recommended']; track x) { <option [value]="x" [selected]="x === l.kind">{{ 'devAdmin.kind.' + x | transloco }}</option> }</select></td>
                  <td><input type="number" min="1" max="730" [value]="l.days" [attr.aria-label]="('devAdmin.program.days' | transloco) + ': ' + l.title" [attr.aria-invalid]="!daysOk(l) || null"
                             (input)="patch(i, { days: $any($event.target).value })" data-test="line-days" /></td>
                  <td class="row">
                    <button uiButton variant="ghost" size="sm" type="button" [disabled]="i === 0" (click)="up(i)" [attr.aria-label]="'devAdmin.program.up' | transloco: { title: l.title }" data-test="line-up"><ui-icon name="chevron-up" [size]="14" /></button>
                    <button uiButton variant="ghost" size="sm" type="button" (click)="remove(i)" [attr.aria-label]="'devAdmin.program.remove' | transloco: { title: l.title }" data-test="line-remove"><ui-icon name="x" [size]="14" /></button>
                  </td>
                </tr>
              }
            </tbody>
          </table>
        }
        @if (badDays()) { <p class="err" role="alert" data-test="program-days-bad">{{ 'devAdmin.daysBad' | transloco }}</p> }
        @if (lines().length < max) { <app-admin-pick [label]="'devAdmin.program.addCourse' | transloco" [search]="dir.courses" (picked)="add($event)" data-test="program-add" /> }
        @if (submitted() && !lines().length) { <p class="err" role="alert">{{ 'devAdmin.program.needCourse' | transloco }}</p> }
        @if (error()) { <p class="err" role="alert" data-test="program-error">{{ error() }}</p> }
      </form>
      <div uiDrawerActions class="row">
        <button uiButton variant="primary" type="submit" form="program-form" [disabled]="saving()" data-test="program-save">{{ 'app.save' | transloco }}</button>
        <button uiButton variant="ghost" type="button" (click)="closed.emit()">{{ 'app.cancel' | transloco }}</button>
      </div>
    </ui-drawer>
  `,
  styles: [ADMIN_STYLES, `table { border-collapse: collapse; font-size: 13px; } th, td { text-align: left; padding: 6px 8px 6px 0; border-bottom: 1px solid var(--ui-line); } th { color: var(--ui-mute); font-weight: 500; } input[type='number'] { width: 84px; }`],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ProgramForm implements OnInit {
  readonly program = input<LearningProgramDto | null>(null);
  readonly closed = output<void>();
  /** Збережено або застаріло: список треба перечитати. */
  readonly saved = output<void>();

  private readonly api = inject(DevelopmentService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly dir = inject(AdminDirectory);
  protected readonly max = MAX_COURSES;
  protected readonly title = signal('');
  protected readonly description = signal('');
  protected readonly lines = signal<Line[]>([]);
  protected readonly saving = signal(false);
  protected readonly submitted = signal(false);
  protected readonly error = signal('');
  protected readonly badDays = computed(() => this.lines().some((l) => !this.daysOk(l)));

  ngOnInit(): void {
    const p = this.program();
    if (!p) return;
    this.title.set(p.title);
    this.description.set(p.description ?? '');
    this.lines.set(p.courses.map((c) => ({ id: c.courseId, title: c.title, kind: c.kind, days: c.dueDays === null ? '' : String(c.dueDays), archived: c.courseStatus === 'archived' })));
  }

  protected daysOk(l: Line): boolean { return daysOk(numOrNull(l.days)); }
  protected patch(i: number, p: Partial<Line>): void { this.lines.update((ls) => ls.map((l, k) => (k === i ? { ...l, ...p } : l))); }
  protected remove(i: number): void { this.lines.update((ls) => ls.filter((_, k) => k !== i)); }
  protected up(i: number): void { this.lines.update((ls) => { const n = [...ls]; [n[i - 1], n[i]] = [n[i], n[i - 1]]; return n; }); }
  protected add(o: PickOption | null): void {
    if (o && !this.lines().some((l) => l.id === o.id)) this.lines.update((ls) => [...ls, { id: o.id, title: o.label, kind: 'mandatory', days: '', archived: false }]);
  }

  protected save(): void {
    this.submitted.set(true);
    if (this.saving() || !this.title().trim() || !this.lines().length || this.badDays()) return;
    const p = this.program();
    const body = {
      title: this.title().trim(), description: this.description().trim() || null, version: p?.version ?? null,
      courses: this.lines().map((l) => ({ courseId: l.id, kind: l.kind, dueDays: numOrNull(l.days) })),
    };
    this.saving.set(true);
    this.error.set('');
    (p ? this.api.updateLearningProgram({ id: p.id, body }, quiet()) : this.api.createLearningProgram({ body }, quiet())).subscribe({
      next: () => { this.saving.set(false); this.toast.success(this.i18n.translate('devAdmin.program.saved')); this.saved.emit(); },
      error: (e: unknown) => {
        this.saving.set(false);
        if (isStale(e)) { this.toast.error(this.i18n.translate('devAdmin.stale')); this.saved.emit(); return; }
        this.error.set(errorTitle(e) ?? this.i18n.translate('devAdmin.failed'));
      },
    });
  }
}
