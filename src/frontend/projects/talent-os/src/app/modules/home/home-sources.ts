import { Injectable, inject } from '@angular/core';
import { TranslocoService } from '@jsverse/transloco';
import { InboxItemDto, ManagerCabinetService, MilitaryService, PsychologyService, ReportsService } from 'api';
import { map } from 'rxjs';
import { ManagerScope, addDays, kyivToday, num, quiet } from '../manager/manager-common';
import { kyivInstant } from '../psych/psych-common';
import { HomePage, HomeQueueConfig, HomeRow } from './home-queue';

const APP_LINK = /^\/recruiting\/applications\/([0-9a-f-]{36})(?:[/?#]|$)/i;

/** Пункт «Вхідних» → рядок черги. Назва виду дії — з довідника, інакше заголовок із сервера. */
export function inboxRow(it: InboxItemDto, label: (it: InboxItemDto) => string): HomeRow {
  return { key: it.key, title: label(it), subject: it.subject, meta: it.departmentName, dueOn: it.dueOn, overdue: it.overdue, link: it.link, kind: it.kind, module: it.module };
}

/** Відповідь «Вхідних» → сторінка: глобальні total/overdueTotal (уся область користувача) і ознака обрізаної вибірки. */
export function inboxPage(r: { items: InboxItemDto[]; total: number | string; overdueTotal: number | string; truncated: boolean }, label: (it: InboxItemDto) => string): HomePage {
  return { rows: r.items.map((it) => inboxRow(it, label)), total: num(r.total), overdueTotal: num(r.overdueTotal), truncated: r.truncated };
}

/** Ідентифікатор найму з посилання пункту `recruiting.manager-decision`. */
export function decisionApplicationId(r: HomeRow): string | null {
  return r.kind === 'recruiting.manager-decision' ? (r.link?.match(APP_LINK)?.[1] ?? null) : null;
}

/** Конфігурації черг головної за ролями (каркас PR 2, тексти — ROLE-FLOWS 3.11). */
@Injectable({ providedIn: 'root' })
export class HomeSources {
  private readonly inbox = inject(ManagerCabinetService);
  private readonly psych = inject(PsychologyService);
  private readonly military = inject(MilitaryService);
  private readonly reports = inject(ReportsService);
  private readonly managerScope = inject(ManagerScope);
  private readonly i18n = inject(TranslocoService);

  private readonly kindLabel = (it: InboxItemDto): string => {
    const key = `manager.kind.${it.kind}`;
    const t = this.i18n.translate(key);
    return t && t !== key ? t : it.title;
  };

  /**
   * Керівник: «Чекає мого рішення» (F-006). Джерело — «Вхідні»; «Усі» і «Прострочені» мають глобальні серверні підсумки,
   * плитки за видом дії фільтрують отриману вибірку й підписані «У показаних» (F-302).
   */
  manager(): HomeQueueConfig {
    const load = () => this.inbox.getManagerInbox({}, quiet()).pipe(map((r) => inboxPage(r, this.kindLabel)));
    return {
      role: 'manager',
      tiles: [
        { key: 'all', count: (p) => p.total },
        { key: 'overdue', local: (r) => !!r.overdue, count: (p) => p.overdueTotal },
        { key: 'finalists', local: (r) => r.kind === 'recruiting.manager-decision' },
        { key: 'requisitions', local: (r) => r.kind === 'recruiting.requisition-approval' },
        { key: 'hrRequests', local: (r) => !!r.kind && (r.kind.startsWith('hr-requests.') || r.kind.startsWith('processes.')) },
      ],
      load,
      all: { kind: 'inbox', url: '/manager/inbox' },
      off: () => this.managerScope.off(),
      limit: 8,
      decide: decisionApplicationId,
    };
  }

  /** Психолог: «Сьогодні» — власний розклад на сьогодні; ім'я клієнта на головній не показуємо (лише за запитом, F-106). */
  psychToday(): HomeQueueConfig {
    const today = kyivToday();
    const load = () => this.psych.getPsychSchedule({ from: kyivInstant(today).toISOString(), to: kyivInstant(addDays(today, 1)).toISOString() }, quiet()).pipe(
      map((r): HomePage => ({
        rows: r.items.map((s) => ({
          key: s.slotId,
          title: `${hm(s.startsAt)}–${hm(s.endsAt)}`,
          subject: this.i18n.translate(`home.queue.psych.slot.${s.booking ? 'booked' : 'free'}`),
          meta: s.booking ? this.i18n.translate(`psych.format.${s.booking.format}`) : null,
          link: s.booking?.consultationId ? `/psych/consultations/${s.booking.consultationId}` : '/psych/schedule',
          kind: s.booking ? 'booked' : 'free',
        })),
      })));
    return {
      role: 'psych',
      tiles: [{ key: 'all' }, { key: 'booked', local: (r) => r.kind === 'booked' }],
      load,
      all: { kind: 'registry', url: '/psych/schedule' },
      limit: 12,
    };
  }

  /** Військовий облік: строки бронювання з власного реєстру; плитка «Бронювання закінчується» — серверний `dueWithin`. */
  militaryDeadlines(): HomeQueueConfig {
    const load = (tile: { param?: unknown }) =>
      this.military.listMilitaryRecords({ ...(tile.param as object | undefined), limit: 20 }, quiet()).pipe(
        map((r): HomePage => ({
          rows: r.items.map((x) => ({
            key: x.id,
            title: x.personName ?? '—',
            subject: x.positionName,
            meta: x.departmentName,
            dueOn: x.reservedUntil,
            overdue: x.daysLeft !== null && num(x.daysLeft) < 0,
            link: `/military/records/${x.id}`,
          })),
          truncated: false,
        })));
    return {
      role: 'military',
      tiles: [{ key: 'expiring', param: { reserved: true, dueWithin: MILITARY_DUE_DAYS } }, { key: 'all', param: {} }],
      load,
      all: { kind: 'registry', url: '/military' },
      limit: 12,
    };
  }

  /** C&B: алерти HR-метрик з власного списку (Reports). */
  cnbAlerts(): HomeQueueConfig {
    const load = (tile: { param?: unknown }) =>
      this.reports.listHrMetricAlerts({ ...(tile.param as object | undefined), limit: 20 }, quiet()).pipe(
        map((r): HomePage => ({
          rows: r.items.map((a) => ({ key: a.id, title: a.title, subject: a.subject.label, meta: a.subject.enterpriseLabel, dueOn: null, link: a.link })),
        })));
    return {
      role: 'cnb',
      tiles: [{ key: 'new', param: { status: 'open' } }, { key: 'acknowledged', param: { status: 'acknowledged' } }],
      load,
      all: { kind: 'registry', url: '/reports/hr-metrics/alerts' },
      limit: 12,
    };
  }
}

/** Скільки днів до кінця бронювання вважаємо «закінчується» (перший поріг ланцюга 60/30/14/7 — 60). */
export const MILITARY_DUE_DAYS = 60;

const hmFmt = new Intl.DateTimeFormat('uk-UA', { timeZone: 'Europe/Kyiv', hour: '2-digit', minute: '2-digit' });
function hm(iso: string): string { return hmFmt.format(new Date(iso)); }
