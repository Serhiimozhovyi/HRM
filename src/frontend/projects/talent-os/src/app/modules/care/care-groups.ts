import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { ConsentDto, MyGroupDto, PsychologyService } from 'api';
import { UiButton, UiDialog, UiEmptyState, UiIcon, UiPageHeader, UiStatusBadge, UiToastService } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { PSYCH_STYLES, isUnavailable, kyivHm, quiet, saveCalendar } from '../psych/psych-common';
import { PsychUnavailable } from '../psych/psych-unavailable';

/**
 * «Підтримка» → «Заходи» (TDD «Психологія, зріз 3», PR 3–4): анонси своєї аудиторії й власна участь; повний захід — лист очікування,
 * позиція в черзі, «Прийняти місце» до строку пропозиції.
 * Опис і посилання бекенд віддає лише зареєстрованому. Реєстрація — зі згодою (та сама, що для консультацій).
 */
@Component({
  selector: 'app-care-groups',
  imports: [TranslocoPipe, UiPageHeader, UiButton, UiStatusBadge, UiEmptyState, UiDialog, UiIcon, KyivDatePipe, RouterLink, PsychUnavailable],
  template: `
    <ui-page-header [title]="'care.groups.title' | transloco" [subtitle]="'care.groups.subtitle' | transloco">
      <a uiButton routerLink="/care" data-test="to-book">{{ 'care.bookings.book' | transloco }}</a>
      <a uiButton routerLink="/care/bookings" data-test="to-bookings">{{ 'care.nav.bookings' | transloco }}</a>
    </ui-page-header>

    @if (unavailable()) {
      <app-psych-unavailable />
    } @else if (off()) {
      <ui-empty-state icon="info" [title]="'care.groups.off' | transloco" data-test="groups-off" />
    } @else {
      <div class="notice" style="margin-bottom: 12px" data-test="privacy-note">{{ 'care.groups.privacy' | transloco }}</div>
      @if (loaded() && groups().length === 0) {
        <ui-empty-state icon="calendar" [title]="'care.groups.empty' | transloco" />
      }
      <ul class="list">
        @for (g of groups(); track g.id) {
          <li class="booking" data-test="group">
            <div class="grow">
              <strong>{{ g.title }}</strong> · {{ 'psych.groups.kind.' + g.kind | transloco }}
              <div class="small">{{ g.startsAt | kyivDate: true }} · {{ 'psych.format.' + g.format | transloco }}@if (g.location) { · {{ g.location }} }</div>
              @if (g.freeSeats !== null && !g.myStatus) {
                <div class="ui-mute small" data-test="seats">{{ 'care.groups.freeSeats' | transloco: { n: g.freeSeats } }}</div>
              }
              @if (g.description) { <div class="ui-mute small" data-test="description">{{ g.description }}</div> }
              @if (g.meetingLink; as link) {
                <div class="small"><a [href]="link" target="_blank" rel="noopener noreferrer" data-test="meeting-link">{{ 'care.bookings.link' | transloco }}</a></div>
              }
              @if (g.myStatus === 'waitlisted' && g.waitlistPosition) {
                <div class="small" data-test="position">{{ 'care.groups.position' | transloco: { n: g.waitlistPosition } }}</div>
              }
              @if (g.canAcceptOffer && g.offerExpiresAt) {
                <div class="small" data-test="offer-until">{{ 'care.groups.offerUntil' | transloco: { date: (g.offerExpiresAt | kyivDate), time: hm(g.offerExpiresAt) } }}</div>
              }
              @if (g.myStatus === 'registered' && !g.canCancel) {
                <div class="ui-mute small" data-test="too-late">{{ 'care.groups.tooLate' | transloco }}</div>
              }
            </div>
            @if (g.myStatus) {
              <ui-status-badge [tone]="g.myStatus === 'registered' || g.myStatus === 'attended' ? 'ok' : 'neutral'" data-test="my-status">
                {{ 'care.groups.my.' + g.myStatus | transloco }}</ui-status-badge>
            }
            @if (g.myStatus === 'registered' && g.status === 'announced') {
              <button uiButton size="sm" type="button" (click)="calendar(g)" [attr.title]="'care.calendar.note' | transloco" data-test="ics"><ui-icon name="calendar" /> {{ 'care.calendar.add' | transloco }}</button>
            }
            @if (g.canAcceptOffer) {
              <button uiButton size="sm" variant="primary" type="button" (click)="accept(g)" data-test="accept-offer">{{ 'care.groups.accept' | transloco }}</button>
            }
            @if (g.canRegister) {
              <button uiButton size="sm" variant="primary" type="button" (click)="openRegister(g)" data-test="register">
                {{ (g.freeSeats === 0 ? 'care.groups.joinWaitlist' : 'care.groups.register') | transloco }}</button>
            }
            @if (g.canCancel) {
              <button uiButton size="sm" variant="danger" type="button" (click)="confirmCancel.set(g)" data-test="cancel">{{ cancelKey(g) | transloco }}</button>
            }
          </li>
        }
      </ul>
    }

    @if (registering(); as g) {
      <ui-dialog [title]="'care.groups.registerTitle' | transloco" [closeLabel]="'app.close' | transloco" (closed)="registering.set(null)">
        <p>{{ 'care.groups.registerText' | transloco: { date: (g.startsAt | kyivDate), time: hm(g.startsAt) } }}</p>
        @if (g.freeSeats === 0) { <p class="small" data-test="waitlist-note">{{ 'care.groups.waitlistNote' | transloco }}</p> }
        @if (consent(); as c) {
          <p class="consent-text" data-test="consent-text">{{ c.text }}</p>
          <label class="row"><input type="checkbox" [checked]="accepted()" (change)="accepted.set($any($event.target).checked)" data-test="consent-check" />
            {{ 'care.booking.consentAccept' | transloco }}</label>
        }
        <ng-container uiDialogActions>
          <button uiButton type="button" (click)="registering.set(null)">{{ 'app.cancel' | transloco }}</button>
          <button uiButton variant="primary" type="button" [disabled]="!accepted() || !consent()" (click)="register(g)" data-test="register-confirm">
            {{ 'care.groups.register' | transloco }}</button>
        </ng-container>
      </ui-dialog>
    }

    @if (confirmCancel(); as g) {
      <ui-dialog [title]="'care.groups.cancelTitle' | transloco" [closeLabel]="'app.close' | transloco" (closed)="confirmCancel.set(null)">
        <p>{{ 'care.groups.cancelText' | transloco: { date: (g.startsAt | kyivDate), time: hm(g.startsAt) } }}</p>
        <ng-container uiDialogActions>
          <button uiButton type="button" (click)="confirmCancel.set(null)">{{ 'app.cancel' | transloco }}</button>
          <button uiButton variant="danger" type="button" (click)="cancel(g)" data-test="cancel-confirm">{{ cancelKey(g) | transloco }}</button>
        </ng-container>
      </ui-dialog>
    }
  `,
  styles: `${PSYCH_STYLES}
    .consent-text { font-size: 13px; color: var(--ui-ink-2); white-space: pre-line; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CareGroups implements OnInit {
  private readonly api = inject(PsychologyService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  protected readonly groups = signal<MyGroupDto[]>([]);
  protected readonly loaded = signal(false);
  protected readonly unavailable = signal(false);
  protected readonly off = signal(false);
  protected readonly consent = signal<ConsentDto | null>(null);
  protected readonly accepted = signal(false);
  protected readonly registering = signal<MyGroupDto | null>(null);
  protected readonly confirmCancel = signal<MyGroupDto | null>(null);
  protected readonly hm = kyivHm;

  ngOnInit(): void { this.load(); }

  private load(): void {
    this.api.listMyPsychGroups({}, quiet()).subscribe({
      next: (g) => { this.groups.set(g); this.loaded.set(true); },
      error: (e: unknown) => {
        this.loaded.set(true);
        this.unavailable.set(isUnavailable(e));
        this.off.set(e instanceof HttpErrorResponse && e.status === 404);
      },
    });
  }

  protected openRegister(g: MyGroupDto): void {
    this.accepted.set(false);
    this.registering.set(g);
    if (!this.consent()) this.api.getPsychConsent().subscribe({ next: (c) => this.consent.set(c), error: () => undefined });
  }

  protected register(g: MyGroupDto): void {
    const c = this.consent();
    if (!c) return;
    this.registering.set(null);
    this.api.registerMyPsychGroup({ id: g.id, body: { consentVersion: c.version } }).subscribe({
      next: (r) => {
        this.toast.success(this.i18n.translate(r.myStatus === 'waitlisted' ? 'care.groups.queued' : 'care.groups.registered'));
        this.load();
      },
      error: () => this.load(),
    });
  }

  /** Скасування участі, вихід з листа очікування чи відмова від запропонованого місця — різні підписи. */
  protected cancelKey(g: MyGroupDto): string {
    if (g.myStatus === 'waitlisted') return 'care.groups.leaveWaitlist';
    if (g.myStatus === 'offered') return 'care.groups.declineOffer';
    return 'care.groups.cancel';
  }

  protected accept(g: MyGroupDto): void {
    this.api.acceptMyPsychGroupOffer({ id: g.id }).subscribe({
      next: () => { this.toast.success(this.i18n.translate('care.groups.registered')); this.load(); },
      error: () => this.load(),
    });
  }

  protected calendar(g: MyGroupDto): void {
    this.api.getMyPsychGroupCalendar({ id: g.id }).subscribe({ next: saveCalendar, error: () => this.load() });
  }

  protected cancel(g: MyGroupDto): void {
    this.confirmCancel.set(null);
    this.api.cancelMyPsychGroup({ id: g.id }).subscribe({
      next: () => { this.toast.success(this.i18n.translate('care.groups.cancelled')); this.load(); },
      error: () => this.load(),
    });
  }
}
