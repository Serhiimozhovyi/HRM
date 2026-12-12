import { Injectable, inject } from '@angular/core';
import { TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, InboxItemDto, ManagerCabinetService, MilitaryService, OffboardingService, OnboardingService, PortalService, PsychologyService, QuestionnaireStatusDto, ReportsService } from 'api';
import { map } from 'rxjs';
import { ManagerScope, addDays, kyivToday, num, quiet } from '../manager/manager-common';
import { kyivInstant } from '../psych/psych-common';
import { HomePage, HomeQueueConfig, HomeRow } from './home-queue';
import { OffboardingFeatures } from '../onboarding/offboarding/offboarding-features';
import { AuthService } from '../../core/auth/auth.service';
import { PERMISSIONS } from '../../core/permissions';

/** Ліміт віджета звільнень: сервер сортує за ID, тож у межах вибірки впорядковуємо за останнім днем (F-203/2). */
export const EXITS_LIMIT = 50;

/** Календарний тиждень у Києві: понеділок і неділя включно, `YYYY-MM-DD` (F-203/1). */
export function kyivWeek(now: Date = new Date()): { from: string; to: string } {
  const today = kyivToday(now);
  const dow = new Date(`${today}T12:00:00Z`).getUTCDay(); // 0 — неділя
  const from = addDays(today, -((dow + 6) % 7));
  return { from, to: addDays(from, 6) };
}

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
  private readonly portal = inject(PortalService);
  private readonly onboarding = inject(OnboardingService);
  private readonly offboarding = inject(OffboardingService);
  private readonly offFeatures = inject(OffboardingFeatures);
  private readonly development = inject(DevelopmentService);
  private readonly auth = inject(AuthService);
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
      action: (r) => { const id = decisionApplicationId(r); return id ? { kind: 'decision', applicationId: id } : null; },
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

  /** Служба безпеки: анкети до перевірки з власного реєстру (F-103, F-301). */
  securityQueue(): HomeQueueConfig {
    return {
      role: 'security',
      tiles: [{ key: 'submitted', param: { status: 'submitted' } }, { key: 'verified', param: { status: 'verified' } }],
      load: (tile) => this.portal.listSecurityQuestionnaires({ ...(tile.param as object), limit: SECURITY_LIMIT }, quiet()).pipe(map(securityPage)),
      all: { kind: 'registry', url: '/security/questionnaires' },
      limit: 12,
    };
  }

  /**
   * ІТ та АГВ: «Мої задачі» адаптації (F-104). «Прострочені» — серверний `overdue`. Рядок: дата виходу, строк і вид;
   * серверного сортування за строком немає, тому без слова «найближчий».
   */
  myTasks(): HomeQueueConfig {
    const kyivDate = new Intl.DateTimeFormat('uk-UA', { timeZone: 'Europe/Kyiv', day: '2-digit', month: '2-digit', year: 'numeric' });
    return {
      role: 'tasks',
      tiles: [{ key: 'open', param: { status: 'open' } }, { key: 'overdue', param: { status: 'open', overdue: true } }],
      load: (tile) => this.onboarding.listOnboardingTasks({ scope: 'mine', ...(tile.param as object), limit: 20 }, quiet()).pipe(
        map((p): HomePage => ({
          rows: p.items.map((t) => ({
            key: t.taskId,
            title: t.title,
            subject: `${t.newcomerName} · ${t.positionName}`,
            meta: [
              t.startDate ? this.i18n.translate('home.queue.tasks.start', { date: kyivDate.format(new Date(`${t.startDate}T12:00:00Z`)) }) : null,
              this.i18n.translate(`onboarding.category.${t.category}`),
            ].filter(Boolean).join(' · '),
            dueOn: t.dueDate,
            overdue: t.overdue,
            link: `/onboarding/${t.caseId}`,
            extra: { task: t },
          })),
          note: p.nextCursor ? 'home.queue.tasks.limitNote' : null,
        }))),
      action: (r) => {
        const t = (r.extra?.['task'] ?? null) as { taskId: string; title: string; category: string; workEmail: string | null; requiresApproval: boolean } | null;
        return t ? { kind: 'complete', taskId: t.taskId, title: t.title, category: t.category, workEmail: t.workEmail } : null;
      },
      all: { kind: 'registry', url: '/onboarding/tasks' },
      limit: 12,
    };
  }

  /**
   * Кадровик: «Звільнення цього тижня» (F-203). Період — тиждень у Києві; прогрес обхідного — серверні `tasksDone/tasksTotal`.
   * Сервер віддає справи за ID, тому рядки впорядковано за останнім днем у межах отриманої вибірки, а за наступного курсора
   * віджет каже, що показано частину, і веде до списку з тим самим періодом.
   */
  exitsThisWeek(now: Date = new Date()): HomeQueueConfig {
    const week = kyivWeek(now);
    return {
      role: 'exits',
      tiles: [{ key: 'all', param: {} }, { key: 'overdue', param: { overdue: true } }],
      load: (tile) => this.offboarding.listExitCases({ ...week, ...(tile.param as object), limit: EXITS_LIMIT }, quiet()).pipe(
        map((p): HomePage => ({
          rows: p.items
            .filter((c) => c.lastDay >= week.from && c.lastDay <= week.to)
            .map((c) => ({
              key: c.id,
              title: c.leaverName,
              subject: `${c.positionName} · ${c.departmentName}`,
              meta: this.i18n.translate('home.queue.exits.progress', { done: num(c.tasksDone), total: num(c.tasksTotal) }),
              dueOn: c.lastDay,
              overdue: c.overdue,
              link: `/offboarding/${c.id}`,
            }))
            .sort((a, b) => (a.dueOn ?? '').localeCompare(b.dueOn ?? '') || a.key.localeCompare(b.key)),
          note: p.nextCursor ? 'home.queue.exits.limitNote' : null,
        }))),
      off: () => !this.offFeatures.moduleOn(),
      all: { kind: 'registry', url: '/offboarding', queryParams: { ...week } },
      limit: 12,
    };
  }

  /** Навчання: погоджені запити на навчання до призначення курсу (F-108/1). Дія — за правом `development.request.handle`. */
  learningRequests(): HomeQueueConfig {
    const can = this.auth.hasPermission(PERMISSIONS.learningRequestHandle);
    return {
      role: 'learningRequests',
      tiles: [{ key: 'all' }, { key: 'overdue', local: (r) => !!r.overdue }],
      load: () => this.development.listLearningRequests({ status: 'new' }, quiet()).pipe(map((p): HomePage => ({
        rows: p.items.map((r) => ({
          key: r.id, title: r.programTitle, subject: [r.personName ?? '—', r.hrRequestNumber, r.provider].filter(Boolean).join(' · '),
          meta: r.departmentName, dueOn: r.dueOn, overdue: r.overdue,
          link: `/development/requests/${r.id}`, extra: { dueOn: r.dateTo ?? null },
        })).sort((a, b) => (a.dueOn ?? '').localeCompare(b.dueOn ?? '')),
      }))),
      action: (r) => (can ? { kind: 'learningAssign', requestId: r.key, dueOn: (r.extra?.['dueOn'] as string | null) ?? null } : null),
      all: { kind: 'registry', url: '/development' },
      limit: 12,
    };
  }

  /** Навчання: пакети автопризначень, що чекають рішення (F-108/2). Лише область «все» — інакше 403 і стан «недоступно». */
  learningRuns(): HomeQueueConfig {
    const can = this.auth.hasPermission(PERMISSIONS.learningRuleManage);
    return {
      role: 'learningRuns',
      tiles: [{ key: 'all' }],
      load: () => this.development.listLearningTriggerRuns({}, quiet()).pipe(map((p): HomePage => ({
        rows: p.items.filter((x) => x.awaitingDecision).map((x) => ({
          key: x.id,
          title: this.i18n.translate(`development.work.run.reason.${x.reason}`),
          subject: this.i18n.translate('development.work.run.summary', { hires: num(x.hires), transfers: num(x.transfers), managers: num(x.managers) }),
          dueOn: x.startedAt.slice(0, 10), link: `/development/trigger-runs/${x.id}`, extra: { run: x },
        })),
        note: p.nextCursor ? 'home.queue.learningRuns.limitNote' : null,
      }))),
      action: (r) => (can && r.extra?.['run'] ? { kind: 'learningRun', run: r.extra['run'] as never } : null),
      all: { kind: 'registry', url: '/development' },
      limit: 12,
    };
  }

  /** Навчання: ІПР, яким настав строк перегляду (F-108/3). */
  learningPlans(): HomeQueueConfig {
    const can = this.auth.hasPermission(PERMISSIONS.learningIdpManage);
    const today = kyivToday();
    return {
      role: 'learningPlans',
      tiles: [{ key: 'all' }, { key: 'overdue', local: (r) => !!r.overdue }],
      load: () => this.development.listDevelopmentPlans({ status: 'active', reviewDue: true }, quiet()).pipe(map((p): HomePage => ({
        rows: p.items.map((x) => ({
          key: x.id, title: x.person.fullName,
          subject: [x.title, x.person.positionName, this.i18n.translate('development.work.planProgress', { done: num(x.progress.done), total: num(x.progress.total) })].filter(Boolean).join(' · '),
          meta: x.departmentName,
          dueOn: x.nextReviewOn, overdue: !!x.nextReviewOn && x.nextReviewOn < today, link: `/development/idps/${x.id}`, extra: { version: x.version },
        })),
        note: p.nextCursor ? 'home.queue.learningPlans.limitNote' : null,
      }))),
      action: (r) => (can ? { kind: 'learningReview', planId: r.key, version: r.extra?.['version'] as number | string } : null),
      all: { kind: 'registry', url: '/development' },
      limit: 12,
    };
  }

  /** Наставник: контрольні точки підопічних, де потрібна зустріч з наставником (F-104/3). */
  mentorCheckpoints(): HomeQueueConfig {
    const today = kyivToday();
    return {
      role: 'mentor',
      tiles: [{ key: 'all' }, { key: 'today', local: (r) => r.dueOn === today }],
      load: () => this.onboarding.listMyMentees({}, quiet()).pipe(map((ms): HomePage => ({
        rows: ms.flatMap((m) => m.checkpoints
          .filter((c) => c.meetingWith === 'mentor' && !c.meetingHeldAt)
          .map((c) => ({
            key: c.id, title: c.title, subject: `${m.newcomerName} · ${m.positionName}`, meta: m.departmentName, dueOn: c.dueDate,
            overdue: c.dueDate < today, link: '/my/mentees', extra: { ready: c.status !== 'scheduled' },
          })))
          .sort((a, b) => (a.dueOn ?? '').localeCompare(b.dueOn ?? '')),
      }))),
      action: (r) => (r.extra?.['ready'] ? { kind: 'meeting', checkpointId: r.key } : null),
      all: { kind: 'registry', url: '/my/mentees' },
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

/** Порція анкет СБ: сервер віддає до 100 останніх без порядку за поданням (F-301). */
export const SECURITY_LIMIT = 100;

/** Черга СБ: давніші подані — першими; рівно 100 рядків — підпис, що це лише останні отримані анкети. */
export function securityPage(items: readonly QuestionnaireStatusDto[]): HomePage {
  const rows = [...items]
    .sort((a, b) => (a.submittedAt ?? a.sentAt).localeCompare(b.submittedAt ?? b.sentAt))
    .map((q): HomeRow => ({ key: q.id, title: q.vacancyTitle, subject: q.departmentName, dueOn: q.submittedAt, link: `/security/questionnaires/${q.id}` }));
  return { rows, note: items.length >= SECURITY_LIMIT ? 'home.queue.security.limitNote' : null };
}

/** Скільки днів до кінця бронювання вважаємо «закінчується» (перший поріг ланцюга 60/30/14/7 — 60). */
export const MILITARY_DUE_DAYS = 60;

const hmFmt = new Intl.DateTimeFormat('uk-UA', { timeZone: 'Europe/Kyiv', hour: '2-digit', minute: '2-digit' });
function hm(iso: string): string { return hmFmt.format(new Date(iso)); }
