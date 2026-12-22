import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { AssessmentSessionDto, CompetencyModelSummaryDto, DevelopmentService } from 'api';
import { UiButton, UiDateInput, UiFormField } from 'ui';
import { ASSESSMENT_STYLES, ROLES, kyivPlus } from './assessments-common';

/** Створення й зміна сесії. Після запуску змінюються лише назва й дата завершення. */
@Component({
  selector: 'app-assessment-session-form',
  imports: [TranslocoPipe, RouterLink, UiFormField, UiButton, UiDateInput],
  template: `
    <form class="form" (submit)="$event.preventDefault(); save()">
      <ui-form-field [label]="'development.assessment.f.title' | transloco" [required]="true" #ft>
        <input [id]="ft.controlId" maxlength="200" [value]="title()" (input)="title.set($any($event.target).value)" data-test="as-f-title" />
      </ui-form-field>
      <ui-form-field [label]="'development.assessment.f.model' | transloco" [required]="true" #fm>
        <select [id]="fm.controlId" [disabled]="locked()" (change)="model.set($any($event.target).value)" data-test="as-f-model">
          <option value="">—</option>
          @for (m of models(); track m.id) { <option [value]="m.id" [selected]="m.id === model()">{{ m.title }}</option> }
        </select>
      </ui-form-field>
      @if (loaded() && models().length === 0) {
        <p class="notice" data-test="as-no-models">{{ 'development.assessment.noModels' | transloco }} <a routerLink="/development/assessments/models">{{ 'development.assessment.models.title' | transloco }}</a></p>
      }
      @if (sample()) { <p class="notice warn" data-test="as-sample">{{ 'development.assessment.models.sampleHint' | transloco }}</p> }
      <fieldset class="checks" [disabled]="locked()">
        <legend>{{ 'development.assessment.f.roles' | transloco }}</legend>
        @for (r of allRoles; track r) {
          <label><input type="checkbox" [checked]="roles().includes(r)" (change)="toggle(r)" [attr.data-test]="'as-f-role-' + r" /> {{ 'development.assessment.role.' + r | transloco }}</label>
        }
      </fieldset>
      <ui-form-field [label]="'development.assessment.f.endsOn' | transloco" [required]="true" [hint]="'development.assessment.f.endsOnHint' | transloco" #fe>
        <ui-date-input [inputId]="fe.controlId" [value]="endsOn()" (valueChange)="endsOn.set($event)" data-test="as-f-ends" />
      </ui-form-field>
      <div class="actions"><button uiButton variant="primary" type="submit" [disabled]="saving() || !valid()" data-test="as-f-save">{{ 'development.assessment.save' | transloco }}</button></div>
    </form>
  `,
  styles: ASSESSMENT_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class SessionForm implements OnInit {
  readonly session = input<AssessmentSessionDto | null>(null);
  readonly saved = output<AssessmentSessionDto>();
  private readonly api = inject(DevelopmentService);
  protected readonly allRoles = ROLES;
  protected readonly models = signal<Pick<CompetencyModelSummaryDto, 'id' | 'title' | 'isSample'>[]>([]);
  protected readonly loaded = signal(false);
  protected readonly title = signal('');
  protected readonly model = signal('');
  protected readonly roles = signal<string[]>([...ROLES]);
  protected readonly endsOn = signal(kyivPlus(21));
  protected readonly saving = signal(false);
  protected readonly locked = computed(() => this.session()?.status === 'active');
  protected readonly sample = computed(() => this.models().find((m) => m.id === this.model())?.isSample ?? false);
  protected readonly valid = computed(() => !!this.title().trim() && !!this.model() && this.roles().length > 0 && !!this.endsOn());

  ngOnInit(): void {
    const s = this.session();
    if (s) { this.title.set(s.title); this.model.set(s.modelId); this.roles.set(s.roles); this.endsOn.set(s.endsOn); }
    this.api.listCompetencyModels().subscribe({
      next: (l) => {
        const active = l.items.filter((m) => m.status === 'active');
        // Модель сесії могли вже архівувати: сесія її зберігає.
        const own = s && !active.some((m) => m.id === s.modelId) ? [{ id: s.modelId, title: s.modelTitle, isSample: s.modelIsSample }] : [];
        this.models.set([...own, ...active]);
        if (!s && active.length === 1) this.model.set(active[0].id);
        this.loaded.set(true);
      },
    });
  }

  protected toggle(r: string): void { this.roles.update((l) => (l.includes(r) ? l.filter((x) => x !== r) : [...l, r])); }

  protected save(): void {
    if (!this.valid() || this.saving()) return;
    this.saving.set(true);
    const s = this.session();
    const body = { title: this.title().trim(), modelId: this.model(), roles: this.roles(), endsOn: this.endsOn(), version: s?.version ?? null };
    (s ? this.api.updateAssessmentSession({ id: s.id, body }) : this.api.createAssessmentSession({ body })).subscribe({
      next: (r) => { this.saving.set(false); this.saved.emit(r); },
      error: () => this.saving.set(false),
    });
  }
}
