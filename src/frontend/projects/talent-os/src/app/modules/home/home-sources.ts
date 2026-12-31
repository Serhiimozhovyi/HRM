import { Injectable, inject } from '@angular/core';
import { TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, HrRequestsService, InboxItemDto, ManagerCabinetService, MilitaryService, OffboardingService, OnboardingService, PortalService, PsychologyService, QuestionnaireStatusDto, ReportsService, VeteranCaseRowDto, VeteransService } from 'api';
import { veteranCode } from '../veterans/veteran-actions';
import { alertMonth } from '../reports/hr-alert-action';
import { map } from 'rxjs';
import { ManagerInbox, ManagerScope, addDays, kyivToday, num, quiet } from '../manager/manager-common';
import { kyivInstant } from '../psych/psych-common';
import { HomePage, HomeQueueConfig, HomeRow } from './home-queue';
import { HrRequestsFeatures } from '../hr-requests/hr-requests-features';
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
  return { key: it.key, title: label(it), subject: it.personName ? `${it.personName} · ${it.subject}` : it.subject, meta: it.departmentName, dueOn: it.dueOn, overdue: it.overdue, link: it.link, kind: it.kind, module: it.module };
}

/** Відповідь «Вхідних» → сторінка: глобальні total/overdueTotal (уся область користувача) і ознака обрізаної вибірки. */
export function inboxPage(r: { items: InboxItemDto[]; total: number | string; overdueTotal: number | string; truncated: boolean }, label: (it: InboxItemDto) => string): HomePage {
  return { rows: r.items.map((it) => inboxRow(it, label)), total: num(r.total), overdueTotal: num(r.overdueTotal), truncated: r.truncated };
}

/** Стан відкритого запиту словом: «Чекає на вашу відповідь» / «На погодженні» / «У роботі HR» (з `awaiting`, F-602). */
export function myRequestState(status: string, awaiting: string, t: (key: string) => string): string {
  if (status === 'draft') return t('hrRequests.mine.draft');
  if (awaiting === 'initiator') return t('hrRequests.mine.initiator');
  if (status === 'in_approval') return t('hrRequests.mine.inApproval');
  return t('hrRequests.mine.handler');
}

/** Ідентифікатор найму з посилання пункту `recruiting.manager-decision`. */
export function decisionApplicationId(r: HomeRow): string | null {
  return r.kind === 'recruiting.manager-decision' ? (r.link?.match(APP_LINK)?.[1] ?? null) : null;
}

/** Пункти «Вхідних», де запит чекає рішення чи виконання (не відповіді ініціатора). */
const DECISION_KINDS = ['processes.approval', 'hr-requests.fulfil', 'hr-requests.unrouted'];
/** Офери (погодження C&B і HRBP, оклад від C&B) стоять у тій самій черзі рішень; відкриваються власним екраном. */
const OFFER_KINDS: readonly string[] = ['recruiting.offer-approval', 'recruiting.offer-salary'];

