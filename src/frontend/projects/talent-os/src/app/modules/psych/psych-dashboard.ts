import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { DashboardDto, PsychologyService } from 'api';
import { UiButton, UiPageHeader } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { PSYCH_STYLES, isUnavailable, kyivHm, num } from './psych-common';
import { PsychUnavailable } from './psych-unavailable';

/** Головна психолога: лічильники (БВ-10), розклад на сьогодні й найближчий запис. Без імен клієнтів. */
@Component({
  selector: 'app-psych-dashboard',
  imports: [TranslocoPipe, UiPageHeader, UiButton, RouterLink, KyivDatePipe, PsychUnavailable],
  template: `
    <ui-page-header [title]="'psych.dashboard.title' | transloco" [subtitle]="'psych.dashboard.subtitle' | transloco">
      <a uiButton routerLink="/psych/schedule" data-test="to-schedule">{{ 'psych.nav.schedule' | transloco }}</a>
      <a uiButton variant="primary" routerLink="/psych/consultations" [queryParams]="{ new: 1 }" data-test="to-new">{{ 'psych.consultations.new' | transloco }}</a>
    </ui-page-header>
    @if (unavailable()) {
      <app-psych-unavailable />
    } @else if (d(); as d) {
      <div class="grid4">
        <div class="card"><h3>{{ 'psych.dashboard.today' | transloco }}</h3><div class="kpi" data-test="kpi-today">{{ n(d.todayBookings) }}</div></div>
        <div class="card"><h3>{{ 'psych.dashboard.upcoming' | transloco }}</h3><div class="kpi" data-test="kpi-upcoming">{{ n(d.upcomingBookings) }}</div></div>
        <div class="card"><h3>{{ 'psych.dashboard.free' | transloco }}</h3><div class="kpi" data-test="kpi-free">{{ n(d.freeSlots) }}</div></div>
        <div class="card"><h3>{{ 'psych.dashboard.drafts' | transloco }}</h3><div class="kpi" data-test="kpi-drafts">{{ n(d.draftConsultations) }}</div></div>
      </div>
      <div class="card" style="margin-top: 16px" data-test="today-list">
        <h3>{{ 'psych.dashboard.todaySchedule' | transloco }}</h3>
        @if (d.today.length) {
          <ul class="list">
            @for (t of d.today; track t.slotId) {
              <li data-test="today-item">
                <strong>{{ hm(t.startsAt) }}–{{ hm(t.endsAt) }}</strong>
                <span class="ui-mute small"> · {{ (t.state === 'free' ? 'psych.dashboard.freeSlot' : 'psych.bookingStatus.' + t.state) | transloco }}
                  @if (t.state !== 'free') { · {{ 'psych.format.' + t.format | transloco }} }</span>
              </li>
            }
          </ul>
        } @else {
          <p class="ui-mute" data-test="today-empty">{{ 'psych.dashboard.todayEmpty' | transloco }}</p>
        }
      </div>
      @if (d.groups; as g) {
        <div class="grid2" style="margin-top: 16px">
          <div class="card" data-test="groups-upcoming">
            <h3>{{ 'psych.dashboard.groupsUpcoming' | transloco }}</h3>
            @for (e of g.upcoming; track e.id) {
              <div class="small" data-test="groups-upcoming-item"><strong>{{ e.startsAt | kyivDate: true }}</strong> · {{ e.title }}</div>
            } @empty { <p class="ui-mute">{{ 'psych.dashboard.groupsUpcomingEmpty' | transloco }}</p> }
          </div>
          <div class="card" data-test="groups-pending">
            <h3>{{ 'psych.dashboard.groupsPending' | transloco }} <span class="kpi small" data-test="groups-pending-count">{{ n(g.withoutSummaryCount) }}</span></h3>
            @for (e of g.withoutSummary; track e.id) {
              <div class="small" data-test="groups-pending-item"><strong>{{ e.startsAt | kyivDate }}</strong> · {{ e.title }}
                @if (e.overdue) { <span class="chip" data-test="groups-overdue">{{ 'psych.dashboard.groupsOverdue' | transloco }}</span> }</div>
            } @empty { <p class="ui-mute">{{ 'psych.dashboard.groupsPendingEmpty' | transloco }}</p> }
            <a uiButton size="sm" routerLink="/psych/groups" data-test="to-groups">{{ 'psych.dashboard.toGroups' | transloco }}</a>
          </div>
        </div>
      }
      <div class="card" style="margin-top: 16px">
        <h3>{{ 'psych.dashboard.next' | transloco }}</h3>
        <div data-test="next">{{ d.nextStartsAt ? (d.nextStartsAt | kyivDate: true) : ('psych.dashboard.noNext' | transloco) }}</div>
      </div>
    }
  `,
  styles: PSYCH_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class PsychDashboard implements OnInit {
  private readonly api = inject(PsychologyService);
  protected readonly d = signal<DashboardDto | null>(null);
  protected readonly unavailable = signal(false);
  protected readonly n = num;
  protected readonly hm = kyivHm;

  ngOnInit(): void {
    this.api.getPsychDashboard().subscribe({ next: (d) => this.d.set(d), error: (e) => this.unavailable.set(isUnavailable(e)) });
  }
}
