import { Routes } from '@angular/router';
import { authGuard, permissionGuard } from './core/auth/guards';
import { PERMISSIONS } from './core/permissions';
import { Shell } from './layout/shell';

/**
 * Один модуль — одна лінива гілка. Щоб додати модуль: створіть <module>.routes.ts, додайте рядок нижче
 * з permissionGuard і пункт у layout/shell.ts (див. src/frontend/CLAUDE.md).
 */
export const routes: Routes = [
  {
    path: '',
    component: Shell,
    canActivate: [authGuard],
    children: [
      { path: '', pathMatch: 'full', loadComponent: () => import('./modules/dashboard/dashboard').then((m) => m.Dashboard) },
      {
        path: 'recruiting/requisitions',
        canActivate: [permissionGuard(PERMISSIONS.requisitionRead)],
        loadChildren: () => import('./modules/recruiting/recruiting.routes').then((m) => m.RECRUITING_ROUTES),
      },
      {
        path: 'org/import',
        canActivate: [permissionGuard(PERMISSIONS.orgImport)],
        loadComponent: () => import('./modules/org/org-import').then((m) => m.OrgImport),
      },
      {
        path: 'admin/toggles',
        canActivate: [permissionGuard(PERMISSIONS.togglesRead)],
        loadComponent: () => import('./modules/admin/toggles').then((m) => m.Toggles),
      },
      { path: 'forbidden', loadComponent: () => import('./modules/forbidden').then((m) => m.Forbidden) },
    ],
  },
  { path: '**', redirectTo: '' },
];
