import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { MyBookingDto, MyGroupDto, PsychologyService } from 'api';
import { UiButton, UiDialog, UiEmptyState, UiIcon, UiPageHeader, UiStatusBadge, UiToastService } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { BOOKING_TONE, PSYCH_STYLES, isUnavailable, kyivHm, quiet, saveCalendar } from '../psych/psych-common';
import { PsychUnavailable } from '../psych/psych-unavailable';
import { MyGroupFeedback } from './my-group-feedback';

/** «Мої записи»: лише власні записи працівника; скасування й перенесення — у межах `psych.booking.cancel-min-hours` (`canChange`). */
@Component({
  selector: 'app-my-bookings',
  imports: [TranslocoPipe, UiPageHeader, UiButton, UiStatusBadge, UiEmptyState, UiDialog, UiIcon, KyivDatePipe, RouterLink, PsychUnavailable, MyGroupFeedback],
  template: `
    <ui-page-header [title]="'care.bookings.title' | transloco" [subtitle]="'care.bookings.subtitle' | transloco">
      <a uiButton variant="primary" routerLink="/care" data-test="to-book">{{ 'care.bookings.book' | transloco }}</a>
    </ui-page-header>

    @if (unavailable()) {
      <app-psych-unavailable />
    } @else {
      <div class="notice" style="margin-bottom: 12px" data-test="privacy-note">{{ 'care.privacy' | transloco }}</div>
      <app-my-group-feedback />
      @if (hasCalendar()) { <p class="ui-mute small" data-test="calendar-note">{{ 'care.calendar.note' | transloco }}</p> }
      @if (loaded() && bookings().length === 0) {
        <ui-empty-state icon="calendar" [title]="'care.bookings.empty' | transloco" />
      }
      <ul class="list">
        @for (b of bookings(); track b.id) {
          <li class="booking" data-test="booking">
            <div class="grow">
              <strong>{{ b.startsAt | kyivDate: true }}</strong> · {{ 'psych.format.' + b.format | transloco }}
              <div class="ui-mute small">{{ b.staffName }}@if (b.staffOffice) { · {{ b.staffOffice }} }</div>
              @if (b.meetingLink; as link) {
                <div class="small"><a [href]="link" target="_blank" rel="noopener noreferrer" data-test="meeting-link">{{ 'care.bookings.link' | transloco }}</a></div>
              }
              @if (b.request) { <div class="ui-mute small">{{ 'care.bookings.myRequest' | transloco }}: {{ b.request }}</div> }
              @if (b.status === 'booked' && !b.canChange) {
                <div class="ui-mute small" data-test="too-late">{{ 'care.bookings.tooLate' | transloco }}</div>
              }
            </div>
            <ui-status-badge [tone]="tone(b.status)">{{ 'psych.bookingStatus.' + b.status | transloco }}</ui-status-badge>
            @if (b.status === 'booked') {
              <button uiButton size="sm" type="button" (click)="bookingCalendar(b)" data-test="ics"><ui-icon name="calendar" /> {{ 'care.calendar.add' | transloco }}</button>
            }
            @if (b.status === 'booked' && b.canChange) {
              <button uiButton size="sm" type="button" (click)="reschedule(b)" data-test="reschedule">{{ 'care.bookings.reschedule' | transloco }}</button>
              <button uiButton size="sm" variant="danger" type="button" (click)="confirmCancel.set(b)" data-test="cancel">{{ 'care.bookings.cancel' | transloco }}</button>
            }
          </li>
        }
      </ul>
      @if (myGroups().length > 0) {
        <h2 class="section-title" data-test="groups-section">{{ 'care.groups.section' | transloco }}</h2>
        <ul class="list">
          @for (g of myGroups(); track g.id) {
            <li class="booking" data-test="my-group">
              <div class="grow">
                <strong>{{ g.startsAt | kyivDate: true }}</strong> · {{ 'psych.format.' + g.format | transloco }} · {{ g.title }}
                @if (g.meetingLink; as link) {
                  <div class="small"><a [href]="link" target="_blank" rel="noopener noreferrer" data-test="group-link">{{ 'care.bookings.link' | transloco }}</a></div>
                }
                @if (g.myStatus === 'waitlisted' && g.waitlistPosition) {
                  <div class="small" data-test="group-position">{{ 'care.groups.position' | transloco: { n: g.waitlistPosition } }}</div>
                }
                @if (g.canAcceptOffer && g.offerExpiresAt) {
                  <div class="small" data-test="group-offer-until">{{ 'care.groups.offerUntil' | transloco: { date: (g.offerExpiresAt | kyivDate), time: hm(g.offerExpiresAt) } }}</div>
                }
              </div>
              <ui-status-badge [tone]="g.myStatus === 'registered' || g.myStatus === 'attended' ? 'ok' : 'neutral'">{{ 'care.groups.my.' + g.myStatus | transloco }}</ui-status-badge>
              @if (g.myStatus === 'registered' && g.status === 'announced') {
                <button uiButton size="sm" type="button" (click)="groupCalendar(g)" data-test="group-ics"><ui-icon name="calendar" /> {{ 'care.calendar.add' | transloco }}</button>
              }
              @if (g.canAcceptOffer) {
                <button uiButton size="sm" variant="primary" type="button" (click)="acceptOffer(g)" data-test="group-accept">{{ 'care.groups.accept' | transloco }}</button>
              }
              <a uiButton size="sm" routerLink="/care/groups" data-test="to-groups">{{ 'care.groups.all' | transloco }}</a>
            </li>
          }
        </ul>
      }
    }

    @if (confirmCancel(); as b) {
      <ui-dialog [title]="'care.bookings.cancelTitle' | transloco" [closeLabel]="'app.close' | transloco" (closed)="confirmCancel.set(null)">
        <p>{{ 'care.bookings.cancelText' | transloco: { date: (b.startsAt | kyivDate), time: hm(b.startsAt) } }}</p>
        <ng-container uiDialogActions>
          <button uiButton type="button" (click)="confirmCancel.set(null)">{{ 'app.cancel' | transloco }}</button>
          <button uiButton variant="danger" type="button" (click)="cancel(b)" data-test="cancel-confirm">{{ 'care.bookings.cancel' | transloco }}</button>
        </ng-container>
      </ui-dialog>
    }
  `,
  styles: `${PSYCH_STYLES}
    .section-title { font-size: 15px; margin: 20px 0 8px; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class MyBookings implements OnInit {
  private readonly api = inject(PsychologyService);
  private readonly router = inject(Router);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  protected readonly bookings = signal<MyBookingDto[]>([]);
  protected readonly myGroups = signal<MyGroupDto[]>([]);
  protected readonly loaded = signal(false);
  protected readonly unavailable = signal(false);
  protected readonly confirmCancel = signal<MyBookingDto | null>(null);
  protected readonly hm = kyivHm;
  protected readonly hasCalendar = computed(() =>
    this.bookings().some((b) => b.status === 'booked') || this.myGroups().some((g) => g.myStatus === 'registered' && g.status === 'announced'));

  ngOnInit(): void { this.load(); }

  protected tone(status: string) { return BOOKING_TONE[status] ?? 'neutral'; }

  private load(): void {
    this.api.listMyPsychBookings().subscribe({
      next: (b) => { this.bookings.set(b); this.loaded.set(true); },
      error: (e) => { this.loaded.set(true); this.unavailable.set(isUnavailable(e)); },
    });
    // Заходи (тогл psych.groups.self-registration): вимкнено — 404, тоді розділу просто немає.
    this.api.listMyPsychGroups({}, quiet()).subscribe({
      next: (g) => this.myGroups.set(g.filter((x) => !!x.myStatus)),
      error: () => this.myGroups.set([]),
    });
  }

  protected reschedule(b: MyBookingDto): void {
    void this.router.navigate(['/care'], { queryParams: { reschedule: b.id } });
  }

  protected cancel(b: MyBookingDto): void {
    this.confirmCancel.set(null);
    this.api.cancelMyPsychBooking({ id: b.id }).subscribe({
      next: () => { this.toast.success(this.i18n.translate('care.bookings.cancelled')); this.load(); },
      error: () => this.load(),
    });
  }

  protected bookingCalendar(b: MyBookingDto): void {
    this.api.getMyPsychBookingCalendar({ id: b.id }).subscribe({ next: saveCalendar, error: () => this.load() });
  }

  protected groupCalendar(g: MyGroupDto): void {
    this.api.getMyPsychGroupCalendar({ id: g.id }).subscribe({ next: saveCalendar, error: () => this.load() });
  }

  /** Прийняти запропоноване з листа очікування місце (PR 4) до строку пропозиції. */
  protected acceptOffer(g: MyGroupDto): void {
    this.api.acceptMyPsychGroupOffer({ id: g.id }).subscribe({
      next: () => { this.toast.success(this.i18n.translate('care.groups.registered')); this.load(); },
      error: () => this.load(),
    });
  }
}
