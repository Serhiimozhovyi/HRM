import { Routes } from '@angular/router';
import { permissionGuard } from '../../core/auth/guards';
import { PERMISSIONS } from '../../core/permissions';

/** Анкети для кадровика: `/portal/questionnaires`. */
export const PORTAL_ROUTES: Routes = [
  { path: '', pathMatch: 'full', loadComponent: () => import('./questionnaire-list').then((m) => m.QuestionnaireList) },
  { path: ':id', loadComponent: () => import('./questionnaire-detail').then((m) => m.QuestionnaireDetail) },
  { path: ':id/personal-sheet', loadComponent: () => import('./personal-sheet').then((m) => m.PersonalSheet) },
];

/** Служба безпеки: `/security/questionnaires` (розділ IV, документи, висновок). */
export const SECURITY_ROUTES: Routes = [
  {
    path: '', pathMatch: 'full', data: { security: true },
    loadComponent: () => import('./questionnaire-list').then((m) => m.QuestionnaireList),
  },
  {
    path: ':id',
    canActivate: [permissionGuard(PERMISSIONS.questionnaireSecurity)],
    loadComponent: () => import('./security-detail').then((m) => m.SecurityDetail),
  },
];
