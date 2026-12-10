import {
  LearningAdminRowDto, LearningAssignmentDto, LearningCompletionDto, LearningCourseDto, LearningImportReportDto, LearningLmsStatusDto, LearningMineDto, LearningRequestDto,
  LearningTeamRowDto, LearningTeamSummaryDto,
} from 'api';

/** Вигадані дані (без реальних осіб і курсів) для специфікацій модуля розвитку. */
export const assignmentFx = (over: Partial<LearningAssignmentDto> = {}): LearningAssignmentDto => ({
  id: 'a1', courseId: 'c1', courseTitle: 'Охорона праці: щорічний інструктаж', courseUrl: 'https://lms.example.com/course/1', direction: 'safety', format: 'online', fromLms: true,
  hours: 2, kind: 'mandatory', source: 'lms:test', assignmentSource: 'bulk', status: 'assigned', displayStatus: 'assigned', assignedOn: '2026-12-01', dueOn: '2026-12-20',
  completedOn: null, completionSource: null, lmsEnrolStatus: 'enrolled', hasAccount: true, version: 1, ...over,
});

export const completionFx = (over: Partial<LearningCompletionDto> = {}): LearningCompletionDto => ({
  id: 'k1', courseId: 'c9', courseTitle: 'Ефективна комунікація', completedOn: '2026-11-15', hours: 4, score: 88, source: 'lms', lmsConfirmed: false, ...over,
});

export const mineFx = (over: Partial<LearningMineDto> = {}): LearningMineDto => ({
  linked: true, name: 'Працівник Вигаданий', position: 'Агроном', overdueCount: 1,
  mandatory: [assignmentFx(), assignmentFx({ id: 'a2', courseTitle: 'Пожежна безпека', displayStatus: 'overdue', dueOn: '2026-12-05', fromLms: false, lmsEnrolStatus: 'not_needed', courseUrl: null })],
  recommended: [assignmentFx({ id: 'a3', courseTitle: 'Excel для керівників', kind: 'recommended', dueOn: null, hours: 1.5 })],
  completed: [completionFx()], ...over,
});

export const courseFx = (over: Partial<LearningCourseDto> = {}): LearningCourseDto => ({
  id: 'c1', source: 'hrm', extRef: null, title: 'Лідерство для керівників', provider: 'Тренінговий центр', direction: 'soft', format: 'classroom', hours: 8, url: null, description: null,
  defaultDueDays: null, status: 'active', archivedFromSourceAt: null, fromLms: false, version: 1, ...over,
});

export const teamRowFx = (over: Partial<LearningTeamRowDto> = {}): LearningTeamRowDto => ({
  personId: 'p1', fullName: 'Працівник Вигаданий', positionName: 'Агроном', assigned: 2, inProgress: 1, completedYear: 3, overdue: 1, ...over,
});

export const teamSummaryFx = (over: Partial<LearningTeamSummaryDto> = {}): LearningTeamSummaryDto => ({
  employees: 40, assigned: 12, inProgress: 8, completed: 20, overdue: 3, inLearningPercent: 45, mandatoryCompletionPercent: 72, ...over,
});

export const adminRowFx = (over: Partial<LearningAdminRowDto> = {}): LearningAdminRowDto => ({
  id: 'a1', personId: 'p1', personName: 'Працівник Вигаданий', departmentName: 'Полтавський кластер', courseId: 'c1', courseTitle: 'Охорона праці: щорічний інструктаж', kind: 'mandatory',
  status: 'assigned', displayStatus: 'assigned', dueOn: '2026-12-20', lmsEnrolStatus: 'pending', hasAccount: true, version: 7, ...over,
});

export const requestFx = (over: Partial<LearningRequestDto> = {}): LearningRequestDto => ({
  id: 'r1', hrRequestId: 'h1', hrRequestNumber: 'HR-000123', personName: 'Працівник Вигаданий', departmentId: 'd1', departmentName: 'Полтавський кластер', programTitle: 'Курс бухгалтера',
  provider: 'Навчальний центр', format: 'external', dateFrom: '2027-01-10', dateTo: '2027-01-20', createdOn: '2026-12-08', dueOn: '2026-12-15', overdue: false, status: 'new', assignmentId: null, ...over,
});

export const lmsStatusFx = (over: Partial<LearningLmsStatusDto> = {}): LearningLmsStatusDto => ({
  adapter: 'manual', pullCourses: false, pullCompletions: false, enrol: false, syncOn: false, pending: 3, failed: 0, noLearner: 1, unenrolPending: 0,
  recent: [], ...over,
});

export const importReportFx = (over: Partial<LearningImportReportDto> = {}): LearningImportReportDto => ({
  adapter: 'manual', source: 'file', dryRun: true, confirmationRequired: false, exchangeId: 'x1', created: 3, updated: 1, unchanged: 0, archived: 0, restored: 0, rejected: 0, errors: [], ...over,
});
