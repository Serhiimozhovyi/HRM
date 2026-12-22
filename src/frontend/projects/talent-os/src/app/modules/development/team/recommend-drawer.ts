import { ChangeDetectionStrategy, Component, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService } from 'api';
import { UiButton, UiDateInput, UiDrawer, UiFormField, UiToastService } from 'ui';
import { DEV_STYLES, DevErrors, DevLookups, PickOption, quiet, today } from './dev-common';
import { EntityPicker } from './entity-picker';

/** Порекомендувати курс одному чи кільком працівникам (необов'язкове навчання, за потреби зі строком). */
@Component({
  selector: 'app-recommend-drawer',
  imports: [TranslocoPipe, UiDrawer, UiButton, UiFormField, UiDateInput, EntityPicker],
  template: `
    <ui-drawer [title]="'devTeam.recommend.title' | transloco" [subtitle]="'devTeam.recommend.count' | transloco: { n: people().length }" [width]="520" (closed)="closed.emit()">
      <form id="recommend-form" class="form" (submit)="$event.preventDefault(); save()">
        <p class="hint">{{ names() }}</p>
        <ui-form-field #c [label]="'devTeam.recommend.course' | transloco" [required]="true" [error]="submitted() && !course() ? ('devTeam.recommend.needCourse' | transloco) : ''">
          <app-entity-picker [inputId]="c.controlId" [search]="lookups.courses" [min]="0" [placeholder]="'devTeam.pick.course' | transloco" [(value)]="course" />
        </ui-form-field>
        <ui-form-field #d [label]="'devTeam.recommend.due' | transloco" [hint]="'devTeam.recommend.dueHint' | transloco">
          <ui-date-input [inputId]="d.controlId" [min]="today" [value]="due()" (valueChange)="due.set($event)" />
        </ui-form-field>
        @if (error()) { <p class="error" role="alert" data-test="rec-error">{{ error() }}</p> }
      </form>
      <div uiDrawerActions class="row">
        <button uiButton variant="primary" type="submit" form="recommend-form" [disabled]="busy()" data-test="rec-save">{{ 'devTeam.recommend.save' | transloco }}</button>
        <button uiButton variant="ghost" type="button" (click)="closed.emit()">{{ 'app.cancel' | transloco }}</button>
      </div>
    </ui-drawer>
  `,
  styles: DEV_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RecommendDrawer {
  readonly people = input.required<readonly PickOption[]>();
  readonly closed = output<void>();
  readonly saved = output<void>();

  private readonly api = inject(DevelopmentService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly errors = inject(DevErrors);
  protected readonly lookups = inject(DevLookups);
  protected readonly today = today();
  protected readonly course = signal<PickOption | null>(null);
  protected readonly due = signal('');
  protected readonly submitted = signal(false);
  protected readonly busy = signal(false);
  protected readonly error = signal('');

  protected names(): string { return this.people().map((p) => p.label).join(', '); }

  protected save(): void {
    this.submitted.set(true);
    const course = this.course();
    if (!course || this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    this.api.recommendLearning({ body: { courseId: course.id, personIds: this.people().map((p) => p.id), dueOn: this.due() || null } }, quiet()).subscribe({
      next: (r) => {
        const created = Number(r.created), skipped = Number(r.skipped);
        const note = skipped > 0 ? this.i18n.translate('devTeam.recommend.skipped', { n: skipped }) : undefined;
        if (created > 0) this.toast.success(this.i18n.translate('devTeam.recommend.done', { n: created }), note);
        else this.toast.info(this.i18n.translate('devTeam.recommend.nobody'), note);
        this.saved.emit();
      },
      error: (e: unknown) => { this.busy.set(false); this.error.set(this.errors.text(e)); },
    });
  }
}
