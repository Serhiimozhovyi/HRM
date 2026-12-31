import { ChangeDetectionStrategy, Component, computed, inject, input, output } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { InboxItemDto, NewcomerRowDto, VacancyRowDto } from 'api';
import { UiStatusBadge } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { InboxRoutes } from '../home/inbox-routes';
import { hrRequestId } from '../home/home-sources';
import { MANAGER_STYLES, has, int, num } from './manager-common';

/** Внутрішній маршрут SPA з відповіді бекенду; сторонні посилання (`//host`, `http:`) не пропускаємо. */
export function safeLink(link: string | null | undefined): string | null {
  return link && link.startsWith('/') && !link.startsWith('//') ? link : null;
}

export interface InboxReview { key: string; id: string; title: string; subject: string }

/** Список вхідних дій: тип, назва, предмет, підрозділ, строк, позначка прострочення, посилання на екран дії. */
@Component({
  selector: 'app-inbox-items',
  imports: [RouterLink, TranslocoPipe, UiStatusBadge, KyivDatePipe],
  template: `
    <table class="t fixed" data-test="inbox-table" tabindex="-1">
      <thead>
        <tr>
          <th scope="col" style="width: 22%">{{ 'manager.inbox.columns.action' | transloco }}</th>
          <th scope="col" style="width: 30%">{{ 'manager.inbox.columns.subject' | transloco }}</th>
          <th scope="col" style="width: 18%">{{ 'manager.inbox.columns.department' | transloco }}</th>
          <th scope="col" style="width: 14%">{{ 'manager.inbox.columns.due' | transloco }}</th>
          <th scope="col" style="width: 16%"><span class="ui-sr-only">{{ 'manager.inbox.open' | transloco }}</span></th>
        </tr>
      </thead>
      <tbody>
        @for (it of items(); track it.key) {
          <tr data-test="inbox-item" [attr.data-kind]="it.kind">
            <td>
              <strong>{{ kindLabel(it) }}</strong>
              <div class="mute small">{{ 'manager.module.' + moduleKey(it) | transloco }}</div>
            </td>
            <td>@if (it.personName) { <strong data-test="inbox-person">{{ it.personName }}</strong><div class="mute small">{{ it.subject }}</div> } @else { {{ it.subject }} }</td>
            <td>{{ it.departmentName ?? '—' }}</td>
            <td class="mono">
              {{ it.dueOn ? (it.dueOn | kyivDate) : '—' }}
              @if (it.overdue) { <ui-status-badge tone="bad" data-test="overdue">{{ 'manager.inbox.overdue' | transloco }}</ui-status-badge> }
            </td>
            <td>
              @if (hrId(it); as rid) {
                <button type="button" class="linkbtn" aria-haspopup="dialog" (click)="review.emit({ key: it.key, id: rid, title: kindLabel(it), subject: it.personName ? it.personName + ' · ' + it.subject : it.subject })" [attr.data-key]="it.key" data-test="inbox-review">{{ 'hrRequests.panel.review' | transloco }}</button>
              }
              @switch (target(it).state) {
                @case ('open') { <a [routerLink]="link(it)" data-test="inbox-open">{{ openLabel(it) }}</a> }
                @case ('off') { <span class="mute small" data-test="inbox-section-off">{{ 'home.queue.common.sectionOff' | transloco }}</span> }
                @default { <span class="mute small" data-test="inbox-section-closed">{{ 'home.queue.common.sectionClosed' | transloco }}</span> }
              }
            </td>
          </tr>
        }
      </tbody>
    </table>
  `,
  styles: MANAGER_STYLES + `.linkbtn { border: 0; background: none; color: var(--ui-acc); cursor: pointer; font: 13px var(--ui-sans); padding: 0 8px 0 0; text-decoration: underline; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class InboxItems {
  readonly items = input.required<readonly InboxItemDto[]>();
  /** Рішення по запиту до HR відкривається панеллю сторінки «Вхідні» (F-601); панель живе поза переліком і переживає його перебудову. */
  readonly review = output<InboxReview>();
  protected readonly hrId = (it: InboxItemDto) => hrRequestId({ key: it.key, title: it.title, kind: it.kind, link: it.link });
  protected readonly link = (it: InboxItemDto) => safeLink(it.link);
  private readonly routes = inject(InboxRoutes);
  /** Пункт без екрана чи з вимкненою функцією лишається в переліку й лічильнику, але без переходу (F-201). */
  protected readonly target = (it: InboxItemDto) => this.routes.resolve(it.link);
  private readonly i18n = inject(TranslocoService);
  /** Кадрові строки, помилки даних і військовий облік мають власні назви: модуль HrAdmin у вхідних один, а вид дії різний. */
  protected readonly moduleKey = (it: InboxItemDto) =>
    it.kind.startsWith('hr-military.') ? 'militaryrecords' : it.kind.startsWith('hr-events.') ? 'hrevents' : it.kind.startsWith('hr-deadlines.') || it.kind.startsWith('hr-data.') ? 'hrcontrol' : it.module.toLowerCase();
  /** Підпис переходу — конкретна мета за видом пункту («До кроків», «Погодити»…); для невідомого виду — «Відкрити». */
  protected readonly openLabel = (it: InboxItemDto) => this.i18n.translate(OPEN_LABELS.has(it.kind) ? `manager.inbox.openKind.${it.kind}` : 'manager.inbox.open');
  protected readonly kindLabel = (it: InboxItemDto) => (KIND_LABELS.has(it.kind) ? this.i18n.translate(`manager.kind.${it.kind}`) : it.title);
}

const OPEN_LABELS = new Set([
  'recruiting.manager-decision', 'recruiting.requisition-approval', 'recruiting.requisition-rework', 'recruiting.offer-approval', 'recruiting.offer-salary', 'onboarding.task-approval', 'onboarding.task', 'onboarding.checkpoint-form',
  'onboarding.probation-decision', 'onboarding.overdue', 'offboarding.manager-confirm', 'offboarding.task', 'offboarding.manager-form', 'offboarding.hr-attention',
  'processes.approval', 'processes.attention', 'hr-requests.fulfil', 'hr-requests.reply', 'hr-requests.clarification', 'hr-requests.unrouted',
  'hr-events.step', 'hr-events.mismatch', 'hr-events.adapter-failed', 'hr-deadlines.task', 'hr-data.issue', 'hr-military.task',
  'development.request', 'development.event-notify', 'development.event-fact', 'veterans.post-review', 'portal.questionnaire-verify',
]);

const KIND_LABELS = new Set([
  'recruiting.manager-decision', 'recruiting.requisition-approval', 'recruiting.requisition-rework', 'recruiting.offer-approval', 'recruiting.offer-salary', 'onboarding.task-approval', 'onboarding.task',
  'onboarding.checkpoint-form', 'onboarding.probation-decision',
  'offboarding.manager-confirm', 'offboarding.task', 'offboarding.manager-form', 'offboarding.hr-attention',
  'processes.approval', 'processes.attention', 'hr-requests.fulfil', 'hr-requests.reply', 'hr-requests.clarification', 'hr-requests.unrouted', 'portal.questionnaire-verify',
]);

/** Вакансії області з воронкою за етапами. */
@Component({
  selector: 'app-vacancy-table',
  imports: [RouterLink, TranslocoPipe, UiStatusBadge],
  template: `
    <table class="t" data-test="vacancy-table">
      <thead>
        <tr>
          <th scope="col">{{ 'manager.vacancies.columns.title' | transloco }}</th>
          <th scope="col">{{ 'manager.vacancies.columns.department' | transloco }}</th>
          <th scope="col" class="num">{{ 'manager.vacancies.columns.openings' | transloco }}</th>
          <th scope="col">{{ 'manager.vacancies.columns.funnel' | transloco }}</th>
          <th scope="col" class="num">{{ 'manager.vacancies.columns.applications' | transloco }}</th>
          <th scope="col" class="num">{{ 'manager.vacancies.columns.days' | transloco }}</th>
          <th scope="col">{{ 'manager.vacancies.columns.sla' | transloco }}</th>
        </tr>
      </thead>
      <tbody>
        @for (v of rows(); track v.vacancyId) {
          <tr data-test="vacancy-row">
            <td>
              <a [routerLink]="['/recruiting/vacancies', v.vacancyId]" [attr.data-row]="v.vacancyId" (click)="opened.emit(v.vacancyId)" data-test="vacancy-link">{{ v.title }}</a>
              @if (v.mine) { <span class="chip">{{ 'manager.vacancies.mine' | transloco }}</span> }
            </td>
            <td>{{ v.departmentName }}</td>
            <td class="num">{{ int(v.hired) }} / {{ int(v.openings) }}</td>
            <td>
              <div class="funnel">
                @for (s of stages(v); track s.code) {
                  <span [class.has]="num(s.count) > 0" [attr.title]="s.name">{{ s.name }} {{ int(s.count) }}</span>
                }
              </div>
            </td>
            <td class="num" data-test="vacancy-apps">{{ int(v.applications) }} / {{ int(v.finalists) }}</td>
            <td class="num"><span [class]="ageClass(v)" data-test="vacancy-days">{{ int(v.ageDays) }}</span></td>
            <td>
              @if (num(v.slaOverdue) > 0) { <ui-status-badge tone="bad" data-test="vacancy-sla">{{ 'manager.vacancies.slaOverdue' | transloco: { n: int(v.slaOverdue) } }}</ui-status-badge> }
              @else { <span class="mute">—</span> }
            </td>
          </tr>
        }
      </tbody>
    </table>
  `,
  styles: MANAGER_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class VacancyTable {
  readonly rows = input.required<readonly VacancyRowDto[]>();
  /** Пороги віку (дні): перший — «увага», другий — «критично». */
  readonly thresholds = input<readonly (number | string)[]>([60, 90]);
  /** Компактний вигляд (головна): лише етапи з кандидатами. */
  readonly compact = input(false);
  /** Вакансію відкрито з таблиці (для відновлення фокуса після повернення). */
  readonly opened = output<string>();
  protected readonly int = int;
  protected readonly num = num;

  protected stages(v: VacancyRowDto) {
    const all = [...v.stages].sort((a, b) => num(a.sortOrder) - num(b.sortOrder));
    return this.compact() ? all.filter((s) => num(s.count) > 0) : all;
  }

  protected ageClass(v: VacancyRowDto): string {
    const [warn, bad] = this.thresholds().map(num);
    const d = num(v.ageDays);
    return bad !== undefined && d >= bad ? 'bad' : warn !== undefined && d >= warn ? 'warn' : '';
  }
}

/** Новачки на адаптації: план x/y, наставник, наступна точка, кінець випробувального терміну. */
@Component({
  selector: 'app-newcomer-table',
  imports: [RouterLink, TranslocoPipe, UiStatusBadge, KyivDatePipe],
  template: `
    <table class="t" data-test="newcomer-table">
      <thead>
        <tr>
          <th scope="col">{{ 'manager.newcomers.columns.name' | transloco }}</th>
          <th scope="col">{{ 'manager.newcomers.columns.department' | transloco }}</th>
          <th scope="col">{{ 'manager.newcomers.columns.status' | transloco }}</th>
          <th scope="col" class="num">{{ 'manager.newcomers.columns.plan' | transloco }}</th>
          <th scope="col">{{ 'manager.newcomers.columns.mentor' | transloco }}</th>
          <th scope="col">{{ 'manager.newcomers.columns.checkpoint' | transloco }}</th>
          <th scope="col">{{ 'manager.newcomers.columns.probationEnd' | transloco }}</th>
        </tr>
      </thead>
      <tbody>
        @for (n of rows(); track n.caseId) {
          <tr data-test="newcomer-row">
            <td>
              <a [routerLink]="['/onboarding', n.caseId]" data-test="newcomer-link">{{ n.newcomerName }}</a>
              <div class="mute small">{{ n.positionName }}</div>
            </td>
            <td>{{ n.departmentName }}</td>
            <td>{{ 'onboarding.status.' + n.status | transloco }}</td>
            <td class="num" data-test="newcomer-plan">
              {{ int(n.tasksDone) }} / {{ int(n.tasksTotal) }}
              @if (n.overdue) { <ui-status-badge tone="bad" data-test="newcomer-overdue">{{ 'manager.newcomers.overdue' | transloco: { n: int(n.tasksOverdue) } }}</ui-status-badge> }
            </td>
            <td>{{ n.mentorName ?? '—' }}</td>
            <td>
              @if (has(n.nextCheckpointDay)) {
                {{ 'manager.newcomers.day' | transloco: { n: int(n.nextCheckpointDay) } }}@if (n.nextCheckpointDue) {, {{ n.nextCheckpointDue | kyivDate }}}
              } @else { <span class="mute">—</span> }
              @if (num(n.missedCheckpoints) > 0) { <span class="chip bad">{{ 'manager.newcomers.missed' | transloco: { n: int(n.missedCheckpoints) } }}</span> }
            </td>
            <td class="mono">
              {{ n.probationEndDate ? (n.probationEndDate | kyivDate) : '—' }}
              @if (n.decisionDue) { <ui-status-badge tone="warn" data-test="newcomer-decision">{{ 'manager.newcomers.decisionDue' | transloco }}</ui-status-badge> }
            </td>
          </tr>
        }
      </tbody>
    </table>
  `,
  styles: MANAGER_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class NewcomerTable {
  readonly rows = input.required<readonly NewcomerRowDto[]>();
  protected readonly int = int;
  protected readonly num = num;
  protected readonly has = has;
  readonly count = computed(() => this.rows().length);
}
