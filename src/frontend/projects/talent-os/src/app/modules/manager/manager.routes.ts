import { Routes } from '@angular/router';
import { permissionGuard } from '../../core/auth/guards';
import { PERMISSIONS } from '../../core/permissions';

/** «Кабінет керівника» (`/manager`): головна, команда, вакансії, новачки. «Вхідні» (`/manager/inbox`) реєструються окремо — вони не потребують дозволу кабінету. */
export const MANAGER_ROUTES: Routes = [
  {
    path: '',
    loadComponent: () => import('./manager-layout').then((m) => m.ManagerLayout),
    children: [
      { path: '', pathMatch: 'full', loadComponent: () => import('./manager-home').then((m) => m.ManagerHome) },
      {
        path: 'team', canActivate: [permissionGuard(PERMISSIONS.managerTeamRead)],
        loadComponent: () => import('./manager-team').then((m) => m.ManagerTeam),
      },
      {
        path: 'vacancies', canActivate: [permissionGuard(PERMISSIONS.vacancyRead)],
        loadComponent: () => import('./manager-vacancies').then((m) => m.ManagerVacancies),
      },
      {
        path: 'newcomers', canActivate: [permissionGuard(PERMISSIONS.onboardingCaseRead)],
        loadComponent: () => import('./manager-newcomers').then((m) => m.ManagerNewcomers),
      },
    ],
  },
];
