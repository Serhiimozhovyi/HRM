import { Routes } from '@angular/router';
import { permissionGuard } from '../../core/auth/guards';
import { PERMISSIONS } from '../../core/permissions';

/** «Кабінет керівника» (`/manager`): головна, команда, відсутності, строки, вакансії, новачки. «Вхідні» (`/manager/inbox`) реєструються окремо — вони не потребують дозволу кабінету. */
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
        path: 'absences', canActivate: [permissionGuard(PERMISSIONS.managerAbsenceRead)],
        loadComponent: () => import('./manager-absences').then((m) => m.ManagerAbsences),
      },
      { path: 'people', loadComponent: () => import('./manager-people').then((m) => m.ManagerPeople) },
      { path: 'risks', loadComponent: () => import('./manager-risks').then((m) => m.ManagerRisks) },
      {
        path: 'deadlines', canActivate: [permissionGuard(PERMISSIONS.managerTeamRead)],
        loadComponent: () => import('./manager-deadlines').then((m) => m.ManagerDeadlines),
      },
      {
        path: 'training', canActivate: [permissionGuard(PERMISSIONS.learningTeamRead)],
        loadComponent: () => import('./manager-training').then((m) => m.ManagerTraining),
      },
      {
        path: 'newcomers', canActivate: [permissionGuard(PERMISSIONS.onboardingCaseRead)],
        loadComponent: () => import('./manager-newcomers').then((m) => m.ManagerNewcomers),
      },
    ],
  },
];
