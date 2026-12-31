import { inject } from '@angular/core';
import { Router, Routes } from '@angular/router';
import { anyPermissionGuard, permissionGuard } from '../../core/auth/guards';
import { PERMISSIONS } from '../../core/permissions';
import { AuthService } from '../../core/auth/auth.service';

/** Пряма адреса пункту → черга з відкритою панеллю (`/development?peek=<черга>:<id>`). */
const peek = (role: string) => ({ params }: { params: Record<string, string> }) =>
  inject(Router).createUrlTree(['/development'], { queryParams: { peek: `${role}:${params['id']}` } });

const QUEUE_PERMISSIONS = [PERMISSIONS.learningRequestHandle, PERMISSIONS.learningRuleManage, PERMISSIONS.learningIdpManage];
const queuesGuard = () => {
  const auth = inject(AuthService);
  if (QUEUE_PERMISSIONS.some((p) => auth.hasPermission(p))) return true;
  return inject(Router).parseUrl(auth.hasPermission(PERMISSIONS.learningEventsRead) ? '/development/events' : '/forbidden');
};

const reserveGuard = anyPermissionGuard(PERMISSIONS.learningReserveRead, PERMISSIONS.learningReserveManage);

export const DEVELOPMENT_ROUTES: Routes = [
  // Робочі черги — лише ролям навчання; з самим «читанням заходів» (hradmin, рішення 2026-12-14) — одразу на «Заходи».
  { path: '', pathMatch: 'full', canActivate: [queuesGuard], loadComponent: () => import('./development-work').then((m) => m.DevelopmentWork) },
  // Керування навчанням: спільні вкладки, у кожної сторінки своя адреса й право, якого вимагає її список на сервері.
  {
    path: '', loadComponent: () => import('./admin/admin-hub').then((m) => m.AdminHub),
    children: [
      { path: 'courses', canActivate: [permissionGuard(PERMISSIONS.learningCatalogRead)], loadComponent: () => import('./catalog/courses').then((m) => m.Courses) },
      { path: 'assignments', canActivate: [permissionGuard(PERMISSIONS.learningAssignmentManage)], loadComponent: () => import('./assignments/assignments').then((m) => m.Assignments) },
      { path: 'completed', canActivate: [permissionGuard(PERMISSIONS.learningAssignmentManage)], loadComponent: () => import('./admin/completed-report').then((m) => m.CompletedReport) },
      { path: 'programs', canActivate: [permissionGuard(PERMISSIONS.learningCatalogRead)], loadComponent: () => import('./programs/programs').then((m) => m.Programs) },
      { path: 'rules', canActivate: [permissionGuard(PERMISSIONS.learningRuleManage)], loadComponent: () => import('./rules/rules').then((m) => m.Rules) },
      { path: 'lms', canActivate: [permissionGuard(PERMISSIONS.learningLmsImport)], loadComponent: () => import('./lms/lms').then((m) => m.Lms) },
    ],
  },
  { path: 'training-types', canActivate: [permissionGuard(PERMISSIONS.learningCatalogManage)], loadComponent: () => import('./training-types').then((m) => m.TrainingTypes) },
  { path: 'needs', canActivate: [anyPermissionGuard(PERMISSIONS.learningEventsManage, PERMISSIONS.learningEventsReport)], loadComponent: () => import('./needs').then((m) => m.Needs) },
  { path: 'events', canActivate: [permissionGuard(PERMISSIONS.learningEventsRead)], loadComponent: () => import('./events').then((m) => m.TrainingEvents) },
  { path: 'ratings', canActivate: [permissionGuard(PERMISSIONS.learningEventsManage)], loadComponent: () => import('./training-ratings').then((m) => m.TrainingRatings) },
  { path: 'briefings', canActivate: [permissionGuard(PERMISSIONS.learningBriefingRecord)], loadComponent: () => import('./briefings').then((m) => m.BriefingsPage) },
  { path: 'dashboard', canActivate: [permissionGuard(PERMISSIONS.learningEventsReport)], loadComponent: () => import('./training-dashboard').then((m) => m.TrainingDashboard) },
  { path: 'reports', canActivate: [permissionGuard(PERMISSIONS.learningEventsReport)], loadComponent: () => import('./monthly-reports').then((m) => m.MonthlyReports) },
  { path: 'requests/:id', redirectTo: peek('learningRequests') },
  { path: 'trigger-runs/:id', redirectTo: peek('learningRuns') },
  { path: 'team', canActivate: [permissionGuard(PERMISSIONS.learningTeamRead)], loadComponent: () => import('./team/team-page').then((m) => m.TeamPage) },
  { path: 'reserve', canActivate: [reserveGuard], loadComponent: () => import('./reserve/reserve-page').then((m) => m.ReservePage) },
  { path: 'reserve/key-positions/:id', canActivate: [reserveGuard], loadComponent: () => import('./reserve/key-position-page').then((m) => m.KeyPositionPage) },
  { path: 'idps', canActivate: [permissionGuard(PERMISSIONS.learningIdpManage)], loadComponent: () => import('./idp/plans-page').then((m) => m.PlansPage) },
  { path: 'idps/:id', canActivate: [permissionGuard(PERMISSIONS.learningIdpManage)], loadComponent: () => import('./idp/plan-page').then((m) => m.PlanPage) },
];
