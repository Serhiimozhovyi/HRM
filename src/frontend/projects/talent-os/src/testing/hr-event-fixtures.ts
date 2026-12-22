import { HrEventActionsDto, HrEventCardDto, HrEventExchangeDto, HrEventItemDto, HrEventStepDto } from 'api';

/** Вигадані дані для тестів кадрових подій (без реальних осіб, номерів наказів і сум). */
export const noEventActions: HrEventActionsDto = {
  canCancel: false, canClaim: false, canComplete: false, canRetry: false, canSkip: false, noteRequired: false,
  referenceDateRequired: false, referenceRequired: false, reopenStep: null,
};

export function hrEventItem(over: Partial<HrEventItemDto> = {}): HrEventItemDto {
  return {
    id: 'e1', number: 'HE-000123', kind: 'transfer', kindName: 'Переведення', origin: 'manual', status: 'in_progress', currentStep: 'onec', currentStepName: 'Наказ у 1С',
    currentStepDueOn: '2026-12-16', overdue: false, personId: 'p1', personName: 'Працівник Вигаданий', positionName: 'Комірник', departmentId: 'd1', departmentName: 'Склад 2',
    targetDepartmentId: null, targetDepartmentName: null, targetPositionId: null, targetPositionName: null, effectiveDate: '2026-12-18', handlerUserId: 'u1', handlerName: 'Кадровик Т.',
    mine: false, checks: [], mismatchCode: null, backfilled: false, createdAt: '2026-12-10T08:00:00Z', version: 3, ...over,
  };
}

export function hrEventStep(over: Partial<HrEventStepDto> = {}): HrEventStepDto {
  return {
    code: 'prepare', name: 'Дані й документи', seq: 1, status: 'done', activatedAt: '2026-12-10T08:00:00Z', dueOn: null, overdue: false, doneAt: '2026-12-10T09:00:00Z', doneByUserId: 'u1',
    doneByName: 'Кадровик Т.', doneOrigin: 'manual', reference: null, referenceDate: null, note: '', skipReason: '', externalRef: null, ...over,
  };
}

/** Картка: «Дані й документи» виконано, поточний — «Наказ у 1С». */
export function hrEventCard(over: Partial<HrEventCardDto> = {}, item: Partial<HrEventItemDto> = {}): HrEventCardDto {
  return {
    event: hrEventItem(item), sourceRef: null, requestId: null, employmentId: 'em1', staffingUnitId: null, temporaryUntil: null, note: '', cancelReason: '', doneAt: null, cancelledAt: null,
    steps: [
      hrEventStep(),
      hrEventStep({ code: 'onec', name: 'Наказ у 1С', seq: 2, status: 'active', dueOn: '2026-12-16', doneAt: null, doneByUserId: null, doneByName: null, doneOrigin: null }),
      hrEventStep({ code: 'docnet', name: 'Підписання в DocNet', seq: 3, status: 'pending', dueOn: null, doneAt: null, doneByUserId: null, doneByName: null, doneOrigin: null }),
      hrEventStep({ code: 'confirm', name: 'Зміна в копії 1С', seq: 4, status: 'pending', dueOn: null, doneAt: null, doneByUserId: null, doneByName: null, doneOrigin: null }),
    ],
    history: [{ kind: 'created', step: null, byUserId: 'u1', byName: 'Кадровик Т.', at: '2026-12-10T08:00:00Z', data: {} }],
    actions: noEventActions, version: 3, sourceStatus: null, sourceSyncedAt: null, sourceAttachedAt: null, request: null, accessChange: null, ...over,
  };
}

export function hrExchange(over: Partial<HrEventExchangeDto> = {}): HrEventExchangeDto {
  return {
    id: 'x1', system: 'onec', adapter: 'manual', operation: 'export', format: 'xlsx', status: 'ok', errorCode: null, externalRef: null, eventCount: 1, byUserId: 'u1', byName: 'Кадровик Т.',
    at: '2026-12-11T09:15:00Z', ...over,
  };
}
