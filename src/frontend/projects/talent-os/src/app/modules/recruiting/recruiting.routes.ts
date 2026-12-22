import { Routes } from '@angular/router';
import { permissionGuard } from '../../core/auth/guards';
import { PERMISSIONS } from '../../core/permissions';

export const RECRUITING_ROUTES: Routes = [
  {
    path: '',
    pathMatch: 'full',
    loadComponent: () => import('./requisition-list/requisition-list').then((m) => m.RequisitionList),
  },
  {
    path: 'new',
    canActivate: [permissionGuard(PERMISSIONS.requisitionCreate)],
    loadComponent: () => import('./requisition-create/requisition-create').then((m) => m.RequisitionCreate),
  },
  {
    path: 'templates',
    canActivate: [permissionGuard(PERMISSIONS.requisitionApprove)],
    loadComponent: () => import('./requisition-templates/requisition-templates').then((m) => m.RequisitionTemplates),
  },
  {
    path: ':id/edit',
    canActivate: [permissionGuard(PERMISSIONS.requisitionCreate)],
    loadComponent: () => import('./requisition-create/requisition-create').then((m) => m.RequisitionCreate),
  },
  {
    path: ':id',
    loadComponent: () => import('./requisition-detail/requisition-detail').then((m) => m.RequisitionDetail),
  },
];
