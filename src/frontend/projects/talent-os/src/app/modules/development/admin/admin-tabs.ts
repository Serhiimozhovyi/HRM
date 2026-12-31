import { PERMISSIONS } from '../../../core/permissions';

/** Вкладки керування навчанням і право, з яким відкривається кожна (те саме, що в маршруті). */
export const ADMIN_TABS = [
  { key: 'assignments', permission: PERMISSIONS.learningAssignmentManage },
  { key: 'completed', permission: PERMISSIONS.learningAssignmentManage },
  { key: 'courses', permission: PERMISSIONS.learningCatalogRead },
  { key: 'programs', permission: PERMISSIONS.learningCatalogRead },
  { key: 'rules', permission: PERMISSIONS.learningRuleManage },
  { key: 'lms', permission: PERMISSIONS.learningLmsImport },
] as const;
