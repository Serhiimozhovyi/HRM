import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { PsychologyService, StaffDto, UpdateStaffRequest } from 'api';
import { UiPageHeader, UiToastService } from 'ui';
import { PSYCH_STYLES, isUnavailable } from './psych-common';
import { ProfileForm } from './profile-form';
import { PsychUnavailable } from './psych-unavailable';

/** Мій профіль: так працівник бачить психолога під час запису (ім'я, формати, місце прийому, «про себе»). */
@Component({
  selector: 'app-my-profile',
  imports: [TranslocoPipe, UiPageHeader, ProfileForm, PsychUnavailable],
  template: `
    <ui-page-header [title]="'psych.profile.title' | transloco" [subtitle]="'psych.profile.subtitle' | transloco" />
    @if (unavailable()) {
      <app-psych-unavailable />
    } @else if (me(); as s) {
      <app-profile-form [staff]="s" (saved)="save($event)" />
    }
  `,
  styles: PSYCH_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class MyProfile implements OnInit {
  private readonly api = inject(PsychologyService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly me = signal<StaffDto | null>(null);
  protected readonly unavailable = signal(false);

  ngOnInit(): void {
    this.api.getMyPsychProfile().subscribe({ next: (s) => this.me.set(s), error: (e) => this.unavailable.set(isUnavailable(e)) });
  }

  protected save(body: UpdateStaffRequest): void {
    this.api.updateMyPsychProfile({ body }).subscribe((s) => { this.me.set(s); this.toast.success(this.i18n.translate('psych.profile.saved')); });
  }
}
