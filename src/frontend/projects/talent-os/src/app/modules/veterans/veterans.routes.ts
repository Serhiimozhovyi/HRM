import { inject } from '@angular/core';
import { ActivatedRouteSnapshot, Router, Routes } from '@angular/router';
import { AuthService } from '../../core/auth/auth.service';
import { anyPermissionGuard, permissionGuard } from '../../core/auth/guards';
import { PERMISSIONS } from '../../core/permissions';

/**
 * Пряма адреса справи з «Вхідних» → черга розділу з відкритою панеллю: координатору — «Наступні дії», керівнику — «Справи до передачі»;
 * тому, хто справи лише читає, — уся справа. Охоронець, а не `redirectTo`: переспрямування виконуються до охоронців, коли користувач ще не завантажений.
 */
const casePeek = ({ params }: ActivatedRouteSnapshot) => {
  const auth = inject(AuthService);
  const queue = auth.hasPermission(PERMISSIONS.veteransCaseWrite) ? 'veteranActions' : auth.hasPermission(PERMISSIONS.veteransCaseAssign) ? 'veteranHandover' : null;
  return queue
    ? inject(Router).createUrlTree(['/veterans'], { queryParams: { peek: `${queue}:${params['id']}` } })
    : inject(Router).createUrlTree(['/veterans/cases', params['id'], 'card']);
};

/** Матеріали — лише з правом погодження; решту розділу посилання повертає до черг. */
const postsOrQueues = () => inject(AuthService).hasPermission(PERMISSIONS.veteransPostReview) || inject(Router).createUrlTree(['/veterans']);

export const VETERANS_ROUTES: Routes = [
  { path: '', pathMatch: 'full', loadComponent: () => import('./veterans-work').then((m) => m.VeteransWork) },
  { path: 'cases', pathMatch: 'full', canActivate: [permissionGuard(PERMISSIONS.veteransCaseRead)], loadComponent: () => import('./veteran-cases').then((m) => m.VeteranCases) },
  { path: 'cases/:id/card', canActivate: [permissionGuard(PERMISSIONS.veteransCaseRead)], loadComponent: () => import('./veteran-case-card').then((m) => m.VeteranCaseCard) },
  { path: 'cases/:id', canActivate: [casePeek], children: [] },
  { path: 'posts', canActivate: [postsOrQueues], loadComponent: () => import('./veteran-posts').then((m) => m.VeteranPosts) },
  {
    path: 'monitoring', canActivate: [anyPermissionGuard(PERMISSIONS.veteransMonitoringManage, PERMISSIONS.veteransPostReview)],
    loadComponent: () => import('./veteran-monitoring').then((m) => m.VeteranMonitoring),
  },
  // Агрегований пункт «Вхідних» про підказки веде до черг розділу.
  { path: 'suggestions', redirectTo: '' },
];
