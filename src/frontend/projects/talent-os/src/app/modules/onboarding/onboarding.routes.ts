import { Routes } from '@angular/router';
import { permissionGuard } from '../../core/auth/guards';
import { PERMISSIONS } from '../../core/permissions';

/** Справи новачків (`/onboarding`): список, ручне створення, картка. */
export const ONBOARDING_ROUTES: Routes = [
  { path: '', pathMatch: 'full', loadComponent: () => import('./cases/case-list').then((m) => m.CaseList) },
  {
    path: 'new', canActivate: [permissionGuard(PERMISSIONS.onboardingCaseManage)],
    loadComponent: () => import('./cases/case-create').then((m) => m.CaseCreate),
  },
  {
    path: 'tasks', canActivate: [permissionGuard(PERMISSIONS.onboardingTaskExecute)],
    loadComponent: () => import('./tasks/my-tasks').then((m) => m.MyTasks),
  },
  {
    path: 'control', canActivate: [permissionGuard(PERMISSIONS.onboardingCaseManage)],
    loadComponent: () => import('./control/case-control').then((m) => m.CaseControl),
  },
  {
    path: 'templates', canActivate: [permissionGuard(PERMISSIONS.onboardingTemplateRead)],
    children: [
      { path: '', pathMatch: 'full', loadComponent: () => import('./templates/template-list').then((m) => m.TemplateList) },
      {
        path: 'new', canActivate: [permissionGuard(PERMISSIONS.onboardingTemplateManage)],
        loadComponent: () => import('./templates/template-edit').then((m) => m.TemplateEdit),
      },
      { path: ':id', loadComponent: () => import('./templates/template-edit').then((m) => m.TemplateEdit) },
    ],
  },
  {
    path: 'access-matrix', canActivate: [permissionGuard(PERMISSIONS.onboardingTemplateRead)],
    loadComponent: () => import('./templates/access-matrix').then((m) => m.AccessMatrix),
  },
  { path: ':id/print', loadComponent: () => import('./cases/case-print').then((m) => m.CasePrint) },
  { path: ':id', loadComponent: () => import('./cases/case-page').then((m) => m.CasePage) },
];

/** «Мій план» новачка й «Мої підопічні» наставника (`/my`). */
export const MY_ONBOARDING_ROUTES: Routes = [
  { path: '', pathMatch: 'full', loadComponent: () => import('./my/my-plan').then((m) => m.MyPlan) },
  { path: 'mentees', loadComponent: () => import('./my/my-mentees').then((m) => m.MyMentees) },
];
