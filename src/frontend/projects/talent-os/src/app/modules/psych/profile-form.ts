import { ChangeDetectionStrategy, Component, effect, input, output, signal } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { StaffDto, UpdateStaffRequest } from 'api';
import { UiButton, UiFormField } from 'ui';
import { FORMATS, PSYCH_STYLES, trimOrNull } from './psych-common';

/** Форма профілю психолога (ім'я, формати, кабінет, «про себе») — для власного профілю й для головного. */
@Component({
  selector: 'app-profile-form',
  imports: [TranslocoPipe, UiFormField, UiButton],
  template: `
    <form class="card form" (submit)="$event.preventDefault(); submit()" novalidate>
      <ui-form-field #n [label]="'psych.profile.name' | transloco" [required]="true">
        <input [id]="n.controlId" maxlength="200" [value]="name()" (input)="name.set($any($event.target).value)" data-test="profile-name" />
      </ui-form-field>
      <fieldset class="fs">
        <legend class="ui-mute small">{{ 'psych.profile.formats' | transloco }}</legend>
        @for (f of formats; track f) {
          <label class="row"><input type="checkbox" [checked]="chosen().includes(f)" (change)="toggle(f)" [attr.data-test]="'profile-format-' + f" /> {{ 'psych.format.' + f | transloco }}</label>
        }
      </fieldset>
      <ui-form-field #o [label]="'psych.profile.office' | transloco">
        <input [id]="o.controlId" maxlength="300" [value]="office()" (input)="office.set($any($event.target).value)" data-test="profile-office" />
      </ui-form-field>
      <ui-form-field #a [label]="'psych.profile.about' | transloco" [hint]="'psych.profile.aboutHint' | transloco">
        <textarea [id]="a.controlId" maxlength="2000" [value]="about()" (input)="about.set($any($event.target).value)" data-test="profile-about"></textarea>
      </ui-form-field>
      <div class="row">
        <button uiButton variant="primary" type="submit" [disabled]="!name().trim() || chosen().length === 0" data-test="profile-save">{{ 'app.save' | transloco }}</button>
        @if (cancellable()) { <button uiButton variant="ghost" type="button" (click)="cancelled.emit()">{{ 'app.cancel' | transloco }}</button> }
      </div>
    </form>
  `,
  styles: `${PSYCH_STYLES} .fs { border: 0; padding: 0; margin: 0; display: flex; gap: 14px; align-items: center; flex-wrap: wrap; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ProfileForm {
  readonly staff = input.required<StaffDto>();
  readonly cancellable = input(false);
  readonly saved = output<UpdateStaffRequest>();
  readonly cancelled = output<void>();

  protected readonly formats = FORMATS;
  protected readonly name = signal('');
  protected readonly chosen = signal<string[]>([]);
  protected readonly office = signal('');
  protected readonly about = signal('');

  constructor() {
    effect(() => {
      const s = this.staff();
      this.name.set(s.displayName); this.chosen.set([...s.formats]); this.office.set(s.officeLocation ?? ''); this.about.set(s.about ?? '');
    });
  }

  protected toggle(f: string): void { this.chosen.update((l) => (l.includes(f) ? l.filter((x) => x !== f) : [...l, f])); }

  protected submit(): void {
    if (!this.name().trim() || this.chosen().length === 0) return;
    this.saved.emit({ displayName: this.name().trim(), formats: this.chosen(), officeLocation: trimOrNull(this.office()), about: trimOrNull(this.about()) });
  }
}
