import {
  AbsenceConflictDto, AbsenceFreshnessDto, AbsenceRowDto, AbsencesDto, DeadlineDto, DeadlinesDto, InboxDto, InboxItemDto, NewcomerRowDto, PresenceTileDto, ScopeDto, StaffingDto, SummaryDto, TeamDto, VacanciesDto, VacancyRowDto,
} from 'api';

export const absFresh = (over: Partial<AbsenceFreshnessDto> = {}): AbsenceFreshnessDto => ({ hasAnyImport: true, importedAt: '2026-12-10T05:00:00Z', stale: false, ...over });

/** Вигадані дані (без реальних осіб) для специфікацій кабінету керівника. */
export const scopeFx = (over: Partial<ScopeDto> = {}): ScopeDto => ({
  roots: [{ id: 'root-1', name: 'Полтавський кластер' }],
  defaultDepartmentId: 'root-1',
  dataFreshness: { structure: { importedAt: '2026-12-09T08:30:00Z' }, absences: absFresh() },
  sections: { vacancies: true, newcomers: true, team: true, turnover: false, absences: true },
  scopeConfigured: true,
  emptyStateMessage: null,
  ...over,
});

export const summaryFx = (over: Partial<SummaryDto> = {}): SummaryDto => ({
  asOf: '2026-12-10', departmentId: 'root-1', dataFreshness: { structure: { importedAt: '2026-12-09T08:30:00Z' }, absences: absFresh() },
  scopeConfigured: true, emptyStateMessage: null,
  staffing: { plannedRate: 192, filledFte: 178, deviation: -14, fillPercent: 92.7, people: 180 },
  vacancies: { open: 6, ratesToClose: 8, uncoveredVacantRates: 2, averageAgeDays: 41.5, averageClosingDays: 31, closedInPeriod: 4, closingMonths: 12, olderThan: [{ days: 60, count: 2 }, { days: 90, count: 1 }] },
  newcomers: { count: 3, overdue: 1 },
  tenure: { companyYears: 4.8, positionYears: 3.2 },
  turnover: null,
  ...over,
});

export const inboxItem = (over: Partial<InboxItemDto> = {}): InboxItemDto => ({
  key: 'k1', module: 'Recruiting', kind: 'recruiting.manager-decision', title: 'Рішення по кандидату', subject: 'Агроном 3Р',
  departmentName: 'Полтавський кластер', dueOn: '2026-12-12', overdue: false, link: '/recruiting/applications/a1', ...over,
});

export const inboxFx = (items: InboxItemDto[]): InboxDto => {
  const modules = [...new Set(items.map((i) => i.module))].map((m) => ({ module: m, count: items.filter((i) => i.module === m).length }));
  return { items, modules, total: items.length, overdueTotal: items.filter((i) => i.overdue).length, truncated: false };
};

export const vacancyRow = (over: Partial<VacancyRowDto> = {}): VacancyRowDto => ({
  vacancyId: 'v1', title: 'Агроном 3Р', departmentId: 'd1', departmentName: 'Полтавський кластер', openings: 2, hired: 1,
  openedAt: '2026-09-01T00:00:00Z', ageDays: 70, mine: true, applications: 24, finalists: 1, slaOverdue: 2,
  stages: [{ code: 'screening', name: 'Скринінг', sortOrder: 1, count: 5 }, { code: 'manager_interview', name: 'Керівник', sortOrder: 2, count: 1 }, { code: 'offer', name: 'Офер', sortOrder: 3, count: 0 }],
  ...over,
});
export const vacanciesFx = (items: VacancyRowDto[]): VacanciesDto => ({ ageThresholds: [60, 90], items });

export const newcomerRow = (over: Partial<NewcomerRowDto> = {}): NewcomerRowDto => ({
  caseId: 'c1', newcomerName: 'Тест Новачок', positionName: 'Механізатор', departmentId: 'd1', departmentName: 'Полтавський кластер',
  status: 'probation', startDate: '2026-11-01', probationEndDate: '2027-01-30', mentorName: 'Тест Наставник', tasksDone: 3, tasksTotal: 8,
  tasksOverdue: 1, nextCheckpointDay: 30, nextCheckpointDue: '2026-12-01', missedCheckpoints: 0, decisionDue: true, overdue: true, ...over,
});

