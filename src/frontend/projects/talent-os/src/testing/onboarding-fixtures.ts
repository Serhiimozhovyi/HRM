import { CaseCardDto, CheckpointDto, QueueTaskDto, ReferenceDto, TaskDto } from 'api';

/** Вигадані дані для тестів онбордингу (без реальних осіб). */
export function task(over: Partial<TaskDto> = {}): TaskDto {
  return {
    id: 't1', title: 'Ноутбук за посадою', description: null, category: 'equipment', phase: 'preboarding', status: 'open',
    assigneeKind: 'role', assigneeRole: 'it_admin', assigneeUserId: null, assigneeName: null, dueDate: '2026-12-20', overdue: false,
    requiresApproval: false, approvedBy: null, approvedAt: null, doneBy: null, doneAt: null, doneByName: null, comment: null, fileId: null,
    manual: false, processStep: 6, ...over,
  } as TaskDto;
}

export function checkpoint(over: Partial<CheckpointDto> = {}): CheckpointDto {
  return {
    id: 'cp7', day: 7, title: 'Анкета працівника', dueDate: '2026-12-29', status: 'due', meetingWith: null, meetingHeldAt: null,
    forms: ['employee-7'], submittedForms: [], ...over,
  } as CheckpointDto;
}

export function card(over: Partial<CaseCardDto> = {}): CaseCardDto {
  return {
    id: 'c1', newcomerName: 'Тестова Новачка', personalEmail: 'nc@example.test', workEmail: null, positionName: 'Агроном', departmentName: 'Комерційний департамент',
    departmentId: 'd1', source: 'recruiting', status: 'preboarding', startDate: '2026-12-22', firstDayTime: '09:00:00', workAddress: 'вул. Вигадана, 1',
    meetBy: 'Наставник', probationEndDate: '2027-03-21', managerName: 'Керівник Тест', managerUserId: 'u-m', mentorName: null, mentorUserId: null,
    newcomerUserId: null, templateId: 'tpl1', templateName: 'Агроном', paperMode: false, positionCheck: false, version: 1, dayNumber: null,
    probationDays: 90, tasksDone: 0, tasksTotal: 1, welcomeReady: false, welcomeOutdated: false, welcomeSentAt: null, welcomeVersion: 0,
    cancelReason: null, canSeeFeedback: false, managerMissing: false, canManage: false, canEditPlan: false, canApprove: false, decision: null, checkpoints: [], tasks: [task()], steps: [
      { number: 1, status: 'done', title: 'Найм' }, { number: 2, status: 'unknown', title: 'Анкета' }, { number: 3, status: 'unknown', title: 'Перевірка' },
      { number: 4, status: 'pending', title: '1С' }, { number: 5, status: 'pending', title: 'DocNet' }, { number: 6, status: 'in_progress', title: 'Доступи' },
      { number: 7, status: 'pending', title: 'Документи' }, { number: 8, status: 'pending', title: 'Адаптація' },
    ], ...over,
  } as CaseCardDto;
}

export function queueTask(over: Partial<QueueTaskDto> = {}): QueueTaskDto {
  return {
    taskId: 'q1', caseId: 'c1', title: 'Обліковий запис і пошта', description: null, category: 'account', phase: 'preboarding', dueDate: '2026-12-20',
    overdue: false, status: 'open', newcomerName: 'Тестова Новачка', positionName: 'Агроном', departmentName: 'Комерційний департамент',
    startDate: '2026-12-22', workEmail: null, assigneeRole: 'it_admin', requiresApproval: false, fileId: null, comment: null, ...over,
  } as QueueTaskDto;
}

export function reference(over: Partial<ReferenceDto> = {}): ReferenceDto {
  return {
    phases: ['preboarding', 'first_day', 'probation'], categories: ['account', 'access', 'equipment', 'workplace', 'hr_document', 'meeting', 'learning', 'other'],
    assigneeKinds: ['role', 'manager', 'mentor', 'newcomer'], assigneeRoles: ['hr_admin', 'it_admin', 'facilities'], decisions: ['passed', 'extended', 'terminated_early'],
    checkpoints: [], probationDays: 90, probationMaxDays: 180, probationEnabled: true, cabinetEnabled: true, welcomeAutoSend: false, templateProposals: false, ...over,
  } as ReferenceDto;
}
