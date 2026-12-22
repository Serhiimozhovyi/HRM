import { ChangeDetectionStrategy, Component, computed, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, LearningProgramDto, LearningProgramEnrolResultDto } from 'api';
import { UiButton, UiDateInput, UiDrawer, UiFormField, UiToastService } from 'ui';
import { ADMIN_STYLES, AdminDirectory, PickOption, errorTitle, kyivToday, quiet } from '../admin/admin-common';
import { AdminPick } from '../admin/admin-parts';

const MAX_PEOPLE = 100;
const shift = (day: string, n: number) => new Date(Date.parse(day) + n * 86_400_000).toISOString().slice(0, 10);

/** Записати людей на програму: кожен отримає всі її курси, строки рахуються від дня старту. */
@Component({
  selector: 'app-enrol-form',
  imports: [TranslocoPipe, UiDrawer, UiButton, UiFormField, UiDateInput, AdminPick],
  template: `
    <ui-drawer [title]="'devAdmin.enrolment.title' | transloco" [subtitle]="program().title" [width]="560" (closed)="closed.emit()">
      <form class="form" id="enrol-form" (submit)="$event.preventDefault(); save()" data-test="enrol-form">
        @if (people().length < max) {
          <app-admin-pick [label]="'devAdmin.enrolment.add' | transloco" [min]="3" [search]="dir.people" [error]="submitted() && !people().length ? ('devAdmin.enrolment.need' | transloco) : ''"
                          (picked)="add($event)" data-test="enrol-person" />
        }
        @if (people().length) {
          <ul data-test="enrol-people">
            @for (p of people(); track p.id) {
              <li>{{ p.label }} <span class="ui-mute">{{ p.hint }}</span>
                <button uiButton variant="ghost" size="sm" type="button" (click)="remove(p.id)" [attr.aria-label]="('devAdmin.remove' | transloco) + ': ' + p.label">{{ 'devAdmin.remove' | transloco }}</button></li>
            }
          </ul>
        }
        <ui-form-field #d [label]="'devAdmin.enrolment.startedOn' | transloco" [hint]="'devAdmin.enrolment.startedHint' | transloco" [error]="dateBad() ? ('devAdmin.enrolment.startedBad' | transloco) : ''">
          <ui-date-input [inputId]="d.controlId" [value]="startedOn()" [min]="from" [max]="to" (valueChange)="startedOn.set($event)" data-test="enrol-start" />
        </ui-form-field>
        @if (error()) { <p class="err" role="alert" data-test="enrol-error">{{ error() }}</p> }
      </form>
      <div uiDrawerActions class="row">
        <button uiButton variant="primary" type="submit" form="enrol-form" [disabled]="saving()" data-test="enrol-save">{{ 'devAdmin.enrolment.save' | transloco }}</button>
        <button uiButton variant="ghost" type="button" (click)="closed.emit()">{{ 'app.cancel' | transloco }}</button>
      </div>
    </ui-drawer>
  `,
  styles: [ADMIN_STYLES, `ul { list-style: none; margin: 0; padding: 0; font-size: 13px; } li { display: flex; gap: 8px; align-items: center; border-bottom: 1px solid var(--ui-line); padding: 4px 0; } li button { margin-left: auto; }`],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class EnrolForm {
  readonly program = input.required<LearningProgramDto>();
  readonly closed = output<void>();
  readonly saved = output<void>();

  private readonly api = inject(DevelopmentService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly dir = inject(AdminDirectory);
  protected readonly max = MAX_PEOPLE;
  private readonly today = kyivToday();
  protected readonly from = shift(this.today, -30);
  protected readonly to = shift(this.today, 365);
  protected readonly people = signal<PickOption[]>([]);
  protected readonly startedOn = signal(this.today);
  protected readonly saving = signal(false);
  protected readonly submitted = signal(false);
  protected readonly error = signal('');
  protected readonly dateBad = computed(() => !this.startedOn() || this.startedOn() < this.from || this.startedOn() > this.to);

  protected add(p: PickOption | null): void { if (p && !this.people().some((x) => x.id === p.id)) this.people.update((l) => [...l, p]); }
  protected remove(id: string): void { this.people.update((l) => l.filter((p) => p.id !== id)); }

  protected save(): void {
    this.submitted.set(true);
    if (this.saving() || !this.people().length || this.dateBad()) return;
    this.saving.set(true);
    this.error.set('');
    this.api.enrolLearningProgram({ id: this.program().id, body: { personIds: this.people().map((p) => p.id), startedOn: this.startedOn() } }, quiet()).subscribe({
      next: (r) => { this.saving.set(false); this.toast.success(this.i18n.translate('devAdmin.enrolment.done', { n: r.created }), this.details(r)); this.saved.emit(); },
      error: (e: unknown) => { this.saving.set(false); this.error.set(errorTitle(e) ?? this.i18n.translate('devAdmin.failed')); },
    });
  }

  /** Кого й що пропущено: інакше «записано 3 з 5» лишалося б без пояснення. */
  private details(r: LearningProgramEnrolResultDto): string | undefined {
    const parts = (['alreadyEnrolled', 'inactive', 'skippedCourses', 'existingAssignments'] as const).filter((k) => Number(r[k]) > 0)
      .map((k) => this.i18n.translate(`devAdmin.enrolment.result.${k}`, { n: r[k] }));
    return parts.length ? parts.join(' ') : undefined;
  }
}
