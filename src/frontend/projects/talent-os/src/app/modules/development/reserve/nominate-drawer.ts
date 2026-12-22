import { ChangeDetectionStrategy, Component, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, ReserveNominationDto } from 'api';
import { UiBadgeTone, UiButton, UiDrawer, UiFormField, UiToastService } from 'ui';
import { DEV_STYLES, DevErrors, DevLookups, PickOption, quiet } from '../team/dev-common';
import { EntityPicker } from '../team/entity-picker';

export const READINESS = ['ready_now', 'one_year', 'over_one_year'] as const;
export const READINESS_TONES: Record<string, UiBadgeTone> = { ready_now: 'ok', one_year: 'accent', over_one_year: 'neutral' };

/** Номінація наступника. Ні працівник, ні наставник нічого не отримують і в системі цього не бачать. */
@Component({
  selector: 'app-nominate-drawer',
  imports: [TranslocoPipe, UiDrawer, UiButton, UiFormField, EntityPicker],
  template: `
    <ui-drawer [title]="'devTeam.nominate.title' | transloco" [subtitle]="positionName()" [width]="560" (closed)="closed.emit()">
      <form id="nominate" class="form" (submit)="$event.preventDefault(); save()">
        <p class="hint" data-test="secret-hint">{{ 'devTeam.nominate.secret' | transloco }}</p>
        <ui-form-field #p [label]="'devTeam.person.title' | transloco" [required]="true" [hint]="'devTeam.nominate.personHint' | transloco" [error]="submitted() && !person() ? ('devTeam.pick.needPerson' | transloco) : ''">
          <app-entity-picker [inputId]="p.controlId" [search]="lookups.people" [placeholder]="'devTeam.pick.person' | transloco" [(value)]="person" data-test="nominee" />
        </ui-form-field>
        <ui-form-field #r [label]="'devTeam.nomination.readiness' | transloco" [required]="true" [error]="submitted() && !readiness() ? ('app.required' | transloco) : ''">
          <select [id]="r.controlId" (change)="readiness.set($any($event.target).value)" data-test="readiness">
            <option value="">{{ 'devTeam.nominate.chooseReadiness' | transloco }}</option>
            @for (x of readinessAll; track x) { <option [value]="x">{{ 'devTeam.readiness.' + x | transloco }}</option> }
          </select>
        </ui-form-field>
        <ui-form-field #j [label]="'devTeam.nomination.justification' | transloco" [required]="true" [error]="submitted() && !justification().trim() ? ('app.required' | transloco) : ''">
          <textarea [id]="j.controlId" rows="5" maxlength="2000" [value]="justification()" (input)="justification.set($any($event.target).value)" data-test="justification"></textarea>
        </ui-form-field>
        <ui-form-field #m [label]="'devTeam.nomination.mentor' | transloco" [hint]="'devTeam.nomination.mentorHint' | transloco">
          <app-entity-picker [inputId]="m.controlId" [search]="lookups.people" [placeholder]="'devTeam.pick.person' | transloco" [(value)]="mentor" />
        </ui-form-field>
        @if (error()) { <p class="error" role="alert" data-test="nominate-error">{{ error() }}</p> }
      </form>
      <div uiDrawerActions class="row">
        <button uiButton variant="primary" type="submit" form="nominate" [disabled]="busy()" data-test="nominate-save">{{ 'devTeam.nominate.save' | transloco }}</button>
        <button uiButton variant="ghost" type="button" (click)="closed.emit()">{{ 'app.cancel' | transloco }}</button>
      </div>
    </ui-drawer>
  `,
  styles: DEV_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class NominateDrawer {
  readonly keyPositionId = input.required<string>();
  readonly positionName = input('');
  readonly closed = output<void>();
  readonly saved = output<ReserveNominationDto>();

  private readonly api = inject(DevelopmentService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly errors = inject(DevErrors);
  protected readonly lookups = inject(DevLookups);
  protected readonly readinessAll = READINESS;
  protected readonly person = signal<PickOption | null>(null);
  protected readonly mentor = signal<PickOption | null>(null);
  protected readonly readiness = signal('');
  protected readonly justification = signal('');
  protected readonly submitted = signal(false);
  protected readonly busy = signal(false);
  protected readonly error = signal('');

  protected save(): void {
    this.submitted.set(true);
    const person = this.person();
    const justification = this.justification().trim();
    if (!person || !this.readiness() || !justification || this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    this.api.createReserveNomination({
      body: { keyPositionId: this.keyPositionId(), personId: person.id, readiness: this.readiness(), justification, mentorPersonId: this.mentor()?.id ?? null },
    }, quiet()).subscribe({
      next: (n) => { this.toast.success(this.i18n.translate('devTeam.nominate.done')); this.saved.emit(n); },
      error: (e: unknown) => { this.busy.set(false); this.error.set(this.errors.isConflict(e) ? this.i18n.translate('devTeam.nominate.again') : this.errors.text(e)); },
    });
  }
}
