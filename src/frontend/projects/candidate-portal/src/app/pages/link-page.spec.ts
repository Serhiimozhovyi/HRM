import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { Location } from '@angular/common';
import { ActivatedRoute, Router, provideRouter } from '@angular/router';
import { PublicQuestionnaireService } from 'portal-api';
import { of, throwError } from 'rxjs';
import { provideTestI18n } from '../../testing/test-providers';
import { LinkPage } from './link-page';

describe('LinkPage', () => {
  const api = { requestQuestionnaireCode: vi.fn(), createQuestionnaireSession: vi.fn() };

  function setup(fragment: string | null = 'tok') {
    Object.values(api).forEach((m) => m.mockReset());
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]), provideTestI18n(), { provide: PublicQuestionnaireService, useValue: api },
        { provide: ActivatedRoute, useValue: { snapshot: { fragment } } },
      ],
    });
    const nav = vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);
    const replace = vi.spyOn(TestBed.inject(Location), 'replaceState');
    const f = TestBed.createComponent(LinkPage);
    return { f, nav, replace, el: f.nativeElement as HTMLElement };
  }
  const click = (el: HTMLElement, sel: string) => (el.querySelector(sel) as HTMLElement).click();

  it('токен із фрагмента (#) іде лише в тіло запиту й прибирається з адреси; код → сесія → форма', async () => {
    const { f, nav, replace, el } = setup();
    api.requestQuestionnaireCode.mockReturnValue(of(undefined));
    api.createQuestionnaireSession.mockReturnValue(of({ status: 'opened' }));
    await f.whenStable();
    click(el, '[data-test="request-code"]');
    await f.whenStable();
    expect(replace).toHaveBeenCalledWith('/q');
    expect(api.requestQuestionnaireCode).toHaveBeenCalledWith({ body: { token: 'tok' } });
    const input = el.querySelector('[data-test="code"]') as HTMLInputElement;
    input.value = '123456';
    input.dispatchEvent(new Event('input'));
    click(el, '[data-test="confirm"]');
    await f.whenStable();
    expect(api.createQuestionnaireSession).toHaveBeenCalledWith({ body: { token: 'tok', code: '123456' } });
    expect(nav).toHaveBeenCalledWith('/form');
  });

  it('некоректний код не йде на сервер; помилка бекенду показується', async () => {
    const { f, el } = setup();
    api.requestQuestionnaireCode.mockReturnValue(of(undefined));
    api.createQuestionnaireSession.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 422, error: { title: 'Невірний код. Залишилось спроб: 4.' } })));
    await f.whenStable();
    click(el, '[data-test="request-code"]');
    await f.whenStable();
    const input = el.querySelector('[data-test="code"]') as HTMLInputElement;
    input.value = '12';
    input.dispatchEvent(new Event('input'));
    click(el, '[data-test="confirm"]');
    await f.whenStable();
    expect(api.createQuestionnaireSession).not.toHaveBeenCalled();
    expect(el.textContent).toContain('шести цифр');
    input.value = '000000';
    input.dispatchEvent(new Event('input'));
    click(el, '[data-test="confirm"]');
    await f.whenStable();
    expect(el.textContent).toContain('Залишилось спроб: 4');
  });

  it('адреса без токена у фрагменті одразу показує, що посилання не діє', async () => {
    const { f, el } = setup(null);
    await f.whenStable();
    expect(el.querySelector('[data-test="invalid"]')).not.toBeNull();
    expect(api.requestQuestionnaireCode).not.toHaveBeenCalled();
  });

  it('невідоме посилання (404) показує однакове повідомлення без підказок', async () => {
    const { f, el } = setup();
    api.requestQuestionnaireCode.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 404 })));
    await f.whenStable();
    click(el, '[data-test="request-code"]');
    await f.whenStable();
    expect(el.querySelector('[data-test="invalid"]')).not.toBeNull();
  });
});
