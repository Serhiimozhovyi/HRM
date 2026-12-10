import { Routes } from '@angular/router';
import { permissionGuard } from '../../core/auth/guards';
import { PERMISSIONS } from '../../core/permissions';

/** `/development/*`: кожен екран має власний дозвіл; `/me/learning` («Моє навчання») підключено окремо в app.routes. */
export const DEVELOPMENT_ROUTES: Routes = [
  { path: '', pathMatch: 'full', redirectTo: 'team' },
  {
    path: 'team', canActivate: [permissionGuard(PERMISSIONS.learningTeamRead)],
    loadComponent: () => import('./team-page').then((m) => m.DevelopmentTeam),
  },
  {
    path: 'people/:id', canActivate: [permissionGuard(PERMISSIONS.learningTeamRead)],
    loadComponent: () => import('./person-learning').then((m) => m.PersonLearning),
  },
  {
    path: 'catalog', canActivate: [permissionGuard(PERMISSIONS.learningCatalogRead)],
    loadComponent: () => import('./catalog-page').then((m) => m.CatalogPage),
  },
  {
    path: 'assignments', canActivate: [permissionGuard(PERMISSIONS.learningAssignmentManage)],
    loadComponent: () => import('./assignments-page').then((m) => m.AssignmentsPage),
  },
  {
    path: 'requests', canActivate: [permissionGuard(PERMISSIONS.learningRequestHandle)],
    loadComponent: () => import('./requests-page').then((m) => m.RequestsPage),
  },
  {
    path: 'requests/:id', canActivate: [permissionGuard(PERMISSIONS.learningRequestHandle)],
    loadComponent: () => import('./request-card').then((m) => m.LearningRequestCard),
  },
  {
    path: 'lms', canActivate: [permissionGuard(PERMISSIONS.learningLmsImport)],
    loadComponent: () => import('./lms-page').then((m) => m.LmsPage),
  },
];
