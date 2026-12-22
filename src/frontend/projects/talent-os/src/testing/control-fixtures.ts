import {
  HrControlDeadlineDto, HrControlSummaryDto, HrControlTaskActionsDto, HrControlTaskCardDto, HrControlTaskItemDto, MilitaryChangeDto, MilitaryRecordCardDto,
  MilitaryRecordItemDto, MilitarySummaryDto,
} from 'api';

/** Вигадані дані для тестів строків, контролю даних і військового обліку (жодних реальних осіб і реквізитів). */
export function deadline(over: Partial<HrControlDeadlineDto> = {}): HrControlDeadlineDto {
  return {
    id: 'dl1', kind: 'contract_end', kindName: 'строковий договір', dueOn: '2026-12-17', daysLeft: 7, status: 'active', departmentId: 'd1',
    departmentName: 'Комерційний департамент', personId: 'p1', personName: 'Працівник Вигаданий', positionName: 'Агроном', managerNotified: true,
    steps: [{ threshold: 30, status: 'sent', audiences: ['hr', 'manager'], at: '2026-11-17T04:30:00Z' }, { threshold: 14, status: 'skipped', audiences: ['hr'], at: '2026-11-30T04:30:00Z' }],
    taskId: 't1', taskStatus: 'open', ...over,
  };
}

export function controlSummary(over: Partial<HrControlSummaryDto> = {}): HrControlSummaryDto {
  return {
    dataCheckEnabled: true, deadlinesEnabled: true, overdueRequests: 2,
    deadlines: [{ kind: 'contract_end', name: 'строковий договір', count: 3, overdue: 1 }, { kind: 'probation_end', name: 'випробувальний термін', count: 2, overdue: 0 }],
    dataTasks: [{ kind: 'data.missing-hire-date', name: 'Немає дати прийому', count: 2, overdue: 1 }, { kind: 'data.no-manager', name: 'Працівник без керівника', count: 1, overdue: 0 }],
    lastDataCheck: { job: 'data-check', startedAt: '2026-12-10T01:15:00Z', finishedAt: '2026-12-10T01:15:05Z', found: 3, opened: 1, closed: 0, failed: 0, errorCode: null, manual: false },
    lastDeadlines: null, overdueProcesses: 0, unfinishedProcesses: 0, ...over,
  };
}

export const noTaskActions: HrControlTaskActionsDto = {
  canClaim: false, canDismiss: false, canReopen: false, canResolve: false, canStage: false, dismissReasons: [], resolutions: [],
};

export function taskItem(over: Partial<HrControlTaskItemDto> = {}): HrControlTaskItemDto {
  return {
    id: 't1', area: 'deadline', kind: 'deadline.contract_end', kindName: 'строковий договір', status: 'open', stage: null, resolution: null, departmentId: 'd1',
    departmentName: 'Комерційний департамент', personId: 'p1', personName: 'Працівник Вигаданий', positionName: 'Агроном', dueOn: '2026-12-17', firstSeenOn: '2026-11-17',
    lastSeenOn: '2026-12-10', assigneeUserId: null, assigneeName: null, mine: false, ...over,
  };
}

export function taskCard(over: Partial<HrControlTaskCardDto> = {}): HrControlTaskCardDto {
  return {
    task: taskItem(), rule: null, deadlineDueOn: '2026-12-17', managerNotified: true, note: '', version: 5, history: [{ kind: 'opened', code: null, actorUserId: null, actorName: null, at: '2026-11-17T04:30:00Z' }],
    steps: [{ threshold: 30, status: 'sent', audiences: ['hr', 'manager'], at: '2026-11-17T04:30:00Z' }],
    actions: { canClaim: true, canResolve: true, canDismiss: false, canReopen: false, canStage: false, dismissReasons: [], resolutions: ['extended', 'ended', 'other'] },
    ...over,
  };
}

export function militaryRecord(over: Partial<MilitaryRecordItemDto> = {}): MilitaryRecordItemDto {
  return {
    id: 'm1', personId: 'p1', personName: 'Працівник Вигаданий', positionName: 'Агроном', departmentId: 'd1', departmentName: 'Комерційний департамент',
    registrationStatus: 'liable', serviceStatus: 'none', reserved: true, reservedUntil: '2026-12-17', daysLeft: 7, removed: false, deferred: false, deferredUntil: null,
    steps: [{ threshold: 60, status: 'sent', audiences: ['task'], at: '2026-10-18T04:30:00Z' }, { threshold: 30, status: 'sent', audiences: ['repeat'], at: '2026-11-17T04:30:00Z' }],
    taskId: 'mt1', taskStage: 'documents', ...over,
  };
}

export function militarySummary(over: Partial<MilitarySummaryDto> = {}): MilitarySummaryDto {
  return {
    total: 20, liable: 12, reserved: 6, deferred: 2, reservedPercent: 50, reservationDueSoon: 3, mobilized: 2, demobilized: 1, detailsChanged: 4,
    changesLast7Days: [{ kind: 'mobilized', count: 1 }, { kind: 'reservation_changed', count: 2 }],
    lastDeadlines: { job: 'military-deadlines', startedAt: '2026-12-10T04:30:00Z', finishedAt: '2026-12-10T04:30:02Z', found: 6, opened: 1, closed: 0, failed: 0, errorCode: null, manual: false },
    lastDataCheck: null, ...over,
  };
}

export function militaryChange(over: Partial<MilitaryChangeDto> = {}): MilitaryChangeDto {
  return {
    id: 'c1', recordId: 'm1', personName: 'Працівник Вигаданий', at: '2026-12-09T08:00:00Z', kind: 'reservation_changed', fields: ['reserved', 'reserved_until'],
    values: { reserved: { was: 'false', became: 'true' }, reserved_until: { was: null, became: '2026-12-17' } }, ...over,
  };
}

export function militaryCard(over: Partial<MilitaryRecordCardDto> = {}): MilitaryRecordCardDto {
  return {
    record: militaryRecord(), reservedFrom: '2026-06-17', mobilizedOn: null, demobilizedOn: null, tcc: 'Тестовий ТЦК', reservationRef: 'Рішення № 1 від 17.06.2026', source: 'file:org',
    changes: [militaryChange()], tasks: [taskItem({ id: 'mt1', area: 'military', kind: 'military.reservation', kindName: 'Строк бронювання', stage: 'documents' })], ...over,
  };
}
