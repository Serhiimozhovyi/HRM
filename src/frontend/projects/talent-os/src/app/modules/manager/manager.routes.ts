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
      {
        path: 'engagement', canActivate: [permissionGuard(PERMISSIONS.engagementResultRead)],
        loadComponent: () => import('../engagement/engagement-page').then((m) => m.EngagementPage),
      },
      {
        path: 'kpi', canActivate: [permissionGuard(PERMISSIONS.engagementKpiManage)],
        loadComponent: () => import('../engagement/kpi-page').then((m) => m.KpiPage),
      },
      {
        path: 'agenda', canActivate: [permissionGuard(PERMISSIONS.engagementAgendaOwn)],
        loadComponent: () => import('../engagement/agenda-page').then((m) => m.AgendaPage),
      },
    ],
  },
];
