import { HttpErrorResponse, provideHttpClient } from '@angular/common/http';
import { Type } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, OrgService } from 'api';
import { firstValueFrom, of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../../testing/test-providers';

/** Спільне для тестів розвитку: підмінений клієнт, вигадані права. */
export const problem = (status: number, code?: string, extra: object = {}) => throwError(() => new HttpErrorResponse({ status, error: { code, title: `Відповідь ${code}`, ...extra } }));

export async function render<T>(component: Type<T>, api: Record<string, unknown>, permissions: string[], inputs: Record<string, unknown> = {}, org: Record<string, unknown> = {}) {
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(), provideRouter([]), provideTestI18n(), provideFakeAuth(permissions), { provide: DevelopmentService, useValue: api },
      { provide: OrgService, useValue: { listDepartments: () => of([]), ...org } },
    ],
  });
  await firstValueFrom(TestBed.inject(TranslocoService).load('uk'));
  const fixture = TestBed.createComponent(component);
  for (const [k, v] of Object.entries(inputs)) fixture.componentRef.setInput(k, v);
  await fixture.whenStable();
  const el = fixture.nativeElement as HTMLElement;
  const q = <E extends HTMLElement = HTMLElement>(id: string) => el.querySelector<E>(`[data-test="${id}"]`);
  return {
    fixture, el, q,
    click: async (id: string) => { const b = q(id); if (!b) throw new Error(`немає ${id}`); b.click(); await fixture.whenStable(); },
    fill: async (id: string, value: string, event = 'input') => {
      const f = q<HTMLInputElement>(id)!;
      f.value = value;
      f.dispatchEvent(new Event(event, { bubbles: true }));
      await fixture.whenStable();
    },
    submit: async () => { for (const f of Array.from(el.querySelectorAll('form'))) f.dispatchEvent(new Event('submit', { cancelable: true })); await fixture.whenStable(); },
  };
}