const REQUEST_LINK = /^\/hr-requests\/([^/?#]+)\/?(?:[?#]|$)/;

/** Ідентифікатор запиту до HR з пункту «Вхідних» (`hr-requests.*`, `processes.approval`); `new` — не запит. */
export function hrRequestId(r: HomeRow): string | null {
  if (!r.kind || !(r.kind.startsWith('hr-requests.') || r.kind === 'processes.approval')) return null;
  const id = r.link?.match(REQUEST_LINK)?.[1] ?? null;
  return id && id !== 'new' ? id : null;
}

/** `YYYY-MM-DD` → `DD.MM.YYYY` для підписів. */
function dmy(d: string): string { const [y, m, day] = d.split('-'); return `${day}.${m}.${y}`; }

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
  private readonly veterans = inject(VeteransService);
  private readonly auth = inject(AuthService);
  private readonly managerScope = inject(ManagerScope);
  /** Спільне читання вхідних без фільтра: головна, плитки керівника й меню — один запит. */
  private readonly sharedInbox = inject(ManagerInbox);
  private readonly i18n = inject(TranslocoService);
  private readonly hrRequestsApi = inject(HrRequestsService);
  private readonly hrRequestsFeatures = inject(HrRequestsFeatures);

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
    const load = () => this.sharedInbox.read().pipe(map((r) => inboxPage(r, this.kindLabel)));
    return {
      role: 'manager',
      tiles: [
        { key: 'all', count: (p) => p.total },
        { key: 'overdue', local: (r) => !!r.overdue, count: (p) => p.overdueTotal },
        { key: 'finalists', local: (r) => r.kind === 'recruiting.manager-decision' },
        { key: 'requisitions', local: (r) => !!r.kind?.startsWith('recruiting.requisition-') },
        { key: 'offers', local: (r) => !!r.kind && OFFER_KINDS.includes(r.kind) },
        { key: 'hrRequests', local: (r) => !!r.kind && (r.kind.startsWith('hr-requests.') || r.kind.startsWith('processes.')) },
      ],
      load,
      all: { kind: 'inbox', url: '/manager/inbox' },
      off: () => this.managerScope.off(),
      compactEmpty: true,
      limit: 8,
      action: (r) => {
        const id = decisionApplicationId(r);
        if (id) return { kind: 'decision', applicationId: id };
        const req = hrRequestId(r);
        return req ? { kind: 'hrRequest', requestId: req } : null;
      },
    };
  }

  /**
   * Погоджувач і виконавець запитів до HR (C&B, HRBP, кадровик): пункти «Вхідних» `processes.approval`, `hr-requests.fulfil`, `hr-requests.unrouted`;
   * рішення — з панелі (F-601). Питання й відповіді (`reply`, `clarification`) — це дії ініціатора, вони в «Моїх запитах». Джерело — `getManagerInbox`
   * (без окремого права; 404 — вимкнено тогл кабінету керівника, Q-229).
   */
  hrDecisions(): HomeQueueConfig {
    const load = () => this.sharedInbox.read().pipe(
      map((r) => {
        const rows = r.items.filter((it) => OFFER_KINDS.includes(it.kind) || DECISION_KINDS.includes(it.kind)).map((it) => inboxRow(it, this.kindLabel)).filter((x) => (!!x.kind && OFFER_KINDS.includes(x.kind)) || hrRequestId(x) !== null);
        return { rows, total: rows.length, overdueTotal: rows.filter((x) => x.overdue).length, truncated: r.truncated } as HomePage;
      }));
    return {
      role: 'hrDecisions',
      tiles: [{ key: 'all', count: (p) => p.total }, { key: 'overdue', local: (r) => !!r.overdue }],
      load,
      all: { kind: 'inbox', url: '/manager/inbox' },
      limit: 8,
      action: (r) => { const id = hrRequestId(r); return id ? { kind: 'hrRequest', requestId: id } : null; },
      unlisted: (key) => ({ key, title: this.i18n.translate('hrRequests.list.title'), link: `/hr-requests/${key}`, kind: 'hr-requests.unlisted' }),
    };
  }

  /** «Мої запити» ініціатора (F-602): статус словом з `awaiting`, строк запиту; панель — той самий стан без окладу. */
  myHrRequests(): HomeQueueConfig {
    const t = (k: string) => this.i18n.translate(k);
    const open = ['submitted', 'in_approval', 'approved'];
    const load = () => this.hrRequestsApi.listHrRequests({ view: 'mine', limit: 50 }, quiet()).pipe(
      map((r): HomePage => ({
        rows: r.items.filter((x) => x.status === 'draft' || open.includes(x.status)).map((x) => ({
          key: x.id,
          title: `${x.number} · ${(() => { const k = `hrRequests.types.${x.typeCode}`; const v = t(k); return v === k ? x.typeName : v; })()}`,
          subject: x.subjectName ?? x.departmentName,
          meta: myRequestState(x.status, x.awaiting, t),
          dueOn: x.dueOn, overdue: x.overdue, link: `/hr-requests/${x.id}`, kind: `hr-requests.mine.${x.awaiting}`,
        })),
        note: r.nextCursor ? 'home.queue.hrMine.limitNote' : null,
      })));
    return {
      role: 'hrMine',
      tiles: [{ key: 'all' }, { key: 'you', local: (r) => r.kind === 'hr-requests.mine.initiator' }],
      load,
      all: { kind: 'registry', url: '/hr-requests' },
      off: () => this.hrRequestsFeatures.moduleOn() === false,
      limit: 8,
      action: (r) => ({ kind: 'hrRequest', requestId: r.key }),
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
      compactEmpty: true,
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
      compactEmpty: true,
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
      all: { kind: 'registry', url: '/development', queryParams: { queue: 'requests' } },
      compactEmpty: true,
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
      all: { kind: 'registry', url: '/development', queryParams: { queue: 'runs' } },
      compactEmpty: true,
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
      all: { kind: 'registry', url: '/development', queryParams: { queue: 'plans' } },
      compactEmpty: true,
      limit: 12,
    };
  }

  /** Ветерани, координатор: пропозиції супроводу з військового обліку (F-109/1). Без ПІБ — лише вид, зміна й підрозділ. */
  veteranSuggestions(): HomeQueueConfig {
    const can = this.auth.hasPermission(PERMISSIONS.veteransSuggestionHandle);
    return {
      role: 'veteranSuggestions',
      tiles: [{ key: 'all' }],
      load: () => this.veterans.listVeteranSuggestions({ status: 'open' }, quiet()).pipe(map((p): HomePage => ({
        rows: p.items.map((x) => ({
          key: x.id, title: this.i18n.translate(`veterans.work.suggestionKind.${x.kind}`),
          // Дата зміни статусу — не строк, тож у підписі, а не в колонці строку.
          subject: [this.i18n.translate(`veterans.work.change.${x.change}`, { on: dmy(x.changedOn) }), x.caseCode !== null ? veteranCode(x.caseCode) : null].filter(Boolean).join(' · '),
          meta: x.departmentName, link: '/veterans/suggestions', extra: { suggestion: x },
        })),
        total: num(p.total),
        note: p.nextCursor ? 'home.queue.veteranSuggestions.limitNote' : null,
      }))),
      action: (r) => (can && r.extra?.['suggestion'] ? { kind: 'veteranAccept', suggestion: r.extra['suggestion'] as never } : null),
      all: { kind: 'registry', url: '/veterans', queryParams: { queue: 'suggestions' } },
      compactEmpty: true,
      limit: 12,
    };
  }

  private caseRow(c: VeteranCaseRowDto): HomeRow {
    const due = c.nextAction?.dueOn ?? null;
    return {
      key: c.id, title: veteranCode(c.code),
      subject: [this.i18n.translate(`veterans.work.categories.${c.category}`), this.i18n.translate(`veterans.work.stages.${c.stage}`),
        this.i18n.translate('veterans.work.openRequests', { n: num(c.openRequests) })].join(' · '),
      meta: c.departmentName, dueOn: due, overdue: num(c.overdueActions) > 0 || !!c.nextAction?.isOverdue, link: `/veterans/cases/${c.id}`,
    };
  }

  /** Ветерани, координатор: «Наступні дії» за своїми справами (F-109/1), найближчий строк — першим. */
  veteranActions(): HomeQueueConfig {
    const can = this.auth.hasPermission(PERMISSIONS.veteransCaseWrite);
    return {
      role: 'veteranActions',
      tiles: [{ key: 'all' }, { key: 'overdue', local: (r) => !!r.overdue }],
      load: () => this.veterans.listVeteranCases({ view: 'mine', limit: 50 }, quiet()).pipe(map((p): HomePage => ({
        rows: p.items.map((c) => this.caseRow(c)).sort((a, b) => (a.dueOn ?? '9999').localeCompare(b.dueOn ?? '9999')),
        total: num(p.total),
        note: p.nextCursor ? 'home.queue.veteranActions.limitNote' : null,
      }))),
      action: (r) => (can ? { kind: 'veteranNextAction', caseId: r.key } : null),
      all: { kind: 'registry', url: '/veterans', queryParams: { queue: 'actions' } },
      compactEmpty: true,
      limit: 12,
    };
  }

  /**
   * Ветерани, керівник напряму: «Справи до передачі» (F-109/2). «Потребують передачі» — пункти «Вхідних»
   * `veterans.coordinator-out-of-scope` (серверна ознака), «Усі» — справи в області керівника.
   */
  veteranHandover(): HomeQueueConfig {
    const can = this.auth.hasPermission(PERMISSIONS.veteransCaseAssign);
    const caseId = /^\/veterans\/cases\/([0-9a-f-]{36})$/i;
    return {
      role: 'veteranHandover',
      tiles: [{ key: 'handover', param: 'handover' }, { key: 'all', param: 'all' }],
      load: (tile) => tile.param === 'all'
        ? this.veterans.listVeteranCases({ view: 'all', limit: 50 }, quiet()).pipe(map((p): HomePage => ({
          rows: p.items.map((c) => this.caseRow(c)), total: num(p.total), note: p.nextCursor ? 'home.queue.veteranHandover.limitNote' : null,
        })))
        : this.inbox.getManagerInbox({ module: 'Veterans' }, quiet()).pipe(map((r): HomePage => ({
          rows: r.items.filter((it) => it.kind === 'veterans.coordinator-out-of-scope').flatMap((it) => {
            const id = it.link?.match(caseId)?.[1];
            return id ? [{ key: id, title: it.title, subject: this.i18n.translate('veterans.work.outOfScope'), meta: it.departmentName, link: it.link }] : [];
          }),
        }))),
      action: (r) => (can ? { kind: 'veteranHandOver', caseId: r.key } : null),
      all: { kind: 'registry', url: '/veterans', queryParams: { queue: 'handover' } },
      limit: 12,
    };
  }

  /** Ветерани: «Матеріали до погодження» — чернетки дописів (F-109/3), окремо від справ. */
  veteranPosts(): HomeQueueConfig {
    const can = this.auth.hasPermission(PERMISSIONS.veteransPostReview);
    return {
      role: 'veteranPosts',
      tiles: [{ key: 'all' }],
      load: () => this.veterans.listVeteranPosts({ status: 'draft' }, quiet()).pipe(map((p): HomePage => ({
        rows: p.items.map((x) => ({
          key: x.id, title: x.title,
          subject: [this.i18n.translate(`veterans.work.audiences.${x.audience}`), this.i18n.translate(`veterans.work.origins.${x.origin}`),
            this.i18n.translate('veterans.work.createdOn', { on: dmy(x.createdAt.slice(0, 10)) })].join(' · '),
          link: '/veterans/posts',
        })),
        total: num(p.total),
        note: p.nextCursor ? 'home.queue.veteranPosts.limitNote' : null,
      }))),
      action: (r) => (can ? { kind: 'veteranApprove', postId: r.key } : null),
      all: { kind: 'registry', url: '/veterans', queryParams: { queue: 'posts' } },
      compactEmpty: true,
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
      compactEmpty: true,
      limit: 12,
    };
  }

  /** C&B: алерти HR-метрик з власного списку (Reports). */
  cnbAlerts(): HomeQueueConfig {
    const load = (tile: { param?: unknown }) =>
      this.reports.listHrMetricAlerts({ ...(tile.param as object | undefined), limit: 20 }, quiet()).pipe(
        map((r): HomePage => ({
          rows: r.items.map((a) => ({
            key: a.id, title: a.title,
            subject: [a.subject.label, this.i18n.translate('reports.hrMetrics.alerts.periodShort', { month: alertMonth(a.month) })].join(' · '),
            dueOn: null, link: a.link,
          })),
          note: r.nextCursor ? 'home.queue.cnb.limitNote' : null,
        })));
    return {
      role: 'cnb',
      tiles: [{ key: 'new', param: { status: 'open' } }, { key: 'acknowledged', param: { status: 'acknowledged' } }],
      load,
      // Панель читає алерт сама (F-110/1): показник, період, поріг, значення, основа; дію дає лише сервер (`canAcknowledge`).
      action: (r) => ({ kind: 'hrAlert', alertId: r.key }),
      // Пряма адреса (сповіщення, «Вхідні») — будь-який алерт; поза областю панель скаже «Алерт недоступний» (F-110/2).
      unlisted: (key) => ({ key, title: this.i18n.translate('reports.hrMetrics.alerts.title') }),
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
    .map((q): HomeRow => ({ key: q.id, title: q.candidateName ?? q.vacancyTitle, subject: q.candidateName ? `${q.vacancyTitle}, ${q.departmentName}` : q.departmentName, dueOn: q.submittedAt, link: `/security/questionnaires/${q.id}` }));
  return { rows, note: items.length >= SECURITY_LIMIT ? 'home.queue.security.limitNote' : null };
}

/** Скільки днів до кінця бронювання вважаємо «закінчується» (перший поріг ланцюга 60/30/14/7 — 60). */
export const MILITARY_DUE_DAYS = 60;

const hmFmt = new Intl.DateTimeFormat('uk-UA', { timeZone: 'Europe/Kyiv', hour: '2-digit', minute: '2-digit' });
function hm(iso: string): string { return hmFmt.format(new Date(iso)); }
