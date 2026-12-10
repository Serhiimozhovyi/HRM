import { Routes } from '@angular/router';
import { permissionGuard } from '../../core/auth/guards';
import { PERMISSIONS } from '../../core/permissions';

/** `/military`: реєстр, запис, задачі й імпорт військового обліку (доступ лише військово-облікових ролей). */
export const MILITARY_ROUTES: Routes = [
  { path: '', pathMatch: 'full', loadComponent: () => import('./military-home').then((m) => m.MilitaryHome) },
  {
    path: 'records/:id',
    loadComponent: () => import('./military-record').then((m) => m.MilitaryRecord),
  },
  {
    path: 'tasks/:id', canActivate: [permissionGuard(PERMISSIONS.militaryHandle)], data: { military: true },
    loadComponent: () => import('../hr-control/task-card').then((m) => m.ControlTaskCard),
  },
  {
    path: 'import', canActivate: [permissionGuard(PERMISSIONS.militaryImport)],
    loadComponent: () => import('./military-import').then((m) => m.MilitaryImport),
  },
];
