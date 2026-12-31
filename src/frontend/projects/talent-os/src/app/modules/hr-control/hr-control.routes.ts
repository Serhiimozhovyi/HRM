import { Routes } from '@angular/router';
import { anyPermissionGuard } from '../../core/auth/guards';
import { PERMISSIONS } from '../../core/permissions';
import { CONTROL_PERMISSIONS } from './control-common';

/** `/hr-control`: екран контролю, картка задачі, картка повідомлення керівника (кожен маршрут має власний дозвіл). */
export const HR_CONTROL_ROUTES: Routes = [
  {
    path: '', pathMatch: 'full', canActivate: [anyPermissionGuard(...CONTROL_PERMISSIONS)],
    loadComponent: () => import('./hr-control-home').then((m) => m.HrControlHome),
  },
  {
    path: 'tasks/:id', canActivate: [anyPermissionGuard(...CONTROL_PERMISSIONS)],
    loadComponent: () => import('./task-card').then((m) => m.ControlTaskCard),
  },
  {
    path: 'notices/:id', canActivate: [anyPermissionGuard(PERMISSIONS.deadlineNotice, PERMISSIONS.dataCheckPay)],
    loadComponent: () => import('./notice-card').then((m) => m.NoticeCard),
  },
];
