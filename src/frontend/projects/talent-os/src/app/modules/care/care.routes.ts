import { Routes } from '@angular/router';

/** Кабінет працівника: запис на консультацію (`/care`) і «Мої записи» (`/care/bookings`). */
export const CARE_ROUTES: Routes = [
  { path: '', pathMatch: 'full', loadComponent: () => import('./care-booking').then((m) => m.CareBooking) },
  { path: 'bookings', loadComponent: () => import('./my-bookings').then((m) => m.MyBookings) },
];
