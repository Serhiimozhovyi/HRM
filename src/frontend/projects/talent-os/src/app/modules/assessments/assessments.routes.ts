import { Routes } from '@angular/router';
import { permissionGuard } from '../../core/auth/guards';
import { PERMISSIONS } from '../../core/permissions';

/** Оцінка 360 (`/development/assessments`): HR — сесії й моделі, керівник — `/team`. Свої анкети — `/me/assessments`. */
export const ASSESSMENT_ROUTES: Routes = [
  { path: '', pathMatch: 'full', canActivate: [permissionGuard(PERMISSIONS.assessmentManage)], loadComponent: () => import('./sessions').then((m) => m.AssessmentSessionsPage) },
  { path: 'models', canActivate: [permissionGuard(PERMISSIONS.assessmentManage)], loadComponent: () => import('./models').then((m) => m.CompetencyModels) },
  { path: 'team', canActivate: [permissionGuard(PERMISSIONS.assessmentRead)], loadComponent: () => import('./team').then((m) => m.AssessmentTeamPage) },
  { path: ':id', canActivate: [permissionGuard(PERMISSIONS.assessmentManage)], loadComponent: () => import('./session-page').then((m) => m.AssessmentSessionPage) },
];
