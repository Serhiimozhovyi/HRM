import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { ManagerCabinetService, PersonCardDto } from 'api';
import { UiButton, UiEmptyState, UiPageHeader } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { PERMISSIONS } from '../../core/permissions';
import { PersonPanel } from '../development/team/person-panel';
import { HrRequestsFeatures } from '../hr-requests/hr-requests-features';
import { ABSENCE_STYLES, MANAGER_STYLES, absenceKind, has, kyivToday, quiet, rate, years } from '../manager/manager-common';

/**
 * Картка працівника (`/people/:id`): робота, найближчі строки, відсутності й призначення в межах області.
 * Блок без дозволу сервер не повертає, тож тут його просто немає. Контактів і фото немає, доки їх не віддає 1С.
 */
@Component({
  selector: 'app-person-page',
  imports: [RouterLink, TranslocoPipe, KyivDatePipe, UiPageHeader, UiButton, UiEmptyState, PersonPanel],
  template: `
    @if (data(); as d) {
      <ui-page-header [title]="d.fullName" [subtitle]="d.positionName + ' · ' + d.departmentPath[d.departmentPath.length - 1]">
        @if (d.onboardingCaseId; as cid) { <a uiButton [routerLink]="['/onboarding', cid]" data-test="person-onboarding">{{ 'people.card.onboarding' | transloco }}</a> }
        @if (d.exitCaseId; as cid) { <a uiButton [routerLink]="['/offboarding', cid]" data-test="person-exit">{{ 'people.card.exit' | transloco }}</a> }
        @if (canLearning) { <button uiButton type="button" (click)="learning.set(true)" data-test="person-learning">{{ 'people.card.learning' | transloco }}</button> }
        @if (canRequest()) {
          <a uiButton variant="primary" routerLink="/hr-requests/new" [queryParams]="{ personId: d.personId, search: d.fullName }" data-test="person-hr-request">{{ 'people.card.hrRequest' | transloco }}</a>
        }
      </ui-page-header>

      <div class="marks">
        @if (d.absence; as a) { <span [class]="'chip abs k-' + kind(a.kind)" data-test="person-absent">{{ 'manager.team.absentUntil' | transloco: { kind: ('manager.absenceKind.' + kind(a.kind) | transloco), date: (a.until | kyivDate) } }}</span> }
        @if (d.onboardingCaseId) { <span class="chip warn">{{ 'manager.team.onAdaptation' | transloco }}</span> }
        @if (d.exitCaseId) { <span class="chip bad">{{ 'people.card.leaving' | transloco }}</span> }
      </div>

      <div class="cols">
        <div class="stack">
          <section class="card" data-test="person-work">
            <h2>{{ 'people.card.work' | transloco }}</h2>
            <dl>
              <dt>{{ 'manager.team.columns.position' | transloco }}</dt><dd>{{ d.positionName }}</dd>
              <dt>{{ 'manager.team.columns.department' | transloco }}</dt><dd>{{ d.departmentPath.join(' / ') }}</dd>
              <dt>{{ 'people.card.head' | transloco }}</dt><dd data-test="person-head">{{ d.headName ?? '—' }}</dd>
              <dt>{{ 'people.card.companyStart' | transloco }}</dt><dd>{{ d.companyStartDate | kyivDate }} <span class="mute">· {{ 'people.card.years' | transloco: { n: years(d.tenureYears) } }}</span></dd>
              @if (d.startDate !== d.companyStartDate) {
                <dt>{{ 'people.card.positionStart' | transloco }}</dt><dd>{{ d.startDate | kyivDate }} <span class="mute">· {{ 'people.card.years' | transloco: { n: years(d.positionYears) } }}</span></dd>
              }
            </dl>
          </section>
          <section class="card" data-test="person-placements">
            <h2>{{ 'people.card.placements' | transloco }}</h2>
            <ol>
              @for (p of d.placements; track $index) {
                <li [class.now]="!p.endDate || p.endDate >= today" data-test="placement">
                  <strong>{{ p.positionName }}</strong> <span>{{ p.departmentName }}</span>
                  <span class="mute small">{{ p.startDate | kyivDate }} – {{ p.endDate ? (p.endDate | kyivDate) : ('people.card.now' | transloco) }}</span>
                </li>
              }
            </ol>
          </section>
        </div>
        <div class="stack">
          <section class="card" data-test="person-deadlines">
            <h2>{{ 'people.card.deadlines' | transloco }}</h2>
            @for (x of d.deadlines; track $index) {
              <div class="line"><span class="grow">{{ 'manager.deadlines.kind.' + x.kind | transloco }}</span><span class="mono">{{ x.date | kyivDate }}</span></div>
            } @empty { <p class="mute">{{ 'people.card.noDeadlines' | transloco }}</p> }
          </section>
          @if (d.absences; as a) {
            <section class="card" data-test="person-absences">
              <h2>{{ 'people.card.absences' | transloco }}<span class="sp"></span><a routerLink="/manager/absences">{{ 'people.card.calendar' | transloco }}</a></h2>
              @if (has(a.annualDaysLeft)) {
                <p data-test="person-balance">{{ 'people.card.balance' | transloco }} <strong [class.warn]="a.balanceWarn">{{ 'people.card.days' | transloco: { n: rate(a.annualDaysLeft) } }}</strong>
                  @if (a.balanceAsOf) { <span class="mute small at">{{ 'manager.absences.balanceAsOf' | transloco: { date: (a.balanceAsOf | kyivDate) } }}</span> }</p>
              }
              @for (i of a.intervals; track $index) {
                <div class="line" data-test="person-absence"><span [class]="'grow k-' + kind(i.kind)"><i class="dot" [class.planned]="i.planned"></i>{{ 'manager.absenceKind.' + kind(i.kind) | transloco }}
                    @if (i.planned) { <span class="mute">· {{ 'people.card.planned' | transloco }}</span> }</span>
                  <span class="mono">{{ i.start | kyivDate }} – {{ i.end | kyivDate }}</span></div>
              } @empty { <p class="mute">{{ 'people.card.noAbsences' | transloco }}</p> }
              <p class="mute small">{{ 'people.card.period' | transloco: { from: (a.from | kyivDate), to: (a.to | kyivDate) } }}</p>
            </section>
          }
        </div>
      </div>
      <p class="fresh">{{ d.dataFreshness.structure.importedAt ? ('manager.freshness' | transloco: { date: (d.dataFreshness.structure.importedAt | kyivDate) }) : ('manager.noImport' | transloco) }}</p>
      @if (learning()) { <app-person-panel [personId]="id()" (closed)="learning.set(false)" /> }
    } @else if (problem(); as p) {
      <ui-empty-state icon="alert" [title]="'people.card.' + p | transloco" [description]="'people.card.' + p + 'Text' | transloco" data-test="person-problem">
        @if (p === 'failed') { <button uiButton type="button" (click)="load()">{{ 'manager.failed.retry' | transloco }}</button> }
        @else { <a uiButton routerLink="/people">{{ 'people.title' | transloco }}</a> }
      </ui-empty-state>
    } @else { <p class="mute" data-test="person-loading">{{ 'app.loading' | transloco }}</p> }
  `,
  styles: `${MANAGER_STYLES}${ABSENCE_STYLES}
    .marks { display: flex; gap: 6px; flex-wrap: wrap; margin: -6px 0 14px; } .marks:empty { display: none; }
    .chip.abs { background: color-mix(in srgb, var(--abs) 14%, var(--ui-bg)); color: var(--abs); }
    .cols { display: grid; grid-template-columns: minmax(0, 1fr) minmax(0, 1fr); gap: 12px; align-items: start; margin-bottom: 12px; }
    dl { display: grid; grid-template-columns: 170px minmax(0, 1fr); gap: 8px 12px; margin: 0; } dt { color: var(--ui-mute); } dd { margin: 0; }
    ol { list-style: none; margin: 0; padding: 0 0 0 4px; }
    li { position: relative; display: flex; flex-direction: column; gap: 1px; padding: 0 0 12px 18px; border-left: 1px solid var(--ui-line); } li:last-child { padding-bottom: 0; }
    li::before { content: ''; position: absolute; left: -5px; top: 4px; width: 9px; height: 9px; border-radius: 50%; background: var(--ui-line-2); }
    li.now::before { background: var(--ui-acc); }
    .line { display: flex; gap: 10px; align-items: baseline; padding: 4px 0; }
    .at { margin-left: 6px; }
    p { margin: 0; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class PersonPage implements OnInit {
  readonly id = input.required<string>();
  private readonly api = inject(ManagerCabinetService);
  private readonly auth = inject(AuthService);
  private readonly requests = inject(HrRequestsFeatures);

  protected readonly data = signal<PersonCardDto | null>(null);
  protected readonly problem = signal<'missing' | 'failed' | null>(null);
  protected readonly learning = signal(false);
  protected readonly canLearning = this.auth.hasPermission(PERMISSIONS.learningTeamRead);
  protected readonly canRequest = computed(() => this.requests.moduleOn() && this.auth.hasPermission(PERMISSIONS.hrRequestCreate));
  protected readonly today = kyivToday();
  protected readonly kind = absenceKind;
  protected readonly years = years;
  protected readonly rate = rate;
  protected readonly has = has;

  ngOnInit(): void { this.load(); }

  protected load(): void {
    this.problem.set(null);
    this.api.getManagerPerson({ personId: this.id() }, quiet()).subscribe({
      next: (d) => this.data.set(d),
      error: (e: unknown) => this.problem.set(e instanceof HttpErrorResponse && e.status === 404 ? 'missing' : 'failed'),
    });
  }
}
