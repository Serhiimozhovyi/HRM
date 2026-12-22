import { Routes } from '@angular/router';

/** Кабінет працівника: запис на консультацію (`/care`) «Заходи» (`/care/groups`), «Матеріали» (`/care/materials`) і «Мої записи» (`/care/bookings`). */
export const CARE_ROUTES: Routes = [
  { path: '', pathMatch: 'full', loadComponent: () => import('./care-booking').then((m) => m.CareBooking) },
  { path: 'groups', loadComponent: () => import('./care-groups').then((m) => m.CareGroups) },
  { path: 'materials', loadComponent: () => import('./care-materials').then((m) => m.CareMaterials) },
  { path: 'bookings', loadComponent: () => import('./my-bookings').then((m) => m.MyBookings) },
];
