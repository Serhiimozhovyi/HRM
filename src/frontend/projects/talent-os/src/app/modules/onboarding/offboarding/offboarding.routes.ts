import { Routes } from '@angular/router';
import { permissionGuard } from '../../../core/auth/guards';
import { PERMISSIONS } from '../../../core/permissions';

/** Справи звільнення (`/offboarding`): список, нова справа, аналітика, картка. */
export const OFFBOARDING_ROUTES: Routes = [
  { path: '', pathMatch: 'full', loadComponent: () => import('./exit-list').then((m) => m.ExitList) },
  {
    path: 'new', canActivate: [permissionGuard(PERMISSIONS.offboardingCaseManage)],
    loadComponent: () => import('./exit-create').then((m) => m.ExitCreate),
  },
  {
    path: 'analytics', canActivate: [permissionGuard(PERMISSIONS.offboardingAnalyticsRead)],
    loadComponent: () => import('./exit-analytics').then((m) => m.ExitAnalytics),
  },
  { path: 'my', redirectTo: '/my-exit', pathMatch: 'full' },
  { path: ':id', loadComponent: () => import('./exit-page').then((m) => m.ExitPage) },
];
