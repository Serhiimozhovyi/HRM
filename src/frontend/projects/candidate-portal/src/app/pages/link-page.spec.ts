import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { PublicQuestionnaireService } from 'portal-api';
import { of, throwError } from 'rxjs';
import { provideTestI18n } from '../../testing/test-providers';
import { LinkPage } from './link-page';

describe('LinkPage', () => {
  const api = { requestQuestionnaireCode: vi.fn(), createQuestionnaireSession: vi.fn() };

  function setup() {
    Object.values(api).forEach((m) => m.mockReset());
    TestBed.configureTestingModule({ providers: [provideRouter([]), provideTestI18n(), { provide: PublicQuestionnaireService, useValue: api }] });
    const nav = vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);
    const f = TestBed.createComponent(LinkPage);
    f.componentRef.setInput('token', 'tok');
    return { f, nav, el: f.nativeElement as HTMLElement };
  }
  const click = (el: HTMLElement, sel: string) => (el.querySelector(sel) as HTMLElement).click();

  it('код → сесія → перехід на форму', async () => {
    const { f, nav, el } = setup();
    api.requestQuestionnaireCode.mockReturnValue(of(undefined));
    api.createQuestionnaireSession.mockReturnValue(of({ status: 'opened' }));
    await f.whenStable();
    click(el, '[data-test="request-code"]');
    await f.whenStable();
    expect(api.requestQuestionnaireCode).toHaveBeenCalledWith({ token: 'tok' });
    const input = el.querySelector('[data-test="code"]') as HTMLInputElement;
    input.value = '123456';
    input.dispatchEvent(new Event('input'));
    click(el, '[data-test="confirm"]');
    await f.whenStable();
    expect(api.createQuestionnaireSession).toHaveBeenCalledWith({ token: 'tok', body: { code: '123456' } });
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

  it('невідоме посилання (404) показує однакове повідомлення без підказок', async () => {
    const { f, el } = setup();
    api.requestQuestionnaireCode.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 404 })));
    await f.whenStable();
    click(el, '[data-test="request-code"]');
    await f.whenStable();
    expect(el.querySelector('[data-test="invalid"]')).not.toBeNull();
  });
});
