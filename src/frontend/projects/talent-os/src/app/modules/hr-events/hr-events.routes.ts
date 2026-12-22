import { Routes } from '@angular/router';
import { permissionGuard } from '../../core/auth/guards';
import { PERMISSIONS } from '../../core/permissions';

const handle = [permissionGuard(PERMISSIONS.hrEventHandle)];

/**
 * `/hr-events`: журнал (постійний), поверх нього в `router-outlet` — бічна панель: подія `/hr-events/:id` (вкладка «Кроки»;
 * `reconcile` — звірка), ручна подія `new`, пакетне закриття `batch`. Обміни події, `new` і `batch` — лише з `hradmin.hr-event.handle`:
 * HRBP і C&B прямого маршруту не мають (охоронець відправляє на /forbidden).
 */
export const HR_EVENT_ROUTES: Routes = [
  {
    path: '',
    loadComponent: () => import('./event-journal').then((m) => m.EventJournal),
    children: [
      { path: '', pathMatch: 'full', children: [] },
      { path: 'new', canActivate: handle, loadComponent: () => import('./event-create').then((m) => m.EventCreate) },
      { path: 'batch', canActivate: handle, loadComponent: () => import('./event-batch').then((m) => m.EventBatch) },
      {
        // Вкладки панелі — дочірні маршрути одного `:id`, тож панель (drawer) не перестворюється, а фокус лишається на посиланні вкладки.
        path: ':id',
        data: { keepOnParams: true },
        loadComponent: () => import('./event-panel').then((m) => m.EventPanel),
        children: [
          { path: '', pathMatch: 'full', children: [] },
          { path: 'reconcile', children: [] },
          { path: 'exchanges', canActivate: handle, children: [] },
        ],
      },
    ],
  },
];
