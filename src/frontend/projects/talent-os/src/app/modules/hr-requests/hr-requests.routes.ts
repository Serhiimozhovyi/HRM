import { Routes } from '@angular/router';
import { permissionGuard } from '../../core/auth/guards';
import { PERMISSIONS } from '../../core/permissions';

/** Запити керівника до HR (`/hr-requests`): список, новий запит, правка чернетки, картка. */
export const HR_REQUEST_ROUTES: Routes = [
  { path: '', pathMatch: 'full', loadComponent: () => import('./request-list').then((m) => m.RequestList) },
  {
    path: 'new', canActivate: [permissionGuard(PERMISSIONS.hrRequestCreate)],
    loadComponent: () => import('./request-form').then((m) => m.RequestForm),
  },
  {
    path: ':id/edit', canActivate: [permissionGuard(PERMISSIONS.hrRequestCreate)],
    loadComponent: () => import('./request-form').then((m) => m.RequestForm),
  },
  { path: ':id', loadComponent: () => import('./request-card').then((m) => m.RequestCard) },
];
