import { Routes } from '@angular/router';
import { permissionGuard } from '../../core/auth/guards';
import { PERMISSIONS } from '../../core/permissions';

/** Робочий простір психолога (`/psych`): доступ — дозвіл `psych.workspace` (плюс активний рядок складу на бекенді). */
export const PSYCH_ROUTES: Routes = [
  {
    path: '',
    loadComponent: () => import('./psych-layout').then((m) => m.PsychLayout),
    children: [
      { path: '', pathMatch: 'full', loadComponent: () => import('./psych-dashboard').then((m) => m.PsychDashboard) },
      { path: 'schedule', loadComponent: () => import('./psych-schedule').then((m) => m.PsychSchedule) },
      { path: 'consultations', loadComponent: () => import('./consultation-list').then((m) => m.ConsultationList) },
      { path: 'consultations/:id', loadComponent: () => import('./consultation-card').then((m) => m.ConsultationCard) },
      { path: 'clients/:id', loadComponent: () => import('./client-history').then((m) => m.ClientHistory) },
      { path: 'assessments', loadComponent: () => import('./assessment-queue').then((m) => m.AssessmentQueue) },
      { path: 'assessments/:id', loadComponent: () => import('./assessment-card').then((m) => m.AssessmentCard) },
      { path: 'groups', loadComponent: () => import('./psych-groups').then((m) => m.PsychGroups) },
      { path: 'materials', loadComponent: () => import('./psych-materials').then((m) => m.PsychMaterials) },
      { path: 'reports', data: { profile: 'service' }, loadComponent: () => import('./stats/psych-reports').then((m) => m.PsychReports) },
      { path: 'access-log', loadComponent: () => import('./access-log').then((m) => m.AccessLog) },
      { path: 'profile', loadComponent: () => import('./my-profile').then((m) => m.MyProfile) },
      {
        path: 'staff', canActivate: [permissionGuard(PERMISSIONS.psychStaffManage)],
        loadComponent: () => import('./staff-page').then((m) => m.StaffPage),
      },
    ],
  },
];
