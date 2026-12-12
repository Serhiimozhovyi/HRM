import { inject } from '@angular/core';
import { ActivatedRouteSnapshot, Router, Routes } from '@angular/router';
import { AuthService } from '../../core/auth/auth.service';
import { PERMISSIONS } from '../../core/permissions';

/**
 * Пряма адреса справи з «Вхідних» → черга розділу з відкритою панеллю: координатору — «Наступні дії», керівнику — «Справи до передачі».
 * Охоронець, а не `redirectTo`: переспрямування виконуються до охоронців, коли користувач ще не завантажений.
 */
const casePeek = ({ params }: ActivatedRouteSnapshot) => {
  const queue = inject(AuthService).hasPermission(PERMISSIONS.veteransCaseWrite) ? 'veteranActions' : 'veteranHandover';
  return inject(Router).createUrlTree(['/veterans'], { queryParams: { peek: `${queue}:${params['id']}` } });
};

export const VETERANS_ROUTES: Routes = [
  { path: '', pathMatch: 'full', loadComponent: () => import('./veterans-work').then((m) => m.VeteransWork) },
  { path: 'cases/:id', canActivate: [casePeek], children: [] },
  // Агреговані пункти «Вхідних» (чернетки, підказки) ведуть до черг розділу.
  { path: 'posts', redirectTo: '' },
  { path: 'suggestions', redirectTo: '' },
];
