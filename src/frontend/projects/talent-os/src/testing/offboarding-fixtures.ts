import { ExitCardDto, ExitInterviewStatusDto, ExitListItemDto, ExitReferenceDto, MyExitDto, TaskDto } from 'api';

/** Вигадані дані для тестів звільнення (без реальних осіб). */
export function exitTask(over: Partial<TaskDto> = {}): TaskDto {
  return {
    id: 'x1', title: 'Повернення ТМЦ: ноутбук', description: null, category: 'asset_return', phase: 'last_day', status: 'open',
    assigneeKind: 'role', assigneeRole: 'facilities', assigneeUserId: null, assigneeName: null, dueDate: '2026-12-30', overdue: false,
    requiresApproval: false, approvedBy: null, approvedAt: null, doneBy: null, doneAt: null, doneByName: null, comment: null, fileId: null,
    manual: false, processStep: 5, ...over,
  } as TaskDto;
}

export function interviews(over: Partial<ExitInterviewStatusDto>[] = []): ExitInterviewStatusDto[] {
  const base: ExitInterviewStatusDto[] = [
    { formCode: 'exit-leaver', respondent: 'leaver', submitted: false, declined: false, mode: null, submittedAt: null },
    { formCode: 'exit-manager', respondent: 'manager', submitted: false, declined: false, mode: null, submittedAt: null },
  ];
  return base.map((b, i) => ({ ...b, ...(over[i] ?? {}) }));
}

export function exitCard(over: Partial<ExitCardDto> = {}): ExitCardDto {
  return {
    id: 'e1', source: 'manual', onboardingCaseId: null, personId: 'p1', leaverName: 'Тестова Звільнена', positionName: 'Агроном', departmentId: 'd1',
    departmentName: 'Комерційний департамент', managerUserId: 'u-m', managerName: 'Керівник Тест', lastDay: '2026-12-30', noticeDate: '2026-12-10',
    status: 'in_progress', reasonCategory: 'voluntary', reasonCode: 'career_growth', legalBasis: 'kzpp-38', reasonComment: 'Коментар кадровика',
    rehire: null, rehireComment: null, managerConfirmedAt: null, orderAckAt: null, settlementAckAt: null, accountDeactivatedAt: null, orgEndDate: null,
    orgDateDiffers: false, templateId: 'tpl1', tasksDone: 0, tasksTotal: 1, steps: [
      { number: 1, status: 'unknown', title: 'Заява працівника' }, { number: 2, status: 'pending', title: 'Підтвердження керівника' },
      { number: 3, status: 'pending', title: 'Наказ про звільнення' }, { number: 4, status: 'pending', title: 'Обхідний лист' }, { number: 5, status: 'pending', title: 'Розрахунок' },
    ], tasks: [exitTask()], interviews: interviews(), version: 1, managerMissing: false, canManage: false, canEditPlan: false, canApprove: false,
    canReadReason: false, canReadInterview: false, closedAt: null, leaverUserId: 'u-l', leaverUserName: 'Тестова Звільнена', accountIssue: null, ...over,
  } as ExitCardDto;
}

export function exitListItem(over: Partial<ExitListItemDto> = {}): ExitListItemDto {
  return {
    id: 'e1', leaverName: 'Тестова Звільнена', positionName: 'Агроном', departmentId: 'd1', departmentName: 'Комерційний департамент', managerUserId: 'u-m',
    lastDay: '2026-12-30', source: 'manual', status: 'in_progress', reasonCategory: 'voluntary', managerMissing: false, orgDateDiffers: false, overdue: false,
    tasksDone: 1, tasksTotal: 4, ...over,
  } as ExitListItemDto;
}

export function exitReference(over: Partial<ExitReferenceDto> = {}): ExitReferenceDto {
  return {
    statuses: ['in_progress', 'separated', 'closed', 'cancelled'], categories: ['voluntary', 'involuntary', 'mutual', 'fixed_term_end', 'probation_failed', 'other'],
    reasons: [{ code: 'salary', category: 'voluntary', title: 'Оплата праці' }, { code: 'career_growth', category: 'voluntary', title: 'Кар’єрне зростання' }],
    legalBases: [{ code: 'kzpp-38', title: 'ст. 38 КЗпП — розірвання договору з ініціативи працівника' }],
    phases: ['before_last_day', 'last_day', 'after_last_day'], taskCategories: ['access_revoke', 'asset_return', 'handover', 'other'],
    assigneeKinds: ['role', 'manager', 'leaver'], interviewModes: ['self', 'conversation', 'paper'], ...over,
  } as ExitReferenceDto;
}

export function myExit(over: Partial<MyExitDto> = {}): MyExitDto {
  return {
    caseId: 'e1', lastDay: '2026-12-30', status: 'in_progress', positionName: 'Агроном', departmentName: 'Комерційний департамент',
    tasks: [exitTask({ id: 'm1', title: 'Передати свої задачі й файли керівнику', category: 'handover', phase: 'before_last_day', assigneeKind: 'leaver' })],
    interviews: [interviews()[0]], interviewOpen: true,
    reasons: [{ code: 'salary', category: 'voluntary', title: 'Оплата праці' }, { code: 'career_growth', category: 'voluntary', title: 'Кар’єрне зростання' }], ...over,
  } as MyExitDto;
}

export const exitForm = {
  code: 'exit-leaver', version: 1, title: 'Анкета працівника, що звільняється', respondent: 'leaver', questions: [
    { key: 'main_reason', text: 'Головна причина звільнення', type: 'reason', required: true },
    { key: 'pay', text: 'Оплата праці', type: 'scale5', required: true },
    { key: 'recommend', text: 'Чи порекомендували б ви компанію знайомим', type: 'yes_no', required: true },
    { key: 'comment', text: 'Коментар', type: 'text', required: false },
  ],
};
