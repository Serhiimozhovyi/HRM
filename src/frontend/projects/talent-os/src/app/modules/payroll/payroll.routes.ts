import { Routes } from '@angular/router';
import { permissionGuard } from '../../core/auth/guards';
import { PERMISSIONS } from '../../core/permissions';

/** `/payroll`: контроль ФОП і завантаження бюджету й нарахувань. */
export const PAYROLL_ROUTES: Routes = [
  { path: '', pathMatch: 'full', loadComponent: () => import('./payroll-control').then((m) => m.PayrollControl) },
  {
    path: 'import', canActivate: [permissionGuard(PERMISSIONS.payrollImport)],
    loadComponent: () => import('./payroll-import').then((m) => m.PayrollImport),
  },
];
