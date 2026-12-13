import { Component, Type } from '@angular/core';
import { Router, Routes } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';

@Component({ selector: 'app-stub-card', template: 'card' })
export class StubCard {}

/** Маршрути для перевірки стану списку: сам список і «картка» поруч (`<listPath>/:id` чи свій `detailPath`). */
export function listRoutes(listPath: string, list: Type<unknown>, detailPath = `${listPath}/:id`): Routes {
  return [{ path: listPath, component: list }, { path: detailPath, component: StubCard }, { path: '__away', component: StubCard }];
}

/** Відкриває список за адресою (як перехід за посиланням чи «Назад»): повертає екземпляр, елемент і роутер. */
export async function openList<T>(url: string, component: Type<T>, awayUrl = '/__away') {
  const harness = await RouterTestingHarness.create();
  const router = harness.fixture.debugElement.injector.get(Router);
  const reopen = async (to: string) => {
    // спершу йдемо з маршруту списку (його компонент знищується), потім відкриваємо наново — як «Назад» із картки
    await harness.navigateByUrl(awayUrl);
    const cmp = await harness.navigateByUrl(to, component);
    await harness.fixture.whenStable();
    return cmp;
  };
  const cmp = await reopen(url);
  return { harness, router, cmp, reopen, el: harness.routeNativeElement as HTMLElement };
}

/** Адреса поточної навігації без хешу. */
export const currentQuery = (router: Router): URLSearchParams => new URLSearchParams(router.url.split('?')[1] ?? '');

/** Клік по рядку таблиці (`data-row`) і повернення за адресою списку: повертає елемент, що має фокус після повернення. */
export async function openRowAndGoBack<T>(h: Awaited<ReturnType<typeof openList<T>>>, listUrl: string, rowId: string): Promise<{ focused: Element | null; row: Element | null }> {
  (h.el.querySelector(`[data-row="${rowId}"]`) as HTMLElement).click();
  await h.harness.fixture.whenStable();
  await h.reopen(listUrl);
  return { focused: document.activeElement, row: h.harness.routeNativeElement?.querySelector(`[data-row="${rowId}"]`) ?? null };
}
