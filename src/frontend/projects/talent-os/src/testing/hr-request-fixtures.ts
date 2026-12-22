import { HrRequestActionsDto, HrRequestCardDto, HrRequestListItemDto, HrRequestTypesDto } from 'api';

/** Вигадані дані для тестів запитів до HR (без реальних осіб і сум). */
export function hrTypes(): HrRequestTypesDto {
  const t = (code: string, subject: string, visibility: string, name = code) => ({
    code, name, description: `Опис ${name}`, category: 'personnel', fulfilment: code === 'dismissal' ? 'offboarding' : 'manual', formVersion: 1, slaDays: 5, subject, visibility,
  });
  return {
    types: [t('salary_change', 'required', 'restricted'), t('training', 'required', 'scope'), t('dismissal', 'required', 'restricted'), t('hr_question', 'optional', 'scope')],
    links: [{ code: 'new-requisition', title: 'Нова вакансія (заявка на підбір)', route: '/recruiting/requisitions' }],
  };
}

export const noActions: HrRequestActionsDto = {
  canAttach: false, canCancel: false, canClaim: false, canComment: false, canCommentInternal: false, canCopy: false, canDecide: false, canDelete: false,
  canDone: false, canEdit: false, canSubmit: false,
};

export function hrListItem(over: Partial<HrRequestListItemDto> = {}): HrRequestListItemDto {
  return {
    id: 'r1', number: 'HR-000001', typeCode: 'training', typeName: 'Навчання', status: 'in_approval', awaiting: 'none', departmentId: 'd1', departmentName: 'Комерційний департамент',
    createdAt: '2026-12-10T08:00:00Z', dueOn: '2026-12-20', engine: 'manual', handlerUserId: null, initiatorName: 'Керівник Тест', initiatorUserId: 'u1', mine: true, overdue: false,
    positionName: 'Агроном', subjectName: 'Працівник Вигаданий', submittedAt: '2026-12-10T08:05:00Z', ...over,
  };
}

export function hrCard(over: Partial<HrRequestCardDto> = {}): HrRequestCardDto {
  return {
    id: 'r1', number: 'HR-000001', typeCode: 'salary_change', typeName: 'Зміна окладу', category: 'pay', fulfilment: 'manual', visibility: 'restricted', status: 'in_approval',
    awaiting: 'none', departmentId: 'd1', departmentName: 'Комерційний департамент', positionName: 'Агроном', subjectName: 'Працівник Вигаданий', subjectPersonId: 'p1',
    subjectEmploymentId: 'e1', initiatorUserId: 'u1', initiatorName: 'Керівник Тест', handlerUserId: null, handlerName: null, submittedAt: '2026-12-10T08:05:00Z', dueOn: '2026-12-20',
    effectiveDate: '2026-12-15', overdue: false, outcome: null, decidedAt: null, decidedByName: null, decidedByUserId: null, decisionComment: null, doneAt: null, doneNote: null,
    cancelledAt: null, cancelReason: null, copiedFromId: null, purged: false, formVersion: 1, version: 1,
    form: { newSalary: 12345, effectiveDate: '2026-12-15', justification: 'Вигадане обґрунтування' },
    personNames: {},
    files: [], history: [{ id: 'h1', kind: 'submitted', fromStatus: 'draft', toStatus: 'submitted', actorUserId: 'u1', actorName: 'Керівник Тест', at: '2026-12-10T08:05:00Z', data: {} }],
    comments: [], process: { runId: 'run1', engine: 'manual', status: 'running', assigneeName: null, assigneeUserId: null, claimedAt: null, engineChanged: false },
    actions: noActions, hrEvent: null, payReview: null, ...over,
  };
}