export const staffingFx = (): StaffingDto => ({
  asOf: '2026-12-10', thresholdPercent: 85,
  departments: [
    { departmentId: 'root-1', parentId: null, name: 'Полтавський кластер', plannedRate: 4, filledFte: 4, deviation: 0, fillPercent: 100, subtreePlannedRate: 10, subtreeFilledFte: 7, subtreeFillPercent: 70, belowThreshold: true,
      positions: [{ positionId: 'p1', positionName: 'Агроном', plannedRate: 4, filledFte: 4, deviation: 0, fillPercent: 100, people: 4 }] },
    { departmentId: 'd2', parentId: 'root-1', name: 'Ферма-1', plannedRate: 6, filledFte: 3, deviation: -3, fillPercent: 50, subtreePlannedRate: 6, subtreeFilledFte: 3, subtreeFillPercent: 50, belowThreshold: true, positions: [] },
  ],
});

export const teamFx = (n: number, from = 0, over: Partial<TeamDto> = {}): TeamDto => ({
  departments: [{ id: 'root-1', parentId: null, name: 'Полтавський кластер', headName: null }, { id: 'd2', parentId: 'root-1', name: 'Ферма-1', headName: 'Тест Керівник' }],
  people: Array.from({ length: n }, (_, i) => ({
    personId: `p${from + i}`, fullName: `Тест Працівник ${from + i}`, departmentId: 'd2', departmentName: 'Ферма-1', positionName: 'Агроном',
    startDate: '2024-03-01', tenureYears: 2.5, onAdaptation: from + i === 0,
  })),
  nextCursor: null,
  vacantSlots: [{ departmentId: 'd2', departmentName: 'Ферма-1', positionId: 'p9', positionName: 'Тракторист', vacantRate: 1 }],
  ...over,
});

export const presenceFx = (over: Partial<PresenceTileDto> = {}): PresenceTileDto => ({
  asOf: '2026-12-10', headcount: 180, working: 168, absent: 12, byKind: { annual: 6, unpaid: 1, sick: 3, maternity: 2, other: 0 },
  balanceWarn: { people: 9, warnDays: 28, asOf: '2026-12-09' }, freshness: absFresh(), ...over,
});

export const absenceRow = (over: Partial<AbsenceRowDto> = {}): AbsenceRowDto => ({
  personId: 'p1', fullName: 'Тест Агроном Один', departmentId: 'd2', departmentName: 'Ферма-1', positionName: 'Агроном',
  intervals: [{ kind: 'annual_leave', start: '2026-12-14', end: '2026-12-18', planned: false }], annualDaysLeft: 30, balanceWarn: true, ...over,
});

export const conflictFx = (over: Partial<AbsenceConflictDto> = {}): AbsenceConflictDto => ({
  departmentId: 'd2', departmentName: 'Ферма-1', positionName: 'Агроном', from: '2026-12-15', to: '2026-12-17', peakAbsent: 3, groupSize: 5, ...over,
});

export const absencesFx = (over: Partial<AbsencesDto> = {}): AbsencesDto => ({
  from: '2026-12-01', to: '2026-12-31', hasData: true, emptyStateMessage: null, freshness: absFresh(), peopleTotal: 3, truncated: false, balanceAsOf: '2026-12-09', balanceWarnDays: 28,
  rows: [
    absenceRow(),
    absenceRow({ personId: 'p2', fullName: 'Тест Агроном Два', intervals: [{ kind: 'sick_leave', start: '2026-11-28', end: '2026-12-03', planned: false }, { kind: 'annual_leave', start: '2026-12-15', end: '2026-12-22', planned: true }], annualDaysLeft: 10, balanceWarn: false }),
    absenceRow({ personId: 'p3', fullName: 'Тест Тракторист', positionName: 'Тракторист', intervals: [{ kind: 'maternity_leave', start: '2026-01-01', end: '2027-03-01', planned: false }], annualDaysLeft: null, balanceWarn: false }),
  ],
  conflicts: [conflictFx()], ...over,
});

export const deadlineFx = (over: Partial<DeadlineDto> = {}): DeadlineDto => ({
  kind: 'probation_end', personId: 'p1', fullName: 'Тест Новачок', departmentName: 'Ферма-1', positionName: 'Агроном', date: '2026-12-20', ...over,
});

export const deadlinesFx = (items: DeadlineDto[] = [deadlineFx(), deadlineFx({ kind: 'contract_end', fullName: 'Тест Сезонник', date: '2026-12-25' }), deadlineFx({ kind: 'absence_return', fullName: 'Тест Повернення', date: '2026-12-28' })]): DeadlinesDto => ({
  from: '2026-12-10', to: '2027-01-09', days: 30, truncated: false, items, dataFreshness: { structure: { importedAt: '2026-12-09T08:30:00Z' }, absences: absFresh() },
});
